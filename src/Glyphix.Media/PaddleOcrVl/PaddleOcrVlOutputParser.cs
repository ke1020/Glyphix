using Glyphix.Core.Domain;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// 把 PaddleOCR-VL 输出的 Markdown 切成版面块。
/// 模型不返回坐标，块位置按阅读顺序纵向堆叠（整页宽），高度按行数估算；
/// 表格/公式作为独立块保留原始 Markdown，供导出时还原。
/// </summary>
public static class PaddleOcrVlOutputParser
{
    /// <summary>单行估算高度（像素），只影响预览排版，不影响文本内容。</summary>
    public const int LineHeight = 28;

    public static IReadOnlyList<OcrBlock> Parse(string? markdown, int pageWidth, int pageHeight)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return [];
        }

        var width = pageWidth > 0 ? pageWidth : 1000;
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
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

            if (IsTableLine(trimmed))
            {
                FlushParagraph();
                var table = new List<string>();
                while (index < lines.Length && IsTableLine(lines[index].Trim()))
                {
                    var row = lines[index].Trim();
                    if (!IsTableSeparator(row))
                    {
                        table.Add(row);
                    }

                    index++;
                }

                index--;
                if (table.Count > 0)
                {
                    y = AddBlock(blocks, string.Join('\n', table), y, width, table.Count, OcrBlockKind.Table);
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
                    y = AddBlock(blocks, title, y, width, 1, OcrBlockKind.Title);
                    continue;
                }
            }

            paragraph.Add(line);
        }

        FlushParagraph();
        return blocks;
    }

    private static int AddBlock(
        List<OcrBlock> blocks,
        string text,
        int y,
        int width,
        int lineCount,
        OcrBlockKind kind)
    {
        var height = Math.Max(LineHeight, lineCount * LineHeight);
        blocks.Add(new OcrBlock(text, 0, y, width, height, null, kind));
        return y + height;
    }

    private static bool IsTableLine(string line) =>
        line.Length > 0 && line[0] == '|' && line.Count(c => c == '|') >= 2;

    private static bool IsTableSeparator(string line) =>
        line.All(c => c is '|' or '-' or ':' or ' ');

}
