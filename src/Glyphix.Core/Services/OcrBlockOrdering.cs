using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>
/// 阅读顺序（规范 §3.3）：<c>readingOrder</c> 优先，缺失的块保持原始顺序稳定排在后面。
/// 预览各视图与导出都必须走这里，禁止按 y 简单排序。
/// </summary>
public static class OcrBlockOrdering
{
    public static IReadOnlyList<OcrBlock> Order(IReadOnlyList<OcrBlock> blocks) =>
        [.. OrderWithIndex(blocks).Select(item => item.Block)];

    /// <summary>同 <see cref="Order(IReadOnlyList{OcrBlock})"/>，但保留块在原始数组中的下标（用于稳定 block id）。</summary>
    public static IReadOnlyList<(OcrBlock Block, int Index)> OrderWithIndex(IReadOnlyList<OcrBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);

        return
        [
            .. blocks
                .Select((block, index) => (Block: block, Index: index))
                .OrderBy(item => item.Block.ReadingOrder ?? int.MaxValue)
                .ThenBy(item => item.Index)
        ];
    }

    public static IReadOnlyList<OcrBlock> Order(OcrPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return Order(page.Blocks);
    }

    /// <summary>块是否需要进入正文（页眉页脚脚注默认不参与结构化正文，规范 §5.1）。</summary>
    public static bool IsAuxiliary(OcrBlock block) => block.Kind is OcrBlockKind.Header
        or OcrBlockKind.Footer
        or OcrBlockKind.Footnote;

    /// <summary>
    /// 人工调整顺序：把 <paramref name="index"/>（原始数组下标）处的块在显示顺序里上/下移一位，
    /// 然后整页重编号 <see cref="OcrBlock.ReadingOrder"/>。
    ///
    /// 只改顺序：数组顺序、<see cref="OcrBlock.Text"/> 与 <see cref="OcrBlock.Source"/> 都不动，
    /// 因此块 id 与编辑回写的下标保持稳定。越界、块本身或相邻块是页眉页脚时原样返回。
    /// </summary>
    public static IReadOnlyList<OcrBlock> Move(IReadOnlyList<OcrBlock> blocks, int index, int offset)
    {
        ArgumentNullException.ThrowIfNull(blocks);

        if (offset == 0 || blocks.Count < 2)
        {
            return blocks;
        }

        // 只在正文序列内上下移动：页眉页脚固定首尾，正文不会因为它们夹在中间而卡住。
        return MoveMany(blocks, [index], offset);
    }

    /// <summary>
    /// 拖拽调整顺序：把 <paramref name="sourceIndex"/> 处的块插到 <paramref name="targetIndex"/> 处
    /// 的前（<paramref name="after"/>=false）或后（=true）。页眉页脚脚注不参与拖拽，
    /// 且在显示序中的位置保持不变；其余块按新顺序填回原数组槽位。
    /// </summary>
    public static IReadOnlyList<OcrBlock> MoveTo(
        IReadOnlyList<OcrBlock> blocks,
        int sourceIndex,
        int targetIndex,
        bool after)
    {
        ArgumentNullException.ThrowIfNull(blocks);

        if (blocks.Count < 2)
        {
            return blocks;
        }

        var ordered = OrderWithIndex(blocks);
        var movable = ordered.Where(item => !IsAuxiliary(item.Block)).ToList();
        var from = movable.FindIndex(item => item.Index == sourceIndex);
        var to = movable.FindIndex(item => item.Index == targetIndex);
        if (from < 0 || to < 0)
        {
            return blocks;
        }

        var insert = to + (after ? 1 : 0);
        if (insert > from)
        {
            insert--;
        }

        if (insert == from)
        {
            return blocks;
        }

        var moved = movable[from];
        movable.RemoveAt(from);
        movable.Insert(insert, moved);

        return FillMovable(blocks, ordered, movable);
    }

    /// <summary>
    /// 多选批量移动：把 <paramref name="indices"/>（原始数组下标）处的块整体上/下移
    /// <paramref name="offset"/> 位，组内相对顺序不变。越界时按边界截断（不会把整组丢到别处），
    /// 辅助块固定不动，也不参与移动。
    /// </summary>
    public static IReadOnlyList<OcrBlock> MoveMany(
        IReadOnlyList<OcrBlock> blocks,
        IReadOnlyCollection<int> indices,
        int offset)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(indices);

        if (offset == 0 || indices.Count == 0 || blocks.Count < 2)
        {
            return blocks;
        }

        var ordered = OrderWithIndex(blocks);
        var selected = indices as ISet<int> ?? new HashSet<int>(indices);
        var movable = ordered.Where(item => !IsAuxiliary(item.Block)).ToList();
        if (movable.Count == 0 || !movable.Any(item => selected.Contains(item.Index)))
        {
            return blocks;
        }

        // 以「未选中块」为骨架，记录每个选中块前面有多少未选中块（锚点），
        // 位移后按锚点重新插入：组内顺序天然保持，也不会被非连续选中项打乱。
        var rest = new List<(OcrBlock Block, int Index)>(movable.Count);
        var anchors = new List<(int Slot, (OcrBlock Block, int Index) Item)>();
        var seen = 0;
        foreach (var item in movable)
        {
            if (selected.Contains(item.Index))
            {
                anchors.Add((seen, item));
                continue;
            }

            rest.Add(item);
            seen++;
        }

        var bySlot = new Dictionary<int, List<(OcrBlock Block, int Index)>>(anchors.Count);
        foreach (var (slot, item) in anchors)
        {
            var target = Math.Clamp(slot + offset, 0, rest.Count);
            if (!bySlot.TryGetValue(target, out var list))
            {
                list = [];
                bySlot[target] = list;
            }

            list.Add(item);
        }

        var merged = new List<(OcrBlock Block, int Index)>(movable.Count);
        for (var slot = 0; slot <= rest.Count; slot++)
        {
            if (bySlot.TryGetValue(slot, out var items))
            {
                merged.AddRange(items);
            }

            if (slot < rest.Count)
            {
                merged.Add(rest[slot]);
            }
        }

        if (merged.Select(item => item.Index).SequenceEqual(movable.Select(item => item.Index)))
        {
            return blocks;
        }

        return FillMovable(blocks, ordered, merged);
    }

    /// <summary>
    /// 按序号跳位：把 <paramref name="index"/> 处的块移到显示序第 <paramref name="position"/> 位（1 起）。
    /// 目标位被页眉页脚占用时，落到它前面最近的正文位；辅助块自身不可移动。
    /// </summary>
    public static IReadOnlyList<OcrBlock> MoveToPosition(
        IReadOnlyList<OcrBlock> blocks,
        int index,
        int position)
    {
        ArgumentNullException.ThrowIfNull(blocks);

        if (blocks.Count < 2)
        {
            return blocks;
        }

        var ordered = OrderWithIndex(blocks);
        var movable = ordered.Where(item => !IsAuxiliary(item.Block)).ToList();
        var from = movable.FindIndex(item => item.Index == index);
        if (from < 0 || movable.Count < 2)
        {
            return blocks;
        }

        var clamped = Math.Clamp(position, 1, ordered.Count);
        var to = movable.FindIndex(item => item.Index == ordered[clamped - 1].Index);
        if (to < 0)
        {
            var before = ordered.Take(clamped - 1).Count(item => !IsAuxiliary(item.Block));
            to = Math.Clamp(before - 1, 0, movable.Count - 1);
        }

        if (to == from)
        {
            return blocks;
        }

        var moved = movable[from];
        movable.RemoveAt(from);
        movable.Insert(to, moved);

        return FillMovable(blocks, ordered, movable);
    }

    /// <summary>
    /// 按点选顺序重排（叠加视图「点选排序」）：<paramref name="sequence"/> 是按点击先后排列的原始数组下标。
    /// 未点到的正文块按当前显示顺序接在后面，页眉/页脚/脚注仍钉首尾；重复、越界与辅助块下标忽略。
    /// 允许只点选部分正文块，因此可以只调整开头几块。
    /// </summary>
    public static IReadOnlyList<OcrBlock> SetSequence(
        IReadOnlyList<OcrBlock> blocks,
        IReadOnlyList<int> sequence)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(sequence);

        if (blocks.Count < 2 || sequence.Count == 0)
        {
            return blocks;
        }

        var ordered = OrderWithIndex(blocks);
        var movable = ordered.Where(item => !IsAuxiliary(item.Block)).ToList();
        var picked = new List<(OcrBlock Block, int Index)>(movable.Count);
        var pickedIndices = new HashSet<int>();
        foreach (var index in sequence)
        {
            if (!pickedIndices.Add(index))
            {
                continue;
            }

            var position = movable.FindIndex(item => item.Index == index);
            if (position >= 0)
            {
                picked.Add(movable[position]);
            }
        }

        if (picked.Count == 0)
        {
            return blocks;
        }

        // 没点到的正文块按现有顺序补齐：点选的是「优先顺序」，不是必须全覆盖。
        picked.AddRange(movable.Where(item => !pickedIndices.Contains(item.Index)));
        if (picked.Select(item => item.Index).SequenceEqual(movable.Select(item => item.Index)))
        {
            return blocks;
        }

        return FillMovable(blocks, ordered, picked);
    }

    /// <summary>
    /// 删除块：从显示顺序中移除 <paramref name="indices"/>（原始数组下标）对应的块，
    /// 并对剩余块连续重编号阅读顺序。
    ///
    /// 返回的数组按显示顺序排列（下标即新的阅读顺序），方便预览视图重建后
    /// <c>BlockId</c> 与位置一一对应；没有可删的块时原样返回入参。
    /// </summary>
    public static IReadOnlyList<OcrBlock> Remove(
        IReadOnlyList<OcrBlock> blocks,
        IReadOnlyCollection<int> indices)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(indices);

        if (blocks.Count == 0 || indices.Count == 0)
        {
            return blocks;
        }

        var removed = indices as ISet<int> ?? new HashSet<int>(indices);
        var kept = OrderWithIndex(blocks).Where(item => !removed.Contains(item.Index)).ToList();
        if (kept.Count == blocks.Count)
        {
            return blocks;
        }

        return [.. kept.Select((item, position) => item.Block with { ReadingOrder = position })];
    }

    /// <summary>
    /// 按 bbox 的 XY-cut 重排整页顺序（人工调整后的「重置为版面顺序」），
    /// 与版面检测解码时用的是同一套 <see cref="LayoutReadingOrder"/>。
    /// </summary>
    public static IReadOnlyList<OcrBlock> ResetToLayoutOrder(IReadOnlyList<OcrBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);

        if (blocks.Count < 2)
        {
            return blocks;
        }

        var order = LayoutReadingOrder.Order(
        [
            .. blocks.Select(block => new LayoutReadingOrder.Box(block.X, block.Y, block.Width, block.Height))
        ]);

        return Renumber(blocks, WithAuxiliaryPinned(order.Select(index => (Block: blocks[index], Index: index))));
    }

    /// <summary>页眉固定在最前，页脚/脚注固定在最后，正文保持给定顺序（规范 §5.1）。</summary>
    private static List<(OcrBlock Block, int Index)> WithAuxiliaryPinned(
        IEnumerable<(OcrBlock Block, int Index)> sequence)
    {
        var items = sequence.ToList();
        return
        [
            .. items.Where(item => item.Block.Kind == OcrBlockKind.Header),
            .. items.Where(item => !IsAuxiliary(item.Block)),
            .. items.Where(item => item.Block.Kind is OcrBlockKind.Footer or OcrBlockKind.Footnote)
        ];
    }

    /// <summary>
    /// 用新的正文顺序重建显示顺序：页眉固定在首、页脚脚注固定在尾，正文按 <paramref name="movable"/> 排列。
    /// 按「类别」归位而不是钉死槽位——否则正文一旦因为历史数据排在页脚后面，就永远上不去。
    /// </summary>
    private static IReadOnlyList<OcrBlock> FillMovable(
        IReadOnlyList<OcrBlock> blocks,
        IReadOnlyList<(OcrBlock Block, int Index)> ordered,
        IReadOnlyList<(OcrBlock Block, int Index)> movable) =>
        Renumber(blocks, WithAuxiliaryPinned(movable.Concat(ordered.Where(item => IsAuxiliary(item.Block)))));

    private static IReadOnlyList<OcrBlock> Renumber(
        IReadOnlyList<OcrBlock> blocks,
        IReadOnlyList<(OcrBlock Block, int Index)> ordered)
    {
        var result = blocks.ToArray();
        for (var position = 0; position < ordered.Count; position++)
        {
            result[ordered[position].Index] = ordered[position].Block with { ReadingOrder = position };
        }

        return result;
    }
}
