using System.Globalization;
using System.Text;
using System.Text.Json;
using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>
/// 导出格式化（设计文档 §10.5、§15.2）。纯函数、UTF-8 由调用方落盘时指定。
/// 文本格式：txt / json / csv / markdown / html；二进制格式：docx / xlsx（见 <see cref="FormatBytes"/>）。
/// </summary>
public static class ExportFormatter
{
    public static readonly string[] SupportedFormats =
        ["txt", "json", "csv", "markdown", "html", "docx", "xlsx"];

    public static string NormalizeFormat(string? format)
    {
        var value = format?.Trim().ToLowerInvariant();
        return value switch
        {
            "md" or "markdown" => "markdown",
            "json" => "json",
            "csv" => "csv",
            "html" or "htm" => "html",
            "docx" or "doc" or "word" => "docx",
            "xlsx" or "xls" or "excel" => "xlsx",
            _ => "txt"
        };
    }

    /// <summary>docx / xlsx 是压缩包，必须走 <see cref="FormatBytes"/> 落盘。</summary>
    public static bool IsBinaryFormat(string? format) => NormalizeFormat(format) is "docx" or "xlsx";

    public static string FileExtension(string? format) => NormalizeFormat(format) switch
    {
        "json" => ".json",
        "csv" => ".csv",
        "markdown" => ".md",
        "html" => ".html",
        "docx" => ".docx",
        "xlsx" => ".xlsx",
        _ => ".txt"
    };

    /// <summary>文本格式的内容；docx / xlsx 请改用 <see cref="FormatBytes"/>。</summary>
    public static string Format(OcrResult result, ExportOptions options, string? format, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(options);
        EnsureTextFormat(format);

        return NormalizeFormat(format) switch
        {
            "json" => FormatJson(result, options),
            "csv" => FormatCsv(result, options),
            "markdown" => FormatMarkdown(result, options),
            "html" => FormatHtml(result, options, title),
            _ => FormatText(result, options)
        };
    }

    /// <summary>导出内容（任何格式）：文本格式按 UTF-8 编码，docx / xlsx 直接返回包字节。</summary>
    public static byte[] FormatBytes(OcrResult result, ExportOptions options, string? format, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(options);

        return NormalizeFormat(format) switch
        {
            "docx" => DocxExporter.Render(result, options),
            "xlsx" => XlsxExporter.Render(result, options),
            _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
                .GetBytes(Format(result, options, format, title).ReplaceLineEndings("\n"))
        };
    }

    private static void EnsureTextFormat(string? format)
    {
        if (IsBinaryFormat(format))
        {
            throw new ArgumentException($"格式 {format} 是二进制包，请使用 FormatBytes。", nameof(format));
        }
    }

    private static string FormatText(OcrResult result, ExportOptions options)
    {
        var builder = new StringBuilder();
        foreach (var page in result.Pages)
        {
            if (result.Pages.Count > 1 && !options.MergePages)
            {
                builder.Append("----- Page ").Append(page.PageNumber).AppendLine(" -----");
            }

            foreach (var block in page.Blocks)
            {
                builder.AppendLine(block.Text);
            }

            if (result.Pages.Count > 1 && !options.MergePages)
            {
                builder.AppendLine();
            }
        }

        return builder.ToString().TrimEnd('\r', '\n');
    }

