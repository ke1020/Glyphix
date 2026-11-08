using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>阅读顺序与辅助块判定（规范 §3.3 / §5.1）。</summary>
public sealed class OcrBlockOrderingTests
{
    [Fact]
    public void Order_UsesReadingOrderAndKeepsOriginalIndex()
    {
        var blocks = new[]
        {
            new OcrBlock("C", 0, 0, 10, 10, 0.9, OcrBlockKind.Text) { ReadingOrder = 3 },
            new OcrBlock("A", 0, 0, 10, 10, 0.9, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("B", 0, 0, 10, 10, 0.9, OcrBlockKind.Text)
        };

        var ordered = OcrBlockOrdering.OrderWithIndex(blocks);

        // 有 readingOrder 的按它排；缺失的排在最后并保持原序
        Assert.Equal(["A", "C", "B"], ordered.Select(item => item.Block.Text));
        // 下标仍指向原始数组，稳定 block id 依赖这一点
        Assert.Equal(1, ordered[0].Index);
        Assert.Equal(0, ordered[1].Index);
        Assert.Equal(2, ordered[2].Index);
    }

    [Fact]
    public void Move_SwapsDisplayOrderAndRenumbers()
    {
        var blocks = new[]
        {
            new OcrBlock("A", 0, 0, 10, 10, 0.9, OcrBlockKind.Text) { ReadingOrder = 0 },
            new OcrBlock("B", 0, 100, 10, 10, 0.9, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("C", 0, 200, 10, 10, 0.9, OcrBlockKind.Text) { ReadingOrder = 2 }
        };

        // 把 C（数组下标 2）上移一位：显示顺序 A,C,B → 重编号 0,1,2
        var moved = OcrBlockOrdering.Move(blocks, index: 2, offset: -1);

        Assert.Equal(["A", "C", "B"], OcrBlockOrdering.Order(moved).Select(block => block.Text));
        // 重编号是「显示顺序」连续：数组顺序不变，所以按数组取值仍是 0,2,1
        Assert.Equal([0, 1, 2], OcrBlockOrdering.Order(moved).Select(block => block.ReadingOrder));
        // 数组顺序与文本/来源保持不变：块 id 与编辑回写才稳定
        Assert.Equal(["A", "B", "C"], moved.Select(block => block.Text));
        Assert.All(moved, block => Assert.Equal(OcrBlockSource.Ocr, block.Source));
    }

    [Fact]
    public void Move_AtEdgesReturnsSameInstance()
    {
        var blocks = new[]
        {
            new OcrBlock("A", 0, 0, 10, 10, 0.9, OcrBlockKind.Text) { ReadingOrder = 0 },
            new OcrBlock("B", 0, 100, 10, 10, 0.9, OcrBlockKind.Text) { ReadingOrder = 1 }
        };

        Assert.Same(blocks, OcrBlockOrdering.Move(blocks, index: 0, offset: -1));
        Assert.Same(blocks, OcrBlockOrdering.Move(blocks, index: 1, offset: 1));
        Assert.Same(blocks, OcrBlockOrdering.Move(blocks, index: 0, offset: 0));
    }

    [Fact]
    public void Move_RefusesToCrossOrMoveAuxiliaryBlocks()
    {
        var blocks = new[]
        {
            new OcrBlock("页眉", 0, 0, 10, 10, null, OcrBlockKind.Header) { ReadingOrder = 0 },
            new OcrBlock("正文", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("页脚", 0, 900, 10, 10, null, OcrBlockKind.Footer) { ReadingOrder = 2 }
        };

        // 页眉本身不能动；正文也不能越过页眉/页脚
        Assert.Same(blocks, OcrBlockOrdering.Move(blocks, index: 0, offset: 1));
        Assert.Same(blocks, OcrBlockOrdering.Move(blocks, index: 1, offset: -1));
        Assert.Same(blocks, OcrBlockOrdering.Move(blocks, index: 1, offset: 1));
    }

    [Fact]
    public void MoveTo_InsertsBeforeAndAfterTarget()
    {
        var blocks = new[]
        {
            new OcrBlock("A", 0, 0, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 0 },
            new OcrBlock("B", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("C", 0, 200, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 2 }
        };

        // C 拖到 A 前面
        var before = OcrBlockOrdering.MoveTo(blocks, sourceIndex: 2, targetIndex: 0, after: false);
        Assert.Equal(["C", "A", "B"], OcrBlockOrdering.Order(before).Select(block => block.Text));
        Assert.Equal(["A", "B", "C"], before.Select(block => block.Text));

        // A 拖到 C 后面
        var after = OcrBlockOrdering.MoveTo(blocks, sourceIndex: 0, targetIndex: 2, after: true);
        Assert.Equal(["B", "C", "A"], OcrBlockOrdering.Order(after).Select(block => block.Text));
    }

    [Fact]
    public void MoveTo_SameSlotReturnsSameInstance()
    {
        var blocks = new[]
        {
            new OcrBlock("A", 0, 0, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 0 },
            new OcrBlock("B", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 }
        };

        // 拖到自己的位置上（B 放到 A 之后 = 原位置）→ 不重排
        Assert.Same(blocks, OcrBlockOrdering.MoveTo(blocks, sourceIndex: 1, targetIndex: 0, after: true));
    }

    [Fact]
    public void MoveTo_RejectsAuxiliarySourceOrTarget()
    {
        var blocks = new[]
        {
            new OcrBlock("页眉", 0, 0, 10, 10, null, OcrBlockKind.Header) { ReadingOrder = 0 },
            new OcrBlock("正文", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("页脚", 0, 900, 10, 10, null, OcrBlockKind.Footer) { ReadingOrder = 2 }
        };

        Assert.Same(blocks, OcrBlockOrdering.MoveTo(blocks, sourceIndex: 0, targetIndex: 1, after: true));
        Assert.Same(blocks, OcrBlockOrdering.MoveTo(blocks, sourceIndex: 1, targetIndex: 2, after: true));
        Assert.Same(blocks, OcrBlockOrdering.MoveTo(blocks, sourceIndex: 1, targetIndex: 0, after: false));
    }

    [Fact]
    public void MoveMany_ShiftsGroupAndKeepsRelativeOrder()
    {
        var blocks = new[]
        {
            new OcrBlock("A", 0, 0, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 0 },
            new OcrBlock("B", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("C", 0, 200, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 2 },
            new OcrBlock("D", 0, 300, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 3 }
        };

        // B、C 一起下移一位：A,B,C,D → A,D,B,C
        var down = OcrBlockOrdering.MoveMany(blocks, [1, 2], offset: 1);
        Assert.Equal(["A", "D", "B", "C"], OcrBlockOrdering.Order(down).Select(block => block.Text));

        // B、C 一起上移一位：B,C,A,D
        var up = OcrBlockOrdering.MoveMany(blocks, [1, 2], offset: -1);
        Assert.Equal(["B", "C", "A", "D"], OcrBlockOrdering.Order(up).Select(block => block.Text));

        // 数组顺序不变：块 id 与编辑回写下标稳定
        Assert.Equal(["A", "B", "C", "D"], up.Select(block => block.Text));
    }

    [Fact]
    public void MoveMany_NonContiguousSelectionKeepsRelativeOrder()
    {
        var blocks = new[]
        {
            new OcrBlock("A", 0, 0, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 0 },
            new OcrBlock("B", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("C", 0, 200, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 2 },
            new OcrBlock("D", 0, 300, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 3 }
        };

        // 选中 A、C 下移：A 与 C 的相对顺序保持，B、D 依次被越过
        var moved = OcrBlockOrdering.MoveMany(blocks, [0, 2], offset: 1);

        Assert.Equal(["B", "A", "D", "C"], OcrBlockOrdering.Order(moved).Select(block => block.Text));
    }

    [Fact]
    public void MoveMany_AtEdgeReturnsSameInstance()
    {
        var blocks = new[]
        {
            new OcrBlock("A", 0, 0, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 0 },
            new OcrBlock("B", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 }
        };

        Assert.Same(blocks, OcrBlockOrdering.MoveMany(blocks, [0], offset: -1));
        Assert.Same(blocks, OcrBlockOrdering.MoveMany(blocks, [1], offset: 1));
        Assert.Same(blocks, OcrBlockOrdering.MoveMany(blocks, [], offset: 1));
    }

    [Fact]
    public void MoveMany_KeepsAuxiliaryBlocksPinned()
    {
        var blocks = new[]
        {
            new OcrBlock("页眉", 0, 0, 10, 10, null, OcrBlockKind.Header) { ReadingOrder = 0 },
            new OcrBlock("A", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("页脚", 0, 900, 10, 10, null, OcrBlockKind.Footer) { ReadingOrder = 2 }
        };

        // 正文只有一块，上移会越过页眉 → 不动；辅助块本身也不能被批量移动
        Assert.Same(blocks, OcrBlockOrdering.MoveMany(blocks, [1], offset: -1));
        Assert.Same(blocks, OcrBlockOrdering.MoveMany(blocks, [0, 2], offset: 1));
    }

    [Fact]
    public void MoveToPosition_JumpsToRequestedSlot()
    {
        var blocks = new[]
        {
            new OcrBlock("A", 0, 0, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 0 },
            new OcrBlock("B", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("C", 0, 200, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 2 },
            new OcrBlock("D", 0, 300, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 3 }
        };

        // A 跳到第 3 位：B,C,A,D
        var moved = OcrBlockOrdering.MoveToPosition(blocks, index: 0, position: 3);
        Assert.Equal(["B", "C", "A", "D"], OcrBlockOrdering.Order(moved).Select(block => block.Text));

        // D 跳到第 2 位：A,D,B,C
        var back = OcrBlockOrdering.MoveToPosition(blocks, index: 3, position: 2);
        Assert.Equal(["A", "D", "B", "C"], OcrBlockOrdering.Order(back).Select(block => block.Text));

        // 移到自己的位置 → 不重排
        Assert.Same(blocks, OcrBlockOrdering.MoveToPosition(blocks, index: 1, position: 2));
    }

    [Fact]
    public void MoveToPosition_FallsBackToNearestBodySlot()
    {
        var blocks = new[]
        {
            new OcrBlock("页眉", 0, 0, 10, 10, null, OcrBlockKind.Header) { ReadingOrder = 0 },
            new OcrBlock("A", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("B", 0, 200, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 2 }
        };

        // 目标是页眉占用的第 1 位 → 落到它后面最近的正文位（仍是正文第一位）
        var moved = OcrBlockOrdering.MoveToPosition(blocks, index: 2, position: 1);

        Assert.Equal(["页眉", "B", "A"], OcrBlockOrdering.Order(moved).Select(block => block.Text));
    }

    [Fact]
    public void Move_LiftsBodyBlockAboveTrailingFooter()
    {
        // 历史数据里孤儿行被追加到末尾，正文会落在页脚后面：这种块必须还能上移。
        var broken = new[]
        {
            new OcrBlock("页眉", 0, 0, 10, 10, null, OcrBlockKind.Header) { ReadingOrder = 0 },
            new OcrBlock("正文一", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("正文二", 0, 200, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 3 },
            new OcrBlock("页脚", 0, 900, 10, 10, null, OcrBlockKind.Footer) { ReadingOrder = 2 }
        };

        var moved = OcrBlockOrdering.Move(broken, index: 2, offset: -1);

        // 上移后在正文序列内前移，页脚被重新归位到最后
        Assert.Equal(["页眉", "正文二", "正文一", "页脚"], OcrBlockOrdering.Order(moved).Select(block => block.Text));
    }

    [Fact]
    public void ResetToLayoutOrder_RestoresTwoColumnReadingOrder()
    {
        // 模型/人工把顺序弄成交错：左①右①左②右②
        var blocks = new[]
        {
            new OcrBlock("左①", 50, 100, 400, 60, null, OcrBlockKind.Text) { ReadingOrder = 0 },
            new OcrBlock("右①", 600, 100, 400, 60, null, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("左②", 50, 300, 400, 60, null, OcrBlockKind.Text) { ReadingOrder = 2 },
            new OcrBlock("右②", 600, 300, 400, 60, null, OcrBlockKind.Text) { ReadingOrder = 3 }
        };

        var reset = OcrBlockOrdering.ResetToLayoutOrder(blocks);

        Assert.Equal(["左①", "左②", "右①", "右②"], OcrBlockOrdering.Order(reset).Select(block => block.Text));
        Assert.Equal([0, 1, 2, 3], OcrBlockOrdering.Order(reset).Select(block => block.ReadingOrder));
        // 数组顺序不变：块 id 与编辑回写下标稳定
        Assert.Equal(["左①", "右①", "左②", "右②"], reset.Select(block => block.Text));
    }

    [Fact]
    public void SetSequence_AppliesPickedOrderAndAppendsUnpicked()
    {
        var blocks = new[]
        {
            new OcrBlock("A", 0, 0, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 0 },
            new OcrBlock("B", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("C", 0, 200, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 2 },
            new OcrBlock("D", 0, 300, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 3 }
        };

        // 依次点选 C、A：C,A 排在前，未点选的 B,D 按原顺序接在后面
        var reordered = OcrBlockOrdering.SetSequence(blocks, [2, 0]);

        Assert.Equal(["C", "A", "B", "D"], OcrBlockOrdering.Order(reordered).Select(block => block.Text));
        Assert.Equal([0, 1, 2, 3], OcrBlockOrdering.Order(reordered).Select(block => block.ReadingOrder));
        // 数组顺序不变：块 id 与编辑回写下标稳定
        Assert.Equal(["A", "B", "C", "D"], reordered.Select(block => block.Text));
    }

    [Fact]
    public void SetSequence_PartialPickKeepsAuxiliaryPinned()
    {
        var blocks = new[]
        {
            new OcrBlock("页眉", 0, 0, 10, 10, null, OcrBlockKind.Header) { ReadingOrder = 0 },
            new OcrBlock("A", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("B", 0, 200, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 2 },
            new OcrBlock("页脚", 0, 900, 10, 10, null, OcrBlockKind.Footer) { ReadingOrder = 3 }
        };

        // 只点选 B：B 提到正文首位，A 顺延，页眉页脚位置不变
        var reordered = OcrBlockOrdering.SetSequence(blocks, [2]);

        Assert.Equal(["页眉", "B", "A", "页脚"], OcrBlockOrdering.Order(reordered).Select(block => block.Text));
        // 点选辅助块与越界下标被忽略
        Assert.Same(
            blocks,
            OcrBlockOrdering.SetSequence(blocks, [0, 3, 9, 0]));
    }

    [Fact]
    public void SetSequence_UnchangedOrEmptySequenceReturnsSameInstance()
    {
        var blocks = new[]
        {
            new OcrBlock("A", 0, 0, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 0 },
            new OcrBlock("B", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 }
        };

        // 点选顺序与现有顺序一致 → 不重排
        Assert.Same(blocks, OcrBlockOrdering.SetSequence(blocks, [0, 1]));
        Assert.Same(blocks, OcrBlockOrdering.SetSequence(blocks, [0, 0]));
        Assert.Same(blocks, OcrBlockOrdering.SetSequence(blocks, []));
    }

    [Fact]
    public void Remove_DropsSelectedBlocksAndRenumbersReadingOrder()
    {
        var blocks = new[]
        {
            new OcrBlock("A", 0, 0, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 0 },
            new OcrBlock("B", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("C", 0, 200, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 2 },
            new OcrBlock("D", 0, 300, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 3 }
        };

        // 删掉 B、D：剩余块按显示顺序填回数组，阅读顺序连续
        var removed = OcrBlockOrdering.Remove(blocks, [1, 3]);

        Assert.Equal(["A", "C"], removed.Select(block => block.Text));
        Assert.Equal([0, 1], removed.Select(block => block.ReadingOrder));
        // 入参不变，撤销才能拿到原始块
        Assert.Equal(4, blocks.Length);
    }

    [Fact]
    public void Remove_FollowsReadingOrderNotArrayOrder()
    {
        // 人工调整后数组顺序与阅读顺序不一致：删除结果必须按阅读顺序排列
        var blocks = new[]
        {
            new OcrBlock("A", 0, 0, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 0 },
            new OcrBlock("B", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 2 },
            new OcrBlock("C", 0, 200, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 }
        };

        var removed = OcrBlockOrdering.Remove(blocks, [1]);

        Assert.Equal(["A", "C"], removed.Select(block => block.Text));
        Assert.Equal([0, 1], removed.Select(block => block.ReadingOrder));
    }

    [Fact]
    public void Remove_WithoutMatchReturnsSameInstance()
    {
        var blocks = new[]
        {
            new OcrBlock("A", 0, 0, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 0 },
            new OcrBlock("B", 0, 100, 10, 10, null, OcrBlockKind.Text) { ReadingOrder = 1 }
        };

        Assert.Same(blocks, OcrBlockOrdering.Remove(blocks, []));
        Assert.Same(blocks, OcrBlockOrdering.Remove(blocks, [9]));
    }

    [Fact]
    public void IsAuxiliary_CoversHeaderFooterAndFootnote()
    {
        Assert.True(OcrBlockOrdering.IsAuxiliary(new OcrBlock("h", 0, 0, 1, 1, null, OcrBlockKind.Header)));
        Assert.True(OcrBlockOrdering.IsAuxiliary(new OcrBlock("f", 0, 0, 1, 1, null, OcrBlockKind.Footer)));
        Assert.True(OcrBlockOrdering.IsAuxiliary(new OcrBlock("n", 0, 0, 1, 1, null, OcrBlockKind.Footnote)));
        Assert.False(OcrBlockOrdering.IsAuxiliary(new OcrBlock("t", 0, 0, 1, 1, null, OcrBlockKind.Text)));
    }
}
