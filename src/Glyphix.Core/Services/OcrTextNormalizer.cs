using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>
/// 块文本的确定性整理（与 AI 校对无关，不联网、不看开关）：
/// 把扫描/排版宽度造成的硬换行合回一段，并处理英文行尾连字符断词。
/// 只作用于自然语言块（标题、正文、页眉页脚脚注），表格/代码/公式/列表/图片原文不动。
/// </summary>
public static class OcrTextNormalizer
{
    /// <summary>整份结果的整理入口：逐页逐块处理，没有任何块变化时原样返回同一个实例。</summary>
    public static OcrResult Normalize(OcrResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Pages.Count == 0)
        {
            return result;
        }

        var changed = false;
        var pages = new OcrPage[result.Pages.Count];
        for (var index = 0; index < result.Pages.Count; index++)
        {
            var page = result.Pages[index];
            var blocks = NormalizeBlocks(page.Blocks);
            if (!ReferenceEquals(blocks, page.Blocks))
            {
                page = page with { Blocks = blocks };
                changed = true;
            }

            pages[index] = page;
        }

        return changed ? result with { Pages = pages } : result;
    }

    /// <summary>按块类型决定是否整理；不需要动手的块保持原引用。</summary>
    public static IReadOnlyList<OcrBlock> NormalizeBlocks(IReadOnlyList<OcrBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        if (blocks.Count == 0)
        {
            return blocks;
        }

        var changed = false;
        var normalized = new OcrBlock[blocks.Count];
        for (var index = 0; index < blocks.Count; index++)
        {
            var block = blocks[index];
            if (ShouldNormalize(block.Kind))
            {
                var text = MergeLines(block.Text);
                if (!string.Equals(text, block.Text, StringComparison.Ordinal))
                {
                    block = block with { Text = text };
                    changed = true;
                }
            }

            normalized[index] = block;
        }

        return changed ? normalized : blocks;
    }

    /// <summary>
    /// 合并段内硬换行：中文（含全角标点、假名、韩文）直接拼接，西文单词之间补一个空格；
    /// 行尾连字符且下一行小写字母开头时直接粘成整词（exam- / ple → example）。
    /// 空行视为段落边界，原样保留。
    /// </summary>
    public static string MergeLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.IndexOfAny(['\n', '\r']) < 0)
        {
            return text;
        }

        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var merged = new List<string>(lines.Length);
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                merged.Add(string.Empty);
                continue;
            }

            if (merged.Count == 0 || merged[^1].Length == 0)
            {
                merged.Add(line);
                continue;
            }

            // null 表示这一对不能合并（专名/URL 的行尾连字符）：保留换行，宁可不动也不改错
            if (TryJoin(merged[^1], line) is { } joined)
            {
                merged[^1] = joined;
            }
            else
            {
                merged.Add(line);
            }
        }

        return string.Join('\n', merged);
    }

    /// <summary>能安全合并的自然语言块；其余（表格/代码/公式/列表/图片等）保持原样。</summary>
    private static bool ShouldNormalize(OcrBlockKind kind) => kind is OcrBlockKind.Text
        or OcrBlockKind.Title
        or OcrBlockKind.Header
        or OcrBlockKind.Footer
        or OcrBlockKind.Footnote;

    /// <summary>合并两行；返回 null 表示这一对保持原样（不合并）。</summary>
    private static string? TryJoin(string previous, string next)
    {
        // 行尾是连字符：能确定是断词就去掉连字符粘成整词，否则（专名/缩写/URL）原样保留换行
        if (previous[^1] is '-' or '\u2010' or '\u00AD')
        {
            return TryGlueHyphenated(previous, next, out var glued) ? glued : null;
        }

        // 两侧都是西文字母/数字：属于同一英文段落的折行，补一个空格
        if (IsLatinWordChar(previous[^1]) && IsLatinWordChar(next[0]))
        {
            return previous + " " + next;
        }

        // 涉及中日韩文字或其标点：中文换行不占位，直接拼接
        return previous + next;
    }

    /// <summary>
    /// 行尾连字符断词：<c>exam-</c> + <c>ple</c> → <c>example</c>。
    /// 专名/缩写（行尾词以大写字母结尾，或下一行大写开头）、URL、路径不处理。
    /// </summary>
    private static bool TryGlueHyphenated(string previous, string next, out string merged)
    {
        merged = string.Empty;
        if (previous.Length < 2)
        {
            return false;
        }

        // 半角连字符、Unicode 连字符、软连字符都按断词处理
        if (previous[^1] is not ('-' or '\u2010' or '\u00AD'))
        {
            return false;
        }

        // 连字符前必须是字母，下一行必须以字母开头（数字、标点不粘）
        if (!char.IsLetter(previous[^2]) || next.Length == 0 || !char.IsLetter(next[0]))
        {
            return false;
        }

        // 专名/缩写：PP- / AI- 这类词内连字符是固定写法，删掉会改错原文；
        // 下一行大写开头（Git- / Hub）同理，交回普通折行由调用方决定是否补空格。
        if (char.IsUpper(previous[^2]) || char.IsUpper(next[0]))
        {
            return false;
        }

        // URL / 路径：连字符是地址的一部分
        if (previous.Contains("://", StringComparison.Ordinal)
            || previous.Contains("www.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        merged = string.Concat(previous.AsSpan(0, previous.Length - 1), next);
        return true;
    }

    /// <summary>西文单词字符：CJK 及全角区段之外的字母与数字。</summary>
    private static bool IsLatinWordChar(char value) => value < 0x2E80 && char.IsLetterOrDigit(value);
}
