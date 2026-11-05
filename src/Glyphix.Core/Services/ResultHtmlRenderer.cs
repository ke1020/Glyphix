using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>预览配色：跟随系统，或跟随应用内的主题强制设置。</summary>
public enum HtmlPreviewTheme
{
    System,
    Light,
    Dark
}

/// <summary>HTML 预览渲染选项：标题、分页标签、低置信度阈值与联动高亮。</summary>
public sealed record HtmlRenderOptions
{
    public string Title { get; init; } = string.Empty;

    public string Subtitle { get; init; } = string.Empty;

    /// <summary>配色来源；强制主题时覆盖系统的 prefers-color-scheme。</summary>
    public HtmlPreviewTheme Theme { get; init; } = HtmlPreviewTheme.System;

    /// <summary>分页标签模板，含一个 <c>{0}</c> 占位符（页码）。</summary>
    public string PageLabelFormat { get; init; } = "Page {0}";

    /// <summary>低置信度提示模板，含一个 <c>{0}</c> 占位符（百分比）。</summary>
    public string LowConfidenceTitleFormat { get; init; } = "confidence {0}";

    public double LowConfidenceThreshold { get; init; } = 0.8;

    /// <summary>页眉/页脚/脚注不进入正文（规范 §5.1 允许隐藏）。</summary>
    public bool HideAuxiliary { get; init; } = true;

    /// <summary>当前活动块 id，用于跨视图联动高亮（规范 §5.5）。</summary>
    public string? ActiveBlockId { get; init; }

    /// <summary>
    /// 追加到 <c>&lt;/body&gt;</c> 前的脚本片段（预览时注入本地 KaTeX）；
    /// 导出保持无脚本，此处留空。
    /// </summary>
    public string? BodyScriptHtml { get; init; }

    /// <summary>内联图片总字节预算：注入脚本后需要相应下调，保证 HTML 不超过 WebView 的硬上限。</summary>
    public long InlineImageBudget { get; init; } = MarkdownHtmlRenderer.DefaultInlineImageBudget;
}

/// <summary>
/// 识别结果的 IR → 语义 HTML 渲染（规范 §5.1 / §12）。
/// 自包含单文件、无外部资源：按阅读顺序输出标题层级、段落、列表、表格、
/// 公式（LaTeX 源码）、代码块，并标记低置信度与 uncertain 块。
/// 纯函数，便于单测，并与导出共用同一套元素映射规则。
/// 预览需要公式渲染时由宿主通过 <see cref="HtmlRenderOptions.BodyScriptHtml"/> 注入本地 KaTeX。
/// </summary>
public static class ResultHtmlRenderer
{
    private static readonly Regex InlineCodeRegex = new("`([^`\\n]+)`", RegexOptions.Compiled);
    private static readonly Regex BoldRegex = new("\\*\\*([^*\\n]+)\\*\\*", RegexOptions.Compiled);
    private static readonly Regex ItalicRegex = new("(?<!\\*)\\*([^*\\n]+)\\*(?!\\*)", RegexOptions.Compiled);

    /// <summary>稳定的块 id：与预览各视图、导出锚点共用。</summary>
    public static string BlockId(int pageNumber, int blockIndex) => $"b{pageNumber}_{blockIndex}";

    public static string Render(OcrResult result, HtmlRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        options ??= new HtmlRenderOptions();

        var builder = new StringBuilder(4096);
        builder.AppendLine("<!DOCTYPE html>");
        builder.Append("<html lang=\"zh\"").Append(options.Theme switch
        {
            HtmlPreviewTheme.Dark => " data-theme=\"dark\"",
            HtmlPreviewTheme.Light => " data-theme=\"light\"",
            _ => string.Empty
        }).AppendLine(">");
        builder.AppendLine("<head>");
        builder.AppendLine("<meta charset=\"utf-8\" />");
        builder.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />");
        builder.Append("<title>").Append(Encode(DisplayTitle(result, options))).AppendLine("</title>");
        builder.Append("<style>").AppendLine().Append(Css).AppendLine("</style>");
        builder.AppendLine("</head>");
        builder.AppendLine("<body>");
        builder.AppendLine("<main class=\"document\">");

        AppendDocumentHeader(builder, result, options);

        foreach (var page in result.Pages)
        {
            AppendPage(builder, page, options);
        }

        if (result.Pages.Count == 0)
        {
            builder.AppendLine("<p class=\"empty\">—</p>");
        }

        builder.AppendLine("</main>");

        if (!string.IsNullOrEmpty(options.BodyScriptHtml))
        {
            builder.AppendLine(options.BodyScriptHtml);
        }

        builder.AppendLine("</body>");
        builder.AppendLine("</html>");
        return builder.ToString();
    }

