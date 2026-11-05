namespace Glyphix.Core.Services;

/// <summary>
/// 表格块原文（Markdown 管道表）→ 行列网格：docx / xlsx 导出共用同一套解析，
/// 避免两处各写一份导致「预览是表格、导出却是原文」的偏差。
/// </summary>
internal static class TableGrid
{
    /// <summary>
    /// 解析管道表；返回 null 表示不是可用表格（没有管道行、或列数不足 <paramref name="minColumns"/>）。
    /// 分隔行 <c>|---|---|</c> 与不含 <c>|</c> 的行会被丢弃（后者是混进表格块的容器标签）。
    /// </summary>
    public static List<string[]>? Parse(string? text, int minColumns = 2)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var rows = new List<string[]>();
        foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || !line.Contains('|', StringComparison.Ordinal))
            {
                continue;
            }

            var cells = line.Trim('|')
                .Split('|')
                .Select(cell => cell.Trim())
                .ToArray();

            if (cells.Length == 0 || IsSeparatorRow(cells))
            {
                continue;
            }

            rows.Add(cells);
        }

        return rows.Count == 0 || ColumnCount(rows) < minColumns ? null : rows;
    }

    /// <summary>网格列数（各行长度可能不一致，按最长行算）。</summary>
    public static int ColumnCount(IReadOnlyList<string[]> rows)
    {
        var columns = 0;
        foreach (var row in rows)
        {
            columns = Math.Max(columns, row.Length);
        }

        return columns;
    }

    private static bool IsSeparatorRow(string[] cells) =>
        cells.All(cell => cell.Length > 0 && cell.All(ch => ch is '-' or ':' or ' '));
}
