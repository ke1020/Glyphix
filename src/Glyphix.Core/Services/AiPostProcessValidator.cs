using System.Text;
using System.Text.RegularExpressions;
using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>
/// 校验闸门（设计 §8）：模型输出只是「建议」，必须逐条过规则才允许写回 IR。
/// 纯函数、无 IO；拒绝原因见 <see cref="AiRejectReason"/>。
/// </summary>
public static class AiPostProcessValidator
{
    /// <summary>输出/原文长度比的允许区间；超出视为扩写或截断。</summary>
    private const double MinLengthRatio = 0.7;
    private const double MaxLengthRatio = 1.3;

    private const int MaxTitleLevel = 6;

    /// <summary>数字/日期/金额 token：从第一个数字起，连带其后常见的分隔与单位符号。</summary>
    private static readonly Regex NumberTokenRegex = new(@"\d[\d.,:/%-]*", RegexOptions.Compiled);

    /// <summary>按请求上下文校验一批编辑；返回已归一的接受项与全部决策。</summary>
    public static AiValidationResult Validate(
        OcrResult result,
        IReadOnlyList<AiCandidateBlock> requested,
        IReadOnlyList<AiBlockEdit> edits,
        AiPostProcessOptions options)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(edits);
        ArgumentNullException.ThrowIfNull(options);

        var lookup = new Dictionary<(int Page, int Index), AiCandidateBlock>();
        foreach (var candidate in requested)
        {
            lookup[(candidate.PageNumber, candidate.BlockIndex)] = candidate;
        }

        var accepted = new List<AiBlockEdit>(edits.Count);
        var decisions = new List<AiBlockDecision>(edits.Count);
        var seen = new HashSet<(int Page, int Index)>();

        foreach (var edit in edits)
        {
            var key = (edit.PageNumber, edit.BlockIndex);
            if (!seen.Add(key))
            {
                decisions.Add(AiBlockDecision.Reject(edit.PageNumber, edit.BlockIndex, AiRejectReason.DuplicateEdit));
                continue;
            }

            if (!lookup.TryGetValue(key, out var candidate))
            {
                decisions.Add(AiBlockDecision.Reject(edit.PageNumber, edit.BlockIndex, AiRejectReason.UnknownBlock));
                continue;
            }

            if (TryValidate(candidate.Block, edit, options, out var normalized, out var reason))
            {
                accepted.Add(normalized!);
                decisions.Add(AiBlockDecision.Accept(edit.PageNumber, edit.BlockIndex));
            }
            else
            {
                decisions.Add(AiBlockDecision.Reject(edit.PageNumber, edit.BlockIndex, reason));
            }
        }