    /// <summary>
    /// 用同一套外壳与样式包裹外部生成的正文 HTML（规范 §5.1.2）：
    /// 结构化 HTML 只读视图由 Markdown 渲染而来，与导出共用本方法保证呈现一致。
    /// </summary>
    public static string RenderShell(string? bodyHtml, HtmlRenderOptions? options = null)
    {
        options ??= new HtmlRenderOptions();

        var builder = new StringBuilder((bodyHtml?.Length ?? 0) + 4096);
        builder.AppendLine("<!DOCTYPE html>");
        builder.Append("<html lang=\"zh\"").Append(options.Theme switch
        {
            HtmlPreviewTheme.Dark => " data-theme=\"dark\"",
            HtmlPreviewTheme.Light => " data-theme=\"light\"",
            _ => string.Empty
        }).AppendLine(">");
        builder.AppendLine("<head>");
        builder.AppendLine("<meta charset=\"utf-8\" />");
        builder.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />");
        builder.Append("<title>").Append(Encode(options.Title)).AppendLine("</title>");
        builder.Append("<style>").AppendLine().Append(Css).AppendLine("</style>");
        builder.AppendLine("</head>");
        builder.AppendLine("<body>");
        builder.AppendLine("<main class=\"document\">");

        if (!string.IsNullOrWhiteSpace(options.Title) || !string.IsNullOrWhiteSpace(options.Subtitle))
        {
            builder.AppendLine("<header class=\"doc-head\">");
            if (!string.IsNullOrWhiteSpace(options.Title))
            {
                builder.Append("<div class=\"doc-title\">").Append(Encode(options.Title)).AppendLine("</div>");
            }

            if (!string.IsNullOrWhiteSpace(options.Subtitle))
            {
                builder.Append("<div class=\"doc-meta\">").Append(Encode(options.Subtitle)).AppendLine("</div>");
            }

            builder.AppendLine("</header>");
        }

        builder.AppendLine(bodyHtml ?? string.Empty);
        builder.AppendLine("</main>");

        if (!string.IsNullOrEmpty(options.BodyScriptHtml))
        {
            builder.AppendLine(options.BodyScriptHtml);
        }

        builder.AppendLine("</body>");
        builder.AppendLine("</html>");
        return builder.ToString();
    }

    private static string DisplayTitle(OcrResult result, HtmlRenderOptions options) =>
        string.IsNullOrWhiteSpace(options.Title) ? result.EngineId : options.Title;

    private static void AppendDocumentHeader(StringBuilder builder, OcrResult result, HtmlRenderOptions options)
    {
        builder.AppendLine("<header class=\"doc-head\">");
        builder.Append("<div class=\"doc-title\">").Append(Encode(DisplayTitle(result, options))).AppendLine("</div>");

        var meta = new List<string>();
        if (!string.IsNullOrWhiteSpace(options.Subtitle))
        {
            meta.Add(options.Subtitle);
        }

        meta.Add(result.EngineId);
        meta.Add(result.Language);
        meta.Add(FormatDuration(result.Duration));

        if (result.AverageConfidence is { } confidence)
        {
            meta.Add(confidence.ToString("P1", CultureInfo.CurrentCulture));
        }

        builder.Append("<div class=\"doc-meta\">").Append(Encode(string.Join(" · ", meta))).AppendLine("</div>");
        builder.AppendLine("</header>");
    }

