using System.Net;
using System.Text.RegularExpressions;
using Glyphix.Core.Domain;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// 把 PaddleOCR-VL / llama.cpp VLM 输出的 Markdown 切成版面块。
/// 模型不返回坐标，块位置按阅读顺序纵向堆叠（整页宽），高度按行数估算；
/// 估算总高超出页面时按页面高度等比压缩，避免框跑到页面之外。
/// 表格/公式/列表/代码作为独立块保留原始 Markdown，供导出与预览还原。
/// </summary>
public static class PaddleOcrVlOutputParser
{
    /// <summary>单行估算高度（像素），只影响预览排版，不影响文本内容。</summary>
    public const int LineHeight = 28;

    /// <summary>
    /// 整篇没有空行时，模型常把多句压成一段：按句末切段的最小累积长度。
    /// 阈值太小会把每句话都切成一个块（几百个「整页宽横条」），太大又退回单块。
    /// </summary>
    private const int ParagraphTargetLength = 120;

    private static readonly Regex HtmlRowRegex = new(
        "<tr[^>]*>(.*?)</tr>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex HtmlCellRegex = new(
        "<t[dh][^>]*>(.*?)</t[dh]>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex HtmlTagRegex = new("<[^>]+>", RegexOptions.Compiled);

    private static readonly Regex HtmlBreakRegex = new("<br\\s*/?>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    /// <summary>
    /// 引擎入口：模型返回结构化 JSON（带真实坐标与类型）时按坐标还原版面，
    /// 否则回落到 Markdown 的阅读顺序估算。
    /// </summary>
    public static IReadOnlyList<OcrBlock> ParseResult(string? output, int pageWidth, int pageHeight) =>
        ParseResult(output, pageWidth, pageHeight, out _);

    /// <summary>
    /// 同 <see cref="ParseResult(string?, int, int)"/>，额外给出解析来源：
    /// <paramref name="structured"/> 为 true 表示走了结构化 JSON 分支。
    /// </summary>
    public static IReadOnlyList<OcrBlock> ParseResult(
        string? output,
        int pageWidth,
        int pageHeight,
        out bool structured)
    {
        if (PaddleOcrVlStructuredParser.TryParse(output, pageWidth, pageHeight, out var blocks))
        {
            structured = true;
            return blocks;
        }

        structured = false;
        return Parse(output, pageWidth, pageHeight);
    }

    public static IReadOnlyList<OcrBlock> Parse(string? markdown, int pageWidth, int pageHeight)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return [];
        }

        var width = pageWidth > 0 ? pageWidth : 1000;
        var normalized = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = normalized.Split('\n');

        // 模型常把整篇输出压成「一行一段、没有空行」的一大段文本；此时按句末标点切段，
        // 否则整页只会得到 1 个 block —— HTML 没有结构、叠加视图也只有一个框。
        var splitOnSentenceEnd = !normalized.Contains("\n\n", StringComparison.Ordinal);

        var blocks = new List<OcrBlock>();
        var paragraph = new List<string>();
        var y = 0;

        void FlushParagraph()
        {
            if (paragraph.Count == 0)
            {
                return;
            }

            var text = string.Join('\n', paragraph).Trim();
            paragraph.Clear();
            if (text.Length == 0)
            {
                return;
            }

            var lineCount = Math.Max(1, text.Count(c => c == '\n') + 1);
            y = AddBlock(blocks, text, y, width, lineCount, OcrBlockKind.Text);
        }

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].TrimEnd();
            var trimmed = line.Trim();

            if (trimmed.Length == 0)
            {
                FlushParagraph();
                continue;
            }

            // <otsl> / </otsl> 只是表格容器标记，不能变成正文块
            if (OtslTableConverter.IsContainerLine(trimmed))
            {
                FlushParagraph();
                continue;
            }

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph();
                var code = new List<string>();
                while (index + 1 < lines.Length)
                {
                    index++;
                    if (lines[index].TrimStart().StartsWith("```", StringComparison.Ordinal))
                    {
                        break;
                    }

                    code.Add(lines[index].TrimEnd());
                }