    private static string FormatJson(OcrResult result, ExportOptions options)
    {
        var pages = result.Pages.Select(page => new
        {
            pageNumber = page.PageNumber,
            width = page.Width,
            height = page.Height,
            blocks = page.Blocks.Select(block => new
            {
                text = block.Text,
                x = options.IncludeCoordinates ? block.X : (double?)null,
                y = options.IncludeCoordinates ? block.Y : (double?)null,
                width = options.IncludeCoordinates ? block.Width : (double?)null,
                height = options.IncludeCoordinates ? block.Height : (double?)null,
                confidence = options.IncludeConfidence ? block.Confidence : (double?)null,
                kind = block.Kind.ToString(),
                // 可追溯（设计 §9.3、规范 §3.3）：来源与「AI 不确定」标记必须随 JSON 一起导出，
                // 否则 AI 改写与人工编辑在下游无法区分。
                source = block.Source.ToString(),
                uncertain = block.Uncertain
            })
        });

        var payload = new
        {
            taskId = result.TaskId,
            engineId = result.EngineId,
            engineVersion = result.EngineVersion,
            language = result.Language,
            durationMs = result.Duration.TotalMilliseconds,
            averageConfidence = options.IncludeConfidence ? result.AverageConfidence : null,
            pages,
            warnings = result.Warnings.Select(warning => new
            {
                level = warning.Level.ToString(),
                code = warning.Code,
                messageKey = warning.MessageKey,
                pageNumber = warning.PageNumber
            })
        };

        return JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    private static string FormatCsv(OcrResult result, ExportOptions options)
    {
        var builder = new StringBuilder();
        builder.Append("page,index,text");
        if (options.IncludeCoordinates)
        {
            builder.Append(",x,y,width,height");
        }

        if (options.IncludeConfidence)
        {
            builder.Append(",confidence");
        }

        builder.AppendLine();

        foreach (var page in result.Pages)
        {
            for (var index = 0; index < page.Blocks.Count; index++)
            {
                var block = page.Blocks[index];
                builder.Append(page.PageNumber.ToString(CultureInfo.InvariantCulture)).Append(',');
                builder.Append((index + 1).ToString(CultureInfo.InvariantCulture)).Append(',');
                builder.Append(EscapeCsv(block.Text));

                if (options.IncludeCoordinates)
                {
                    builder.Append(',').Append(FormatNumber(block.X));
                    builder.Append(',').Append(FormatNumber(block.Y));
                    builder.Append(',').Append(FormatNumber(block.Width));
                    builder.Append(',').Append(FormatNumber(block.Height));
                }

                if (options.IncludeConfidence)
                {
                    builder.Append(',').Append(block.Confidence is { } confidence
                        ? confidence.ToString("0.####", CultureInfo.InvariantCulture)
                        : string.Empty);
                }

                builder.AppendLine();
            }
        }

        return builder.ToString().TrimEnd('\r', '\n');
    }

    /// <summary>
    /// Markdown 导出与预览 Markdown 同源（规范 §5.1.1 / §6）：
    /// 统一走 <see cref="ResultMarkdownRenderer"/>，保证导出与预览逐字符一致。
    /// </summary>
    private static string FormatMarkdown(OcrResult result, ExportOptions options) =>
        ResultMarkdownRenderer.Render(result, new MarkdownRenderOptions
        {
            PageHeadingFormat = "## Page {0}",
            IncludeConfidence = options.IncludeConfidence,
            IncludeCoordinates = options.IncludeCoordinates
        });

    /// <summary>
    /// HTML 导出与 HTML 预览同源：同一份 Markdown 经 <see cref="MarkdownHtmlRenderer"/> 渲染，
    /// 差异只在图片——导出文件没有 WebView 基址，因此把裁图内联成 <c>data:</c> URI（单文件可离线分发）。
    /// </summary>
    private static string FormatHtml(OcrResult result, ExportOptions options, string? title)
    {
        var markdown = ResultMarkdownRenderer.Render(result, new MarkdownRenderOptions
        {
            PageHeadingFormat = "## Page {0}",
            IncludeConfidence = options.IncludeConfidence,
            IncludeCoordinates = options.IncludeCoordinates
        });

        return MarkdownHtmlRenderer.RenderDocument(
            markdown,
            new HtmlRenderOptions
            {
                Title = title ?? string.Empty,
                // 导出不注入脚本（KaTeX），图片预算按整篇文档放宽到 32 MB。
                InlineImageBudget = 32 * 1024 * 1024
            },
            // 只要给了根目录就会执行内联：绝对路径的裁图不依赖根目录，相对路径按此解析。
            FirstImageDirectory(result) ?? Directory.GetCurrentDirectory());
    }

    /// <summary>取第一个已落盘裁图所在目录，作为图片内联的解析根。</summary>
    private static string? FirstImageDirectory(OcrResult result)
    {
        foreach (var page in result.Pages)
        {
            foreach (var block in page.Blocks)
            {
                if (block.Kind != OcrBlockKind.Image || string.IsNullOrWhiteSpace(block.ImagePath))
                {
                    continue;
                }

                var directory = Path.GetDirectoryName(block.ImagePath);
                if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                {
                    return directory;
                }
            }
        }

        return null;
    }

    private static string EscapeCsv(string? value)
    {
        var text = value ?? string.Empty;
        if (text.IndexOfAny([',', '"', '\n', '\r']) < 0)
        {
            return text;
        }

        return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string FormatNumber(double value) =>
        Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);
}