        return new AiValidationResult(accepted, decisions);
    }

    private static bool TryValidate(
        OcrBlock block,
        AiBlockEdit edit,
        AiPostProcessOptions options,
        out AiBlockEdit? normalized,
        out AiRejectReason reason)
    {
        normalized = null;
        reason = default;

        // 1) 结构合法：层级只允许 Title 改，范围 1–6。
        if (edit.Level is { } level && (block.Kind != OcrBlockKind.Title || level is < 1 or > MaxTitleLevel))
        {
            reason = AiRejectReason.InvalidLevel;
            return false;
        }

        // 2) 列表项只允许 List 改，且不能改成空列表。
        if (edit.Items is { } items && (block.Kind != OcrBlockKind.List || !IsValidItems(items)))
        {
            reason = AiRejectReason.InvalidItems;
            return false;
        }

        // 3) 模型把表格给到了非表格块：形态不符。
        if (edit.Table is not null && block.Kind != OcrBlockKind.Table)
        {
            reason = AiRejectReason.TableShapeMismatch;
            return false;
        }

        // 4) 只带 uncertain 标记：不涉及文本改动，直接接受。
        if (edit.Text is null && edit.Table is null)
        {
            normalized = edit;
            return true;
        }

        var original = block.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(original))
        {
            reason = AiRejectReason.EmptyText;
            return false;
        }

        if (!TryBuildComparable(block, edit, original, out var editedText, out var originalComparable,
                out var editedComparable, out reason))
        {
            return false;
        }

        // 5) 没有任何实际改动：模型常把「不需要修改」的块原样返回（提示词里明确禁止，但不保证遵守）。
        //    这类编辑不写回、不打 AI 标，否则预览会出现「AI 校对」而正文与原文完全相同。
        if (!HasContentChange(block, edit, editedText))
        {
            // 文本没变但仍要求标记不确定：保留标记，只写回 uncertain。
            if (edit.Uncertain && !block.Uncertain)
            {
                normalized = edit;
                return true;
            }

            reason = AiRejectReason.NoChange;
            return false;
        }

        if (string.IsNullOrWhiteSpace(editedComparable))
        {
            reason = AiRejectReason.EmptyText;
            return false;
        }

        // 6) 内容红线：不允许整句/整段被删。
        if (CharacterLossRatio(originalComparable, editedComparable) > options.MaxCharacterLossRatio)
        {
            reason = AiRejectReason.CharacterLoss;
            return false;
        }

        // 7) 数字/日期/金额 token 必须完全一致（规范 §4.3：零改写，宁可拒绝）。
        if (!SameNumberTokens(originalComparable, editedComparable))
        {
            reason = AiRejectReason.NumberMismatch;
            return false;
        }

        // 8) 长度比兜底：防模型扩写或截断。按非空白字符比——合并硬换行/去空格属于正常整理，
        //    若按原始长度比，正常的去空格会被误判为截断。
        var ratio = (double)ContentLength(editedComparable) / Math.Max(1, ContentLength(originalComparable));
        if (ratio is < MinLengthRatio or > MaxLengthRatio)
        {
            reason = AiRejectReason.LengthOutOfRange;
            return false;
        }

        normalized = edit.Table is null ? edit : edit with { Table = null };
        normalized = normalized with { Text = editedText };
        return true;
    }

    /// <summary>
    /// 生成「可比对文本」：普通块直接用文本；表格块把二维数组归一成管道表，
    /// 再用单元格内容比对（原文的分隔行、对齐冒号不参与比较，否则字符丢失率必然超阈值）。
    /// </summary>
    private static bool TryBuildComparable(
        OcrBlock block,
        AiBlockEdit edit,
        string original,
        out string editedText,
        out string originalComparable,
        out string editedComparable,
        out AiRejectReason reason)
    {
        reason = default;
        originalComparable = original;
        editedComparable = original;
        editedText = edit.Text ?? original;

        if (block.Kind != OcrBlockKind.Table)
        {
            originalComparable = original;
            editedComparable = editedText;
            return true;
        }

        var originalTable = TableGrid.Parse(original, minColumns: 1);
        editedText = edit.Table is null ? editedText : BuildPipeTable(edit.Table);
        var editedTable = TableGrid.Parse(editedText, minColumns: 1);

        if (editedTable is null)
        {
            // 表格被模型改成了非表格文本：按形态不符拒绝，避免结构信息丢失。
            if (originalTable is not null)
            {
                reason = AiRejectReason.TableShapeMismatch;
                return false;
            }

            originalComparable = original;
            editedComparable = editedText;
            return true;
        }

        if (originalTable is not null && !SameShape(originalTable, editedTable))
        {
            reason = AiRejectReason.TableShapeMismatch;
            return false;
        }

        originalComparable = FlattenCells(originalTable) ?? original;
        editedComparable = FlattenCells(editedTable) ?? editedText;
        return true;
    }

    /// <summary>
    /// 编辑是否真的改了内容：文本（行尾统一 + 去首尾空白后逐字比对）、标题层级、列表项。
    /// 只差空白/换行的「整理」仍算改动——合并段内硬换行正是后处理的主要价值。
    /// </summary>
    private static bool HasContentChange(OcrBlock block, AiBlockEdit edit, string editedText)
    {
        if (!string.Equals(
                NormalizeForComparison(editedText),
                NormalizeForComparison(block.Text ?? string.Empty),
                StringComparison.Ordinal))
        {
            return true;
        }

        if (edit.Level is { } level && level != block.Level)
        {
            return true;
        }

        return edit.Items is { } items && !items.SequenceEqual(block.Items ?? []);
    }

    private static string NormalizeForComparison(string value) => value.ReplaceLineEndings("\n").Trim();

    private static bool IsValidItems(IReadOnlyList<string> items) =>
        items.Count > 0 && items.All(item => !string.IsNullOrWhiteSpace(item));

    private static bool SameShape(List<string[]> original, List<string[]> edited) =>
        original.Count == edited.Count
        && TableGrid.ColumnCount(original) == TableGrid.ColumnCount(edited)
        && original.Sum(row => row.Length) == edited.Sum(row => row.Length);

    private static string? FlattenCells(List<string[]>? rows) =>
        rows is null ? null : string.Join("\n", rows.SelectMany(row => row));

    /// <summary>二维数组 → 管道表文本；单元格里的 <c>|</c> 换成全角，避免破坏列分隔。</summary>
    private static string BuildPipeTable(IReadOnlyList<IReadOnlyList<string>> table)
    {
        var builder = new StringBuilder();
        foreach (var row in table)
        {
            builder.Append('|');
            foreach (var cell in row)
            {
                builder.Append(' ').Append(SanitizeCell(cell)).Append(" |");
            }

            builder.Append('\n');
        }

        return builder.ToString().TrimEnd('\n');
    }

    private static string SanitizeCell(string? cell) =>
        (cell ?? string.Empty)
        .Replace('|', '｜')
        .Replace("\r\n", " ", StringComparison.Ordinal)
        .Replace('\n', ' ')
        .Trim();

    /// <summary>
    /// 字符多重集丢失率（O(n)）：统计原文里「新文本没有对应数量」的非空白字符占比。
    /// 换行/空格的增删不算丢失；多出来的字符由长度比兜底。
    /// </summary>
    private static double CharacterLossRatio(string original, string edited)
    {
        var remaining = new Dictionary<char, int>();
        var total = 0;
        foreach (var ch in original)
        {
            if (char.IsWhiteSpace(ch))
            {
                continue;
            }

            remaining[ch] = remaining.TryGetValue(ch, out var count) ? count + 1 : 1;
            total++;
        }

        if (total == 0)
        {
            return 0;
        }

        foreach (var ch in edited)
        {
            if (char.IsWhiteSpace(ch))
            {
                continue;
            }

            if (remaining.TryGetValue(ch, out var count) && count > 0)
            {
                remaining[ch] = count - 1;
            }
        }

        var lost = remaining.Values.Sum();
        return (double)lost / total;
    }

    private static int ContentLength(string value) => value.Count(ch => !char.IsWhiteSpace(ch));

    private static bool SameNumberTokens(string original, string edited)
    {
        var left = NumberTokenRegex.Matches(original).Select(match => match.Value).ToArray();
        var right = NumberTokenRegex.Matches(edited).Select(match => match.Value).ToArray();
        if (left.Length != right.Length)
        {
            return false;
        }

        Array.Sort(left, StringComparer.Ordinal);
        Array.Sort(right, StringComparer.Ordinal);
        return left.SequenceEqual(right, StringComparer.Ordinal);
    }
}
