using System.Text.RegularExpressions;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// OTSL（OmniDocBench Table Structure Language）→ Markdown 管道表格。
/// PaddleOCR-VL 的表格任务（<c>Table Recognition:</c>）按 OTSL 输出：
/// 单元格标签 <c>&lt;fcel&gt;</c>（有内容）/ <c>&lt;ecel&gt;</c>（空）/ <c>&lt;ched&gt;</c>（列头）/
/// <c>&lt;rhed&gt;</c>（行头），合并标签 <c>&lt;lcel&gt;</c>（左合并）/ <c>&lt;ucel&gt;</c>（上合并）/
/// <c>&lt;xcel&gt;</c>（交叉合并），行分隔 <c>&lt;nl&gt;</c> 与 <c>&lt;srow&gt;</c>。
/// Markdown 没有合并单元格，合并位置的后续格输出空串以保持列对齐（内容留在起始格）。
/// </summary>
public static class OtslTableConverter
{
    /// <summary>OTSL 标签（含行分隔）；标签名后允许空白与自闭合斜杠。</summary>
    private static readonly Regex TagRegex = new(
        @"<(fcel|ecel|lcel|ucel|xcel|ched|rhed|srow|nl)\s*/?\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>只匹配单元格类标签，用于判断一段文本是否为 OTSL。</summary>
    private static readonly Regex CellTagRegex = new(
        @"<(fcel|ecel|lcel|ucel|xcel|ched|rhed)\s*/?\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// 合并标签：行首紧跟着 <c>&lt;lcel&gt;</c> 的文字只能是它左侧（行首）那一格的内容，
    /// 说明这一行的首格省略了 <c>&lt;fcel&gt;</c>（PaddleOCR-VL 1.6 的常见写法）。
    /// </summary>
    private static readonly Regex MergeTagRegex = new(
        @"^<(lcel|ucel|xcel)\s*/?\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BreakRegex = new("<br\\s*/?>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// OTSL 容器标签：部分模型用 <c>&lt;otsl&gt;…&lt;/otsl&gt;</c> 包裹整张表。
    /// 它不产生单元格，转换前必须剥离，否则会作为正文残留在表格前后并破坏 Markdown 表格解析。
    /// </summary>
    private static readonly Regex ContainerTagRegex = new(@"</?otsl\s*/?>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>markdown 围栏行（<c>```</c> / <c>```otsl</c>）。</summary>
    private static readonly Regex FenceRegex = new(@"^```[A-Za-z0-9_+-]*\s*$", RegexOptions.Compiled);

    /// <summary>文本中是否含 OTSL 单元格标签。</summary>
    public static bool LooksLikeOtsl(string? text) =>
        !string.IsNullOrWhiteSpace(text) && CellTagRegex.IsMatch(text);

    /// <summary>该行是否只是 OTSL 容器标签（<c>&lt;otsl&gt;</c> / <c>&lt;/otsl&gt;</c>）。</summary>
    public static bool IsContainerLine(string? line) =>
        !string.IsNullOrWhiteSpace(line)
        && ContainerTagRegex.IsMatch(line)
        && ContainerTagRegex.Replace(line, string.Empty).Trim().Length == 0;

    /// <summary>
    /// 该行是否是 OTSL 行（逐行解析时用于切出表格段，<c>&lt;nl&gt;</c> 独占一行也算）。
    /// 除标签开头的标准写法外，也认「正文开头 + 合并标签 + <c>&lt;nl&gt;</c> 收尾」的变体：
    /// PaddleOCR-VL 1.6 的行首单元格常常省略 <c>&lt;fcel&gt;</c>，直接写文字。
    /// </summary>
    public static bool IsOtslLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var trimmed = line.Trim();
        if (trimmed[0] == '<')
        {
            return TagRegex.IsMatch(trimmed);
        }

        return trimmed.Contains("<nl", StringComparison.OrdinalIgnoreCase)
               && MergeTagRegex.IsMatch(FirstTagSuffix(trimmed));
    }

    /// <summary>取首个单元格标签起的一段文本，便于判断它是合并标签还是普通格标签。</summary>
    private static string FirstTagSuffix(string line)
    {
        var match = CellTagRegex.Match(line);
        return match.Success ? line[match.Index..] : string.Empty;
    }

    /// <summary>整段 OTSL → Markdown 管道表格文本；解析不出单元格时返回空串。</summary>
    public static string ToMarkdownTable(string? otsl) => ToMarkdownTable(otsl, out _);

    /// <summary>
    /// 同 <see cref="ToMarkdownTable(string?)"/>，<paramref name="trailing"/> 返回表格结束后
    /// 残留的文本（例如同一行里跟在 OTSL 之后的 HTML 表格），避免转换时静默丢内容。
    /// </summary>
    public static string ToMarkdownTable(string? otsl, out string trailing)
    {
        trailing = string.Empty;
        if (string.IsNullOrWhiteSpace(otsl))
        {
            return string.Empty;
        }

        var rows = ToMarkdownRows(otsl, out trailing);
        return rows.Count == 0 ? string.Empty : string.Join('\n', rows);
    }

    /// <summary>OTSL → 管道表格的行（首行作表头并补分隔行），便于按行数估算块高度。</summary>
    internal static List<string> ToMarkdownRows(string otsl) => ToMarkdownRows(otsl, out _);

    internal static List<string> ToMarkdownRows(string otsl, out string trailing)
    {
        var rows = ParseRows(Normalize(otsl), out trailing);
        if (rows.Count == 0)
        {
            return [];
        }

        var columns = rows.Max(row => row.Count);
        if (columns == 0)
        {
            return [];
        }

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

    /// <summary>
    /// 把文本中的 OTSL 表格就地转成 Markdown 管道表格，其余内容原样保留
    /// （逐区域识别与结构化 JSON 两条路径共用）。
    /// </summary>
    public static string Convert(string? text)
    {
        if (!LooksLikeOtsl(text))
        {
            return text ?? string.Empty;
        }

        // 整段被 markdown 围栏包裹时先拆围栏，避免 ``` 行混进正文
        if (TryUnwrapFence(text!, out var fenced))
        {
            return Convert(fenced);
        }

        var lines = text!.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var output = new List<string>(lines.Length + 4);
        var buffer = new List<string>();

        void Flush()
        {
            if (buffer.Count == 0)
            {
                return;
            }

            var table = ToMarkdownTable(string.Join('\n', buffer), out var trailing);
            buffer.Clear();
            if (table.Length > 0)
            {
                output.Add(table);
            }

            if (trailing.Length > 0)
            {
                output.Add(trailing);
            }
        }

        foreach (var rawLine in lines)
        {
            // <otsl> / </otsl> 只是容器标记，丢弃；同一行里的容器标签随后一并剥离
            if (IsContainerLine(rawLine))
            {
                Flush();
                continue;
            }

            var line = ContainerTagRegex.Replace(rawLine, " ");
            var cellMatch = CellTagRegex.Match(line);
            var rowMarkOnly = !cellMatch.Success && IsOtslLine(line);
            if (!cellMatch.Success && !rowMarkOnly)
            {
                Flush();
                output.Add(rawLine);
                continue;
            }

            // 标签前的说明文字（如「如下表：<fcel>…」）单独成行，不并入表格；
            // 但若紧跟的是合并标签，那段文字就是行首格的内容（该行省略了 <fcel>），必须留在表格里。
            var tagStart = cellMatch.Success ? cellMatch.Index : TagRegex.Match(line).Index;
            var prefix = line[..tagStart].Trim();
            var leadingIsCell = prefix.Length > 0 && MergeTagRegex.IsMatch(line[tagStart..]);
            if (prefix.Length > 0 && !leadingIsCell)
            {
                Flush();
                output.Add(prefix);
            }

            buffer.Add((leadingIsCell ? line : line[tagStart..]).Trim());
        }

        Flush();
        return string.Join('\n', output).Trim();
    }

    /// <summary>剥离容器标签与围栏，得到纯 OTSL 正文。</summary>
    private static string Normalize(string text)
    {
        var value = ContainerTagRegex.Replace(text, " ");
        return TryUnwrapFence(value, out var body) ? body : value;
    }

    /// <summary>整段被 markdown 围栏（<c>```</c> / <c>```otsl</c>）包裹时取出其中内容。</summary>
    private static bool TryUnwrapFence(string text, out string body)
    {
        body = text;
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        var start = 0;
        while (start < lines.Length && lines[start].Trim().Length == 0)
        {
            start++;
        }

        if (start >= lines.Length || !FenceRegex.IsMatch(lines[start].Trim()))
        {
            return false;
        }

        var end = lines.Length - 1;
        while (end > start && lines[end].Trim().Length == 0)
        {
            end--;
        }

        if (end <= start || !lines[end].Trim().StartsWith("```", StringComparison.Ordinal))
        {
            return false;
        }

        body = string.Join('\n', lines[(start + 1)..end]);
        return true;
    }

    private static List<List<string>> ParseRows(string otsl, out string trailing)
    {
        var rows = new List<List<string>>();
        var cells = new List<string>();
        var matches = TagRegex.Matches(otsl);
        var lastContent = string.Empty;
        var lastIsRowBreak = false;
        var segmentStart = 0;

        for (var index = 0; index < matches.Count; index++)
        {
            var tag = matches[index];
            var label = tag.Groups[1].Value.ToLowerInvariant();
            var contentEnd = index + 1 < matches.Count ? matches[index + 1].Index : otsl.Length;
            var content = otsl[(tag.Index + tag.Length)..contentEnd];

            // 行首没有被标签覆盖的文字：PaddleOCR-VL 1.6 常常省略首格的 <fcel>，
            // 直接写单元格文字（后面紧跟 <lcel> 等合并标签）。漏掉它会整行左移、丢掉首格。
            if (cells.Count == 0 && otsl[segmentStart..tag.Index].Trim() is { Length: > 0 } leading)
            {
                cells.Add(PaddleOcrVlOutputParser.CleanCell(BreakRegex.Replace(leading, " ")));
            }

            segmentStart = tag.Index + tag.Length;
            lastContent = content;
            lastIsRowBreak = label is "nl" or "srow";

            if (label is "nl" or "srow")
            {
                // <srow> 出现在行首时只标记行开始，不产生空行
                if (cells.Count > 0)
                {
                    rows.Add(cells);
                    cells = [];
                }

                continue;
            }

            // <ecel> 是显式空格；合并标签（lcel/ucel/xcel）的后续格留空占位
            cells.Add(label == "ecel" || label is "lcel" or "ucel" or "xcel"
                ? string.Empty
                : PaddleOcrVlOutputParser.CleanCell(BreakRegex.Replace(content, " ")));
        }

        if (cells.Count > 0)
        {
            rows.Add(cells);
        }

        // 行分隔标签之后的内容不属于任何单元格（同一行里跟在表格后的文本）
        trailing = lastIsRowBreak ? lastContent.Trim() : string.Empty;
        return rows;
    }
}
