using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>Markdown 渲染选项：辅助块隐藏、页标题与导出附加信息。</summary>
public sealed record MarkdownRenderOptions
{
    /// <summary>页眉/页脚/脚注不进入正文（规范 §5.1 允许隐藏）。</summary>
    public bool HideAuxiliary { get; init; } = true;

    /// <summary>多页合并时的页标题模板，含一个 <c>{0}</c> 占位符；为 null 或单页时不输出。</summary>
    public string? PageHeadingFormat { get; init; } = "## {0}";

    /// <summary>在块后追加置信度注释（导出用）。</summary>
    public bool IncludeConfidence { get; init; }

    /// <summary>在块后追加 bbox 注释（导出用）。</summary>
    public bool IncludeCoordinates { get; init; }

    /// <summary>把图片块的绝对路径转成 Markdown 中的引用路径（预览用文件名配合 AssetPathRoot）；为 null 时用绝对路径。</summary>
    public Func<string, string>? ImagePathFormatter { get; init; }
}

/// <summary>
/// 识别结果的 IR → Markdown 渲染（规范 §5.1.1）：
/// 结构化预览的默认视图与编辑源，同时作为 Markdown 导出的唯一来源。
/// 标题层级、列表、表格、公式、代码按 §12 映射；页眉页脚默认隐藏。
/// </summary>
public static class ResultMarkdownRenderer
{
    private static readonly Regex OrderedItemRegex = new(@"^\d+[.)]\s", RegexOptions.Compiled);

    /// <summary>渲染单页（预览编辑区）。</summary>
    public static string RenderPage(OcrPage page, MarkdownRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        options ??= new MarkdownRenderOptions();

        var builder = new StringBuilder(2048);
        AppendPage(builder, page, options);
        return builder.ToString().TrimEnd('\r', '\n');
    }

    /// <summary>渲染整篇文档（导出 / HTML 预览的数据源）。</summary>
    public static string Render(OcrResult result, MarkdownRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        options ??= new MarkdownRenderOptions();

        var builder = new StringBuilder(4096);
        for (var index = 0; index < result.Pages.Count; index++)
        {
            var page = result.Pages[index];
            if (options.PageHeadingFormat is { Length: > 0 } format && result.Pages.Count > 1)
            {
                if (builder.Length > 0)
                {
                    builder.AppendLine();
                }

                builder.AppendLine(string.Format(CultureInfo.CurrentCulture, format, page.PageNumber));
                builder.AppendLine();
            }

            AppendPage(builder, page, options);
        }

        return builder.ToString().TrimEnd('\r', '\n');
    }

    private static void AppendPage(StringBuilder builder, OcrPage page, MarkdownRenderOptions options)
    {
        var first = true;
        foreach (var (block, _) in OcrBlockOrdering.OrderWithIndex(page.Blocks))
        {
            if (options.HideAuxiliary && OcrBlockOrdering.IsAuxiliary(block))
            {
                continue;
            }

            if (!first)
            {
                builder.AppendLine();
            }

            AppendBlock(builder, block, options);
            first = false;
        }
    }

    private static void AppendBlock(StringBuilder builder, OcrBlock block, MarkdownRenderOptions options)
    {
        switch (block.Kind)
        {
            case OcrBlockKind.Title:
            {
                var level = Math.Clamp(block.Level ?? 2, 1, 6);
                builder.Append('#', level).Append(' ').AppendLine(TitleText(block.Text));
                break;
            }

            case OcrBlockKind.List:
                AppendList(builder, block);
                break;

            case OcrBlockKind.Table:
            {
                // 表格块应为管道表；混进 OTSL 容器标签等非管道行时只保留管道行，
                // 否则 Markdown 解析器不会把整块识别成表格（HTML 视图随之退化成段落）。
                var lines = block.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                var pipes = lines.Where(line => line.Contains('|', StringComparison.Ordinal)).ToList();
                builder.AppendLine(pipes.Count > 0 ? string.Join('\n', pipes) : block.Text.Trim());
                break;
            }

            case OcrBlockKind.Formula:
                builder.AppendLine("$$");
                builder.AppendLine(block.Text.Trim());
                builder.AppendLine("$$");
                break;

            case OcrBlockKind.Code:
                builder.AppendLine("```");
                builder.AppendLine(block.Text.TrimEnd());
                builder.AppendLine("```");
                break;

            case OcrBlockKind.KeyValue:
                AppendKeyValue(builder, block.Text);
                break;

            case OcrBlockKind.Image:
            {
                if (string.IsNullOrWhiteSpace(block.ImagePath))
                {
                    builder.AppendLine("> [图片]");
                    break;
                }

                var source = options.ImagePathFormatter?.Invoke(block.ImagePath) ?? block.ImagePath;
                builder.Append("![](").Append(source).AppendLine(")");
                break;
            }

            case OcrBlockKind.Header:
            case OcrBlockKind.Footer:
            case OcrBlockKind.Footnote:
                builder.Append("> ").AppendLine(Flatten(block.Text));
                break;

            case OcrBlockKind.Text:
            case OcrBlockKind.Other:
            default:
                builder.AppendLine(block.Text.Trim());
                break;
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
    }

    /// <summary>列表项优先取 <c>items</c>，否则按行拆分；已带项目符号/编号的行原样保留。</summary>
    private static void AppendList(StringBuilder builder, OcrBlock block)
    {
        var items = block.Items is { Count: > 0 }
            ? block.Items
            : block.Text.Replace("\r\n", "\n").Split('\n');

        foreach (var item in items)
        {
            var value = item.Trim();
            if (value.Length == 0)
            {
                continue;
            }

            var hasMarker = value.StartsWith("- ", StringComparison.Ordinal)
                            || value.StartsWith("* ", StringComparison.Ordinal)
                            || value.StartsWith("+ ", StringComparison.Ordinal)
                            || OrderedItemRegex.IsMatch(value);

            builder.AppendLine(hasMarker ? value : "- " + value);
        }
    }

    private static void AppendKeyValue(StringBuilder builder, string text)
    {
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            var value = line.Trim();
            if (value.Length == 0)
            {
                continue;
            }

            builder.AppendLine(value.StartsWith("- ", StringComparison.Ordinal) ? value : "- " + value);
        }
    }

    /// <summary>标题文本去掉残留的 <c>#</c> 前缀并压平换行。</summary>
    private static string TitleText(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        var start = 0;
        while (start < value.Length && value[start] == '#')
        {
            start++;
        }

        return Flatten(value[start..].TrimStart());
    }

    private static string Flatten(string? text) =>
        (text ?? string.Empty).Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();

    private static string FormatNumber(double value) =>
        Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);
}