    private static void AppendPage(StringBuilder builder, OcrPage page, HtmlRenderOptions options)
    {
        builder.Append("<section class=\"page\" data-page=\"")
            .Append(page.PageNumber.ToString(CultureInfo.InvariantCulture))
            .AppendLine("\">");

        builder.Append("<div class=\"page-head\"><span class=\"page-no\">")
            .Append(Encode(string.Format(CultureInfo.CurrentCulture, options.PageLabelFormat, page.PageNumber)))
            .Append("</span>");

        if (page.Width > 0 && page.Height > 0)
        {
            builder.Append("<span class=\"page-size\">")
                .Append(page.Width.ToString(CultureInfo.InvariantCulture))
                .Append(" × ")
                .Append(page.Height.ToString(CultureInfo.InvariantCulture))
                .Append("</span>");
        }

        builder.AppendLine("</div>");

        foreach (var (block, index) in OcrBlockOrdering.OrderWithIndex(page.Blocks))
        {
            if (options.HideAuxiliary && OcrBlockOrdering.IsAuxiliary(block))
            {
                continue;
            }

            AppendBlock(builder, block, index, page.PageNumber, options);
        }

        builder.AppendLine("</section>");
    }

    private static void AppendBlock(StringBuilder builder, OcrBlock block, int blockIndex, int pageNumber, HtmlRenderOptions options)
    {
        var id = BlockId(pageNumber, blockIndex);
        var low = block.Confidence is { } value && value < options.LowConfidenceThreshold;
        var attributes = BlockAttributes(block, id, low, options);

        switch (block.Kind)
        {
            case OcrBlockKind.Title:
            {
                var level = Math.Clamp(block.Level ?? 2, 1, 6);
                builder.Append("<h").Append(level).Append(' ')
                    .Append(ClassAttribute("block title level-" + level.ToString(CultureInfo.InvariantCulture), low, block, id, options))
                    .Append(attributes).Append('>')
                    .Append(Flag(block))
                    .Append(Inline(TitleText(block.Text)))
                    .Append("</h").Append(level).AppendLine(">");
                break;
            }

            case OcrBlockKind.List:
                AppendList(builder, block, id, low, options, attributes);
                break;

            case OcrBlockKind.Code:
                builder.Append("<pre ")
                    .Append(ClassAttribute("block code", low, block, id, options))
                    .Append(attributes).Append("><code>")
                    .Append(Encode(block.Text))
                    .AppendLine("</code></pre>");
                break;

            case OcrBlockKind.Formula:
                builder.Append("<pre ")
                    .Append(ClassAttribute("block formula", low, block, id, options))
                    .Append(attributes).Append("><code>")
                    .Append(Encode(block.Text))
                    .AppendLine("</code></pre>");
                break;

            case OcrBlockKind.Table when TryAppendTable(builder, block, id, low, options, attributes):
                break;

            case OcrBlockKind.KeyValue:
                builder.Append("<dl ")
                    .Append(ClassAttribute("block keyvalue", low, block, id, options))
                    .Append(attributes).Append('>');
                AppendKeyValue(builder, block.Text);
                builder.AppendLine("</dl>");
                break;

            case OcrBlockKind.Image:
            case OcrBlockKind.Header:
            case OcrBlockKind.Footer:
            case OcrBlockKind.Footnote:
            case OcrBlockKind.Other:
            case OcrBlockKind.Text:
            default:
                AppendParagraph(builder, block, id, low, options, attributes);
                break;
        }
    }

