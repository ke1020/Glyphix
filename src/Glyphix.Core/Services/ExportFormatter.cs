using System.Globalization;
using System.Text;
using System.Text.Json;
using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>
/// 导出格式化（设计文档 §10.5、§15.2）。纯函数、UTF-8 由调用方落盘时指定。
/// 支持的格式：txt / json / csv / markdown。
/// </summary>
public static class ExportFormatter
{
    public static readonly string[] SupportedFormats = ["txt", "json", "csv", "markdown"];

    public static string NormalizeFormat(string? format)
    {
        var value = format?.Trim().ToLowerInvariant();
        return value switch
        {
            "md" => "markdown",
            "markdown" => "markdown",
            "json" => "json",
            "csv" => "csv",
            _ => "txt"
        };
    }

    public static string FileExtension(string? format) => NormalizeFormat(format) switch
    {
        "json" => ".json",
        "csv" => ".csv",
        "markdown" => ".md",
        _ => ".txt"
    };

    public static string Format(OcrResult result, ExportOptions options, string? format)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(options);

        return NormalizeFormat(format) switch
        {
            "json" => FormatJson(result, options),
            "csv" => FormatCsv(result, options),
            "markdown" => FormatMarkdown(result, options),
            _ => FormatText(result, options)
        };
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
                kind = block.Kind.ToString()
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

    private static string FormatMarkdown(OcrResult result, ExportOptions options)
    {
        var builder = new StringBuilder();
        builder.Append("# ").Append(result.EngineId).Append(" · ").AppendLine(result.Language);
        builder.AppendLine();

        foreach (var page in result.Pages)
        {
            if (result.Pages.Count > 1)
            {
                builder.Append("## Page ").AppendLine(page.PageNumber.ToString(CultureInfo.InvariantCulture));
                builder.AppendLine();
            }

            foreach (var block in page.Blocks)
            {
                if (block.Kind == OcrBlockKind.Title)
                {
                    builder.Append("### ").AppendLine(block.Text);
                }
                else
                {
                    builder.AppendLine(block.Text);
                }

                if (options.IncludeConfidence && block.Confidence is { } confidence)
                {
                    builder.Append("<!-- confidence: ")
                        .Append(confidence.ToString("0.####", CultureInfo.InvariantCulture))
                        .AppendLine(" -->");
                }

                if (options.IncludeCoordinates)
                {
                    builder.Append("<!-- bbox: ")
                        .Append(FormatNumber(block.X)).Append(',')
                        .Append(FormatNumber(block.Y)).Append(',')
                        .Append(FormatNumber(block.Width)).Append(',')
                        .Append(FormatNumber(block.Height)).AppendLine(" -->");
                }

                builder.AppendLine();
            }
        }

        return builder.ToString().TrimEnd('\r', '\n');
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