                if (code.Count > 0)
                {
                    var body = string.Join('\n', code);
                    var fencedRows = OtslTableConverter.LooksLikeOtsl(body)
                        ? OtslTableConverter.ToMarkdownRows(body)
                        : [];

                    y = fencedRows.Count > 0
                        ? AddBlock(blocks, string.Join('\n', fencedRows), y, width, fencedRows.Count, OcrBlockKind.Table)
                        : AddBlock(blocks, body, y, width, code.Count, OcrBlockKind.Code);
                }

                continue;
            }

            // OTSL 表格（PaddleOCR-VL 的 Table Recognition 输出），可能把整张表压在一行里
            if (OtslTableConverter.IsOtslLine(trimmed))
            {
                FlushParagraph();
                var otsl = new List<string> { trimmed };
                while (index + 1 < lines.Length && OtslTableConverter.IsOtslLine(lines[index + 1]))
                {
                    index++;
                    otsl.Add(lines[index].Trim());
                }

                var rows = OtslTableConverter.ToMarkdownRows(string.Join('\n', otsl));
                if (rows.Count > 0)
                {
                    y = AddBlock(blocks, string.Join('\n', rows), y, width, rows.Count, OcrBlockKind.Table);
                }

                continue;
            }

            if (IsHtmlTableStart(trimmed))
            {
                FlushParagraph();
                var html = new List<string> { trimmed };
                while (index + 1 < lines.Length
                       && !html[^1].Contains("</table>", StringComparison.OrdinalIgnoreCase))
                {
                    index++;
                    html.Add(lines[index].Trim());
                }

                var rows = HtmlTableToRows(string.Join('\n', html));
                if (rows.Count > 0)
                {
                    y = AddBlock(blocks, string.Join('\n', rows), y, width, rows.Count, OcrBlockKind.Table);
                }

                continue;
            }

            // 管道表（兼容省略首尾竖线的写法），分隔行保留以维持 Markdown/HTML 的表头语义
            if (PipeTableNormalizer.CanStartTable(lines, index))
            {
                FlushParagraph();
                var table = new List<string>();
                while (index < lines.Length && PipeTableNormalizer.IsTableRow(lines[index]))
                {
                    table.Add(lines[index].Trim());
                    index++;
                }

                index--;
                if (table.Count > 0)
                {
                    var rows = PipeTableNormalizer.Normalize(string.Join('\n', table)).Split('\n');
                    y = AddBlock(blocks, string.Join('\n', rows), y, width, rows.Length, OcrBlockKind.Table);
                }

                continue;
            }

            if (trimmed.StartsWith("$$", StringComparison.Ordinal) || trimmed.StartsWith("\\[", StringComparison.Ordinal))
            {
                FlushParagraph();
                var opener = trimmed.StartsWith("$$", StringComparison.Ordinal) ? "$$" : "\\[";
                var closer = opener == "$$" ? "$$" : "\\]";
                var formula = new List<string> { trimmed };
                var bareOpener = string.Equals(trimmed, opener, StringComparison.Ordinal);
                var closedOnSameLine = !bareOpener
                                       && trimmed.Length > opener.Length
                                       && trimmed.EndsWith(closer, StringComparison.Ordinal);

                if (!closedOnSameLine)
                {
                    while (index + 1 < lines.Length)
                    {
                        index++;
                        var next = lines[index].Trim();
                        formula.Add(next);
                        if (next.StartsWith(closer, StringComparison.Ordinal)
                            || next.EndsWith(closer, StringComparison.Ordinal) && next.Length > closer.Length)
                        {
                            break;
                        }
                    }
                }

                y = AddBlock(blocks, string.Join('\n', formula), y, width, formula.Count, OcrBlockKind.Formula);
                continue;
            }

            if (trimmed[0] == '#')
            {
                var level = 0;
                while (level < trimmed.Length && trimmed[level] == '#')
                {
                    level++;
                }

                var title = trimmed[level..].Trim();
                if (title.Length > 0)
                {
                    FlushParagraph();
                    y = AddBlock(blocks, title, y, width, 1, OcrBlockKind.Title, Math.Clamp(level, 1, 6));
                    continue;
                }
            }

            if (IsListItem(trimmed))
            {
                FlushParagraph();
                var items = new List<string>();
                while (index < lines.Length && IsListItem(lines[index].Trim()))
                {
                    items.Add(lines[index].Trim());
                    index++;
                }

                index--;
                y = AddBlock(
                    blocks,
                    string.Join('\n', items),
                    y,
                    width,
                    items.Count,
                    OcrBlockKind.List,
                    items: items);
                continue;
            }

            // 只在累积到一段的体量时才在句末断开：否则一句一块，
            // 单页会产生几百个块，叠加视图变成一叠「整页宽横条」。
            if (splitOnSentenceEnd
                && paragraph.Count > 0
                && EndsSentence(paragraph[^1])
                && ParagraphLength(paragraph) >= ParagraphTargetLength)
            {
                FlushParagraph();
            }

            paragraph.Add(line.Trim());
        }

        FlushParagraph();
        return FitToPage(blocks, width, pageHeight);
    }

    private static int ParagraphLength(List<string> lines)
    {
        var length = 0;
        foreach (var line in lines)
        {
            length += line.Length + 1;
        }

        return length;
    }

    /// <summary>
    /// 估算总高超过页面高度时按比例压缩到页面内：模型不返回坐标，块高只是排版占位，
    /// 但若放任累加，几百个块会把框叠到页面之外（1 个块 28px，449 块就是 12k px）。
    /// </summary>
    private static IReadOnlyList<OcrBlock> FitToPage(List<OcrBlock> blocks, int width, int pageHeight)
    {
        if (pageHeight <= 0 || blocks.Count == 0)
        {
            return blocks;
        }

        var lines = new int[blocks.Count];
        var totalLines = 0;
        for (var index = 0; index < blocks.Count; index++)
        {
            lines[index] = Math.Max(1, (int)Math.Round(blocks[index].Height / (double)LineHeight));
            totalLines += lines[index];
        }

        if (totalLines * LineHeight <= pageHeight)
        {
            return blocks;
        }

        // 用「累计行数的比例端点」定位，而不是逐块取整后累加：
        // 后者会把每块的取整误差攒起来，几百个块足以把最后几块顶出页面。
        var fitted = new List<OcrBlock>(blocks.Count);
        var consumed = 0;
        for (var index = 0; index < blocks.Count; index++)
        {
            var start = (int)Math.Round(pageHeight * (double)consumed / totalLines);
            consumed += lines[index];
            var end = (int)Math.Round(pageHeight * (double)consumed / totalLines);
            var height = Math.Max(1, end - start);

            fitted.Add(blocks[index] with { X = 0, Y = start, Width = width, Height = height });
        }

        return fitted;
    }

    private static int AddBlock(
        List<OcrBlock> blocks,
        string text,
        int y,
        int width,
        int lineCount,
        OcrBlockKind kind,
        int? level = null,
        IReadOnlyList<string>? items = null)
    {
        var height = Math.Max(LineHeight, lineCount * LineHeight);
        blocks.Add(new OcrBlock(text, 0, y, width, height, null, kind)
        {
            Level = level,
            Items = items
        });

        return y + height;
    }

    /// <summary>是否为 HTML 表格开头（MiniCPM 的 <c>Recognition: Table in HTML format</c> / <c>Chart to Table:</c> 输出 HTML）。</summary>
    private static bool IsHtmlTableStart(string line) =>
        line.StartsWith("<table", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 表格结果归一入口：OTSL（PaddleOCR-VL 的表格标签）与 HTML 表格都转成 Markdown 管道表格，
    /// 其余内容原样保留。区域识别、结构化 JSON 与整页解析都走这里。
    /// </summary>
    public static string ConvertTables(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text ?? string.Empty;
        }

        // 顺序：OTSL → HTML → 补齐省略首尾竖线的管道表（模型常见输出）
        return PipeTableNormalizer.Normalize(ConvertHtmlTables(OtslTableConverter.Convert(text)));
    }

    /// <summary>
    /// 把文本中的 HTML 表格就地转成 Markdown 管道表格，其余内容原样保留
    /// （逐区域识别时表格结果是 HTML，需要先转成 IR 认识的形式）。
    /// </summary>
    public static string ConvertHtmlTables(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)
            || text.IndexOf("<table", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return text ?? string.Empty;
        }

        var lines = text.Replace("\r\n", "\n").Split('\n');
        var output = new List<string>(lines.Length);
        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].Trim();
            if (!IsHtmlTableStart(trimmed))
            {
                output.Add(lines[index].TrimEnd('\r'));
                continue;
            }

            var html = new List<string> { trimmed };
            while (index + 1 < lines.Length
                   && !html[^1].Contains("</table>", StringComparison.OrdinalIgnoreCase))
            {
                index++;
                html.Add(lines[index].Trim());
            }

            var rows = HtmlTableToRows(string.Join('\n', html));
            if (rows.Count == 0)
            {
                output.Add(trimmed);
            }
            else
            {
                output.AddRange(rows);
            }
        }

        return string.Join('\n', output).Trim();
    }

    /// <summary>HTML 表格 → Markdown 管道表格；首行作为表头，单元格内的换行与标签压平。</summary>
    private static List<string> HtmlTableToRows(string html)
    {
        var rows = new List<List<string>>();
        foreach (Match row in HtmlRowRegex.Matches(HtmlBreakRegex.Replace(html, " ")))
        {
            var cells = HtmlCellRegex.Matches(row.Groups[1].Value)
                .Select(cell => CleanCell(cell.Groups[1].Value))
                .ToList();

            if (cells.Count > 0)
            {
                rows.Add(cells);
            }
        }

        if (rows.Count == 0)
        {
            return [];
        }

        var columns = rows.Max(row => row.Count);
        var lines = new List<string>(rows.Count * 2);
        for (var index = 0; index < rows.Count; index++)
        {
            var cells = Enumerable.Range(0, columns)
                .Select(column => column < rows[index].Count ? rows[index][column] : string.Empty);
            lines.Add("| " + string.Join(" | ", cells) + " |");

            if (index == 0)
            {
                lines.Add("| " + string.Join(" | ", Enumerable.Repeat("---", columns)) + " |");
            }
        }

        return lines;
    }

    internal static string CleanCell(string value)
    {
        var text = WebUtility.HtmlDecode(HtmlTagRegex.Replace(value, " "));
        text = WhitespaceRegex.Replace(text, " ").Trim();

        // 单元格内的竖线会破坏 Markdown 表格列数，改用全角
        return text.Replace('|', '｜');
    }

    /// <summary>无序或有序列表项（Markdown 的 <c>-</c> / <c>*</c> / <c>1.</c>，以及常见项目符号）。</summary>
    private static bool IsListItem(string line)
    {
        if (line.Length < 2)
        {
            return false;
        }

        if (line[0] is '-' or '*' or '•' or '·' or '–' or '—')
        {
            return line.Length > 1 && (line[1] == ' ' || char.IsLetterOrDigit(line[1]));
        }

        var separator = line.IndexOfAny(['.', ')', '、']);
        if (separator is <= 0 or > 3)
        {
            return false;
        }

        for (var i = 0; i < separator; i++)
        {
            if (!char.IsDigit(line[i]))
            {
                return false;
            }
        }

        return separator + 1 < line.Length && line[separator + 1] == ' ';
    }

    /// <summary>句子已结束：下一行应另起一段（仅在整篇没有空行时启用）。</summary>
    private static bool EndsSentence(string line)
    {
        var trimmed = line.TrimEnd(' ', '"', '\'', '」', '』', '）', ')', '】', '》');
        return trimmed.Length > 0 && trimmed[^1] is '。' or '！' or '？' or '；' or '.' or '!' or '?' or ';' or '：' or ':';
    }
}