    /// <summary>
    /// 正文块按空行切段，段内保留换行（&lt;br&gt;），并把模型常带的行内 Markdown
    /// （**粗体** / *斜体* / `代码`）转成标签——模型只吐一大段文本时也能有可读结构。
    /// </summary>
    private static void AppendParagraph(StringBuilder builder, OcrBlock block, string id, bool low, HtmlRenderOptions options, string attributes)
    {
        var kindClass = OcrBlockOrdering.IsAuxiliary(block) ? "aux" : block.Kind == OcrBlockKind.Image ? "image" : "text";
        var paragraphs = SplitParagraphs(block.Text);

        builder.Append("<div ")
            .Append(ClassAttribute("block " + kindClass, low, block, id, options))
            .Append(attributes).Append('>');

        if (paragraphs.Count == 0)
        {
            builder.Append(Flag(block)).AppendLine("<p></p></div>");
            return;
        }

        foreach (var paragraph in paragraphs)
        {
            builder.Append("<p>").Append(Flag(block));
            var first = true;
            foreach (var line in paragraph)
            {
                if (!first)
                {
                    builder.Append("<br />");
                }

                builder.Append(Inline(line));
                first = false;
            }

            builder.AppendLine("</p>");
        }

        builder.AppendLine("</div>");
    }

    private static List<List<string>> SplitParagraphs(string? text)
    {
        var paragraphs = new List<List<string>>();
        var current = new List<string>();

        foreach (var line in SplitLines(text))
        {
            if (line.Trim().Length == 0)
            {
                if (current.Count > 0)
                {
                    paragraphs.Add(current);
                    current = [];
                }

                continue;
            }

            current.Add(line);
        }

        if (current.Count > 0)
        {
            paragraphs.Add(current);
        }

        return paragraphs;
    }

    /// <summary>行内 Markdown：先转义，再替换成自有标签（不会引入外部内容）。</summary>
    private static string Inline(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var encoded = Encode(text);
        encoded = InlineCodeRegex.Replace(encoded, "<code>$1</code>");
        encoded = BoldRegex.Replace(encoded, "<strong>$1</strong>");
        return ItalicRegex.Replace(encoded, "<em>$1</em>");
    }

    /// <summary>列表块优先用 <c>Items</c>，缺失时按行拆分并去掉行首项目符号。</summary>
    private static void AppendList(StringBuilder builder, OcrBlock block, string id, bool low, HtmlRenderOptions options, string attributes)
    {
        var items = block.Items is { Count: > 0 }
            ? block.Items
            : [.. SplitLines(block.Text).Select(TrimBullet).Where(item => item.Length > 0)];

        var ordered = items.Count > 0 && items.All(IsNumbered);
        var tag = ordered ? "ol" : "ul";

        builder.Append('<').Append(tag).Append(' ')
            .Append(ClassAttribute("block list", low, block, id, options))
            .Append(attributes).AppendLine(">");

        foreach (var item in items)
        {
            builder.Append("<li>").Append(Inline(TrimBullet(item))).AppendLine("</li>");
        }

        builder.Append("</").Append(tag).AppendLine(">");
    }

    private static bool IsNumbered(string item) =>
        item.Length > 1 && char.IsDigit(item[0]) && (item.Contains('.') || item.Contains(')'));

    private static string TrimBullet(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0)
        {
            return trimmed;
        }

        if (trimmed[0] is '-' or '*' or '•' or '·' or '–' or '—')
        {
            return trimmed[1..].TrimStart();
        }

        var separator = trimmed.IndexOfAny(['.', ')']);
        if (separator is > 0 and < 4 && trimmed[..separator].All(char.IsDigit))
        {
            return trimmed[(separator + 1)..].TrimStart();
        }

