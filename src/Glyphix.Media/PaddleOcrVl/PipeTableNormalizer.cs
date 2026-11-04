namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// Markdown 管道表规范化。PaddleOCR-VL 的表格结果经常省略首尾管道符（<c>商品 | 数量</c> 而不是
/// <c>| 商品 | 数量 |</c>），而下游（<c>PaddleOcrVlOutputParser.IsTableLine</c>、
/// <c>ResultHtmlRenderer.TryAppendTable</c>、<c>ResultMarkdownRenderer</c>）都以行首 <c>|</c> 判定表格，
/// 于是整张表退化成正文。这里把「表头 + 分隔行 + 数据行」的块统一补齐成标准管道表（幂等）。
/// </summary>
public static class PipeTableNormalizer
{
    /// <summary>该行是否是表格行（含管道符，且不是代码围栏）。</summary>
    public static bool IsTableRow(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var trimmed = line.TrimStart();
        return !trimmed.StartsWith("```", StringComparison.Ordinal) && trimmed.Contains('|', StringComparison.Ordinal);
    }

    /// <summary>该行是否是 Markdown 表头分隔行（<c>---</c> / <c>:---:</c> 组合）。</summary>
    public static bool IsSeparator(string? line)
    {
        if (!IsTableRow(line))
        {
            return false;
        }

        var cells = SplitCells(line!);
        return cells.Count > 0 && cells.All(cell => cell.Length > 0 && cell.Contains('-') && cell.Trim('-', ':').Length == 0);
    }

    /// <summary>
    /// 该行是否可以开启一个表格块：下一行是分隔行（标准 Markdown 表格），
    /// 或者本行以 <c>|</c> 开头且至少两个管道符（模型输出的无分隔行表格）。
    /// </summary>
    public static bool CanStartTable(IReadOnlyList<string> lines, int index)
    {
        if (index < 0 || index >= lines.Count || !IsTableRow(lines[index]))
        {
            return false;
        }

        if (index + 1 < lines.Count && IsSeparator(lines[index + 1]))
        {
            return true;
        }

        var trimmed = lines[index].TrimStart();
        return trimmed.StartsWith('|') && trimmed.Count(character => character == '|') >= 2;
    }

    /// <summary>把文本中的管道表补齐首尾 <c>|</c>；已是标准格式时原样返回。</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !text.Contains('|', StringComparison.Ordinal))
        {
            return text ?? string.Empty;
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        var output = new List<string>(lines.Length + 4);
        var inFence = false;
        for (var index = 0; index < lines.Length; index++)
        {
            // 代码围栏里的管道符不是表格
            if (lines[index].TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inFence = !inFence;
                output.Add(lines[index]);
                continue;
            }

            if (inFence || !CanStartTable(lines, index))
            {
                output.Add(lines[index]);
                continue;
            }

            while (index < lines.Length && IsTableRow(lines[index]))
            {
                output.Add(FormatRow(lines[index]));
                index++;
            }

            index--;
        }

        return string.Join('\n', output);
    }

    /// <summary>按未转义的 <c>|</c> 切分单元格（首尾管道可省略）。</summary>
    internal static List<string> SplitCells(string line)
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

    private static string FormatRow(string line) => "| " + string.Join(" | ", SplitCells(line)) + " |";
}