        return trimmed;
    }

    private static string ClassAttribute(string baseClasses, bool low, OcrBlock block, string id, HtmlRenderOptions options)
    {
        var classes = new StringBuilder(baseClasses);
        if (low)
        {
            classes.Append(" low");
        }

        if (block.Uncertain)
        {
            classes.Append(" uncertain");
        }

        if (options.ActiveBlockId is { } active && string.Equals(active, id, StringComparison.Ordinal))
        {
            classes.Append(" active");
        }

        return "class=\"" + classes + "\"";
    }

    private static string Flag(OcrBlock block) => block.Uncertain ? "<span class=\"flag\">?</span>" : string.Empty;

    /// <summary>标题文本去掉残留的 <c>#</c> 前缀并压平换行。</summary>
    private static string TitleText(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        var start = 0;
        while (start < value.Length && value[start] == '#')
        {
            start++;
        }

        return value[start..].Trim().Replace('\n', ' ');
    }

    private static string BlockAttributes(OcrBlock block, string id, bool low, HtmlRenderOptions options)
    {
        var builder = new StringBuilder();
        builder.Append(" id=\"").Append(id).Append('"');
        builder.Append(" data-kind=\"").Append(block.Kind.ToString().ToLowerInvariant()).Append('"');

        if (block.Source != OcrBlockSource.Ocr)
        {
            builder.Append(" data-source=\"").Append(block.Source.ToString().ToLowerInvariant()).Append('"');
        }

        if (block.ReadingOrder is { } order)
        {
            builder.Append(" data-order=\"").Append(order.ToString(CultureInfo.InvariantCulture)).Append('"');
        }

        if (block.Confidence is { } confidence)
        {
            builder.Append(" data-confidence=\"")
                .Append(confidence.ToString("0.###", CultureInfo.InvariantCulture))
                .Append('"');
            if (low)
            {
                builder.Append(" title=\"")
                    .Append(Encode(string.Format(
                        CultureInfo.CurrentCulture,
                        options.LowConfidenceTitleFormat,
                        confidence.ToString("P0", CultureInfo.CurrentCulture))))
                    .Append('"');
            }
        }

        return builder.ToString();
    }

    /// <summary>KeyValue 块按行拆成 <c>dt/dd</c>，没有明显的 <c>键: 值</c> 分隔时整段放进 <c>dd</c>。</summary>
    private static void AppendKeyValue(StringBuilder builder, string? text)
    {
        foreach (var line in SplitLines(text))
        {
            var separator = line.IndexOfAny([':', '：', '\t']);
            if (separator > 0 && separator < line.Length - 1)
            {
                builder.Append("<dt>").Append(Encode(line[..separator].Trim())).Append("</dt>");
                builder.Append("<dd>").Append(Encode(line[(separator + 1)..].Trim())).Append("</dd>");
            }
            else
            {
                builder.Append("<dd class=\"wide\">").Append(Encode(line)).Append("</dd>");
            }
        }
    }

    private static bool TryAppendTable(StringBuilder builder, OcrBlock block, string id, bool low, HtmlRenderOptions options, string attributes)
    {
        // 只要含管道符就算表格行：模型的表格常省略首尾竖线（"a | b"），按行首判定会整块退化成段落
        var rows = SplitLines(block.Text)
            .Where(line => line.Contains('|', StringComparison.Ordinal))
            .Select(SplitCells)
            .Where(cells => cells.Count > 0)
            .ToList();

        if (rows.Count == 0)
        {
            return false;
        }

        builder.Append("<table ")
            .Append(ClassAttribute("block table", low, block, id, options))
            .Append(attributes).AppendLine(">");

        var start = 0;
        if (rows.Count >= 2 && IsSeparatorRow(rows[1]))
        {
            AppendRow(builder, rows[0], header: true);
            start = 2;
        }

        if (start < rows.Count)
        {
            builder.AppendLine("<tbody>");
            for (var index = start; index < rows.Count; index++)
            {
                AppendRow(builder, rows[index], header: false);
            }

            builder.AppendLine("</tbody>");
        }

        builder.AppendLine("</table>");
        return true;
    }

    private static void AppendRow(StringBuilder builder, IReadOnlyList<string> cells, bool header)
    {
        builder.Append("<tr>");
        foreach (var cell in cells)
        {
            builder.Append(header ? "<th>" : "<td>").Append(Encode(cell)).Append(header ? "</th>" : "</td>");
        }

        builder.AppendLine("</tr>");
    }

    private static List<string> SplitCells(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.StartsWith('|'))
        {
            trimmed = trimmed[1..];
        }

        if (trimmed.EndsWith('|'))
        {
            trimmed = trimmed[..^1];
        }

        return [.. trimmed.Split('|').Select(cell => cell.Trim())];
    }

    private static bool IsSeparatorRow(IReadOnlyList<string> cells) =>
        cells.Count > 0 && cells.All(cell =>
            cell.Length > 0 && cell.Trim('-', ':').Length == 0 && cell.Contains('-'));

    private static IEnumerable<string> SplitLines(string? text) =>
        string.IsNullOrEmpty(text)
            ? []
            : text.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Split('\n')
                .Select(line => line.TrimEnd());

    private static string FormatDuration(TimeSpan duration) =>
        duration.TotalSeconds >= 1
            ? duration.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture) + " s"
            : duration.TotalMilliseconds.ToString("0", CultureInfo.CurrentCulture) + " ms";

    private static string Encode(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    /// <summary>自包含样式：跟随系统深浅色，打印时一页一张。</summary>
    internal const string Css = """
        :root {
          color-scheme: light dark;
          --bg: #f6f7f9; --card: #ffffff; --text: #1b1f24; --muted: #6b7280;
          --border: #e2e6ea; --warn: #b45309; --warn-bg: rgba(127, 127, 127, .12); --accent: #2f6fed;
          --sb-thumb: rgba(15, 23, 42, .26); --sb-thumb-hover: rgba(15, 23, 42, .42);
        }
        @media (prefers-color-scheme: dark) {
          :root { --bg: #14171c; --card: #1b1f26; --text: #e6e9ee; --muted: #99a2ae;
                  --border: #2a303a; --warn: #fbbf24; --warn-bg: rgba(127, 127, 127, .20); --accent: #7aa2ff;
                  --sb-thumb: rgba(226, 232, 240, .24); --sb-thumb-hover: rgba(226, 232, 240, .40); }
        }
        /* 应用内强制主题时覆盖系统偏好（选择器权重高于 :root） */
        html[data-theme="dark"] { color-scheme: dark;
          --bg: #14171c; --card: #1b1f26; --text: #e6e9ee; --muted: #99a2ae;
          --border: #2a303a; --warn: #fbbf24; --warn-bg: rgba(127, 127, 127, .20); --accent: #7aa2ff;
          --sb-thumb: rgba(226, 232, 240, .24); --sb-thumb-hover: rgba(226, 232, 240, .40); }
        html[data-theme="light"] { color-scheme: light;
          --bg: #f6f7f9; --card: #ffffff; --text: #1b1f24; --muted: #6b7280;
          --border: #e2e6ea; --warn: #b45309; --warn-bg: rgba(127, 127, 127, .12); --accent: #2f6fed;
          --sb-thumb: rgba(15, 23, 42, .26); --sb-thumb-hover: rgba(15, 23, 42, .42); }
        * { box-sizing: border-box; }
        /* 滚动条对齐应用（Avalonia Fluent）：细窄、无箭头、透明轨道、圆角半透明滑块，悬停加深 */
        html { scrollbar-width: thin; scrollbar-color: var(--sb-thumb) transparent; }
        ::-webkit-scrollbar { width: 10px; height: 10px; }
        ::-webkit-scrollbar-track { background: transparent; }
        ::-webkit-scrollbar-thumb { background-color: var(--sb-thumb); border-radius: 999px;
          border: 2px solid transparent; background-clip: padding-box; }
        ::-webkit-scrollbar-thumb:hover { background-color: var(--sb-thumb-hover); }
        ::-webkit-scrollbar-thumb:active { background-color: var(--sb-thumb-hover); }
        ::-webkit-scrollbar-button { display: none; }
        ::-webkit-scrollbar-corner { background: transparent; }
        html, body { margin: 0; padding: 0; background: var(--bg); color: var(--text);
          font-family: "Segoe UI", "PingFang SC", "Hiragino Sans", "Microsoft YaHei", system-ui, sans-serif;
          font-size: 13px; line-height: 1.62; }
        .document { max-width: 840px; margin: 0 auto; padding: 16px 20px 40px; }
        .doc-head { padding: 2px 2px 12px; border-bottom: 1px solid var(--border); margin-bottom: 14px; }
        .doc-title { font-size: 15px; font-weight: 600; word-break: break-all; }
        .doc-meta { font-size: 11.5px; color: var(--muted); margin-top: 4px; word-break: break-all; }
        .page { background: var(--card); border: 1px solid var(--border); border-radius: 10px;
          padding: 14px 16px; margin: 0 0 12px; }
        .page-head { display: flex; justify-content: space-between; gap: 12px;
          font-size: 10.5px; letter-spacing: .04em; color: var(--muted); margin-bottom: 8px; }
        .block { margin: 0 0 10px; }
        .block:last-child { margin-bottom: 0; }
        .block.title { font-weight: 600; margin: 12px 0 8px; }
        .block.title.level-1 { font-size: 19px; }
        .block.title.level-2 { font-size: 16px; }
        .block.title.level-3 { font-size: 14.5px; }
        .block.text p, .block.image p, .block.aux p { margin: 0 0 .55em; white-space: pre-wrap;
          word-break: break-word; }
        .block.text p:last-child, .block.image p:last-child, .block.aux p:last-child { margin-bottom: 0; }
        .block code { background: rgba(127,127,127,.14); border-radius: 3px; padding: 0 3px;
          font-family: ui-monospace, SFMono-Regular, Consolas, monospace; font-size: .95em; }
        .block.list { padding-left: 1.45em; }
        .block.list li { margin: 2px 0; white-space: pre-wrap; word-break: break-word; }
        .block.formula, .block.code { font-family: ui-monospace, SFMono-Regular, Consolas, monospace;
          white-space: pre-wrap; background: rgba(127,127,127,.10); border-radius: 6px;
          padding: 8px 10px; font-size: 12px; }
        /* KaTeX（MathML 输出）：去掉源码块的底色与等宽字体，公式按块居中、超宽时横向滚动 */
        .block.formula.math { background: none; padding: 2px 0; font-family: inherit;
          white-space: normal; overflow-x: auto; overflow-y: hidden; text-align: center; }
        .block.formula.math math { font-size: 1.12em; }
        .block.formula.math .katex { font-size: 1.05em; }
        .block.aux { color: var(--muted); font-size: 11px; border-top: 1px dashed var(--border);
          padding-top: 6px; }
        .block.low { background: var(--warn-bg); border-radius: 6px; padding: 2px 6px;
          margin-left: -6px; margin-right: -6px; box-shadow: inset 2px 0 0 var(--warn); }
        .block.uncertain { border-left: 2px dotted var(--warn); padding-left: 8px; margin-left: -10px; }
        .block.active { outline: 2px solid var(--accent); outline-offset: 2px; border-radius: 4px; }
        /* 表格：结构化块（table.block.table）与 Markdown（Markdig 生成的裸 table）共用一套视觉：
           细边框、表头弱底色并加粗、数据行斑马纹、单元格留白，超宽时横向滚动不撑破正文 */
        .document table { width: 100%; border-collapse: collapse; font-size: 12px;
          margin: 4px 0 14px; border-radius: 6px; }
        .document th, .document td { border: 1px solid var(--border); padding: 7px 10px;
          text-align: left; vertical-align: top; }
        .document th { background: rgba(127,127,127,.10); font-weight: 600; }
        .document tbody tr:nth-child(even) { background: rgba(127,127,127,.045); }
        .block.table { width: 100%; border-collapse: collapse; font-size: 12px; }
        .block.table th, .block.table td { padding: 7px 10px; }
        .block.low.table { padding: 0; margin-left: 0; margin-right: 0; }
        .block.keyvalue { display: grid; grid-template-columns: max-content 1fr;
          gap: 2px 12px; margin: 0 0 10px; }
        .block.keyvalue dt { color: var(--muted); font-size: 11.5px; }
        .block.keyvalue dd { margin: 0; word-break: break-word; }
        .block.keyvalue dd.wide { grid-column: 1 / -1; white-space: pre-wrap; }
        .flag { display: inline-block; margin-right: 4px; padding: 0 4px; border-radius: 4px;
          font-size: 10px; font-weight: 600; color: var(--warn); background: var(--warn-bg); }
        .empty { color: var(--muted); text-align: center; padding: 40px 0; }
        @media print {
          html, body { background: #fff; }
          .document { max-width: none; padding: 0; }
          .page { border: 0; border-radius: 0; margin: 0; page-break-after: always; }
        }
        """;
}
