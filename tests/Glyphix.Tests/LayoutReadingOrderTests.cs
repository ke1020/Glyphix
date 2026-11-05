using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// XY-cut 阅读顺序：双栏不得交错、通栏元素先切上下段、单栏保持自上而下。
/// 这些用例直接锁定「版面解码 → OcrBlock.ReadingOrder」的上游顺序。
/// </summary>
public sealed class LayoutReadingOrderTests
{
    private static LayoutReadingOrder.Box Box(double x, double y, double width, double height) =>
        new(x, y, width, height);

    [Fact]
    public void Order_TwoColumns_ReadsLeftColumnFirst()
    {
        // 左① 右① 左② 右② 的 Y 各自对齐：旧的「Y then X」会得到 0,1,2,3。
        LayoutReadingOrder.Box[] boxes =
        [
            Box(50, 100, 400, 60),   // 0 左①
            Box(600, 100, 400, 60),  // 1 右①
            Box(50, 300, 400, 60),   // 2 左②
            Box(600, 300, 400, 60)   // 3 右②
        ];

        Assert.Equal([0, 2, 1, 3], LayoutReadingOrder.Order(boxes));
    }

    [Fact]
    public void Order_FullWidthTitleAboveTwoColumns_TitleFirst()
    {
        LayoutReadingOrder.Box[] boxes =
        [
            Box(50, 40, 900, 60),    // 0 通栏标题
            Box(50, 150, 400, 60),   // 1 左①
            Box(600, 150, 400, 60),  // 2 右①
            Box(50, 300, 400, 60),   // 3 左②
            Box(600, 300, 400, 60)   // 4 右②
        ];

        Assert.Equal([0, 1, 3, 2, 4], LayoutReadingOrder.Order(boxes));
    }

    [Fact]
    public void Order_FullWidthTableSplitsColumnsIntoBands()
    {
        LayoutReadingOrder.Box[] boxes =
        [
            Box(50, 60, 400, 60),    // 0 左①
            Box(600, 60, 400, 60),   // 1 右①
            Box(50, 200, 900, 200),  // 2 通栏表格
            Box(50, 460, 400, 60),   // 3 左②
            Box(600, 460, 400, 60)   // 4 右②
        ];

        Assert.Equal([0, 1, 2, 3, 4], LayoutReadingOrder.Order(boxes));
    }

    [Fact]
    public void Order_ThreeColumns_ReadsColumnByColumn()
    {
        LayoutReadingOrder.Box[] boxes =
        [
            Box(40, 100, 280, 60),   // 0 一栏①
            Box(360, 100, 280, 60),  // 1 二栏①
            Box(680, 100, 280, 60),  // 2 三栏①
            Box(40, 300, 280, 60),   // 3 一栏②
            Box(360, 300, 280, 60),  // 4 二栏②
            Box(680, 300, 280, 60)   // 5 三栏②
        ];

        Assert.Equal([0, 3, 1, 4, 2, 5], LayoutReadingOrder.Order(boxes));
    }

    [Fact]
    public void Order_SingleColumn_KeepsTopToBottom()
    {
        LayoutReadingOrder.Box[] boxes =
        [
            Box(80, 60, 840, 40),
            Box(120, 400, 600, 40),
            Box(80, 800, 840, 40)
        ];

        Assert.Equal([0, 1, 2], LayoutReadingOrder.Order(boxes));
    }

    [Fact]
    public void Order_OverlappingBoxes_FallsBackToReadingPosition()
    {
        LayoutReadingOrder.Box[] boxes =
        [
            Box(100, 200, 300, 40),
            Box(100, 100, 300, 40)
        ];

        Assert.Equal([1, 0], LayoutReadingOrder.Order(boxes));
    }

    [Fact]
    public void Order_EmptyAndSingle_AreTrivial()
    {
        Assert.Empty(LayoutReadingOrder.Order([]));
        Assert.Equal([0], LayoutReadingOrder.Order([Box(10, 10, 10, 10)]));
    }

    [Fact]
    public void Order_IsPermutationOfAllBoxes()
    {
        LayoutReadingOrder.Box[] boxes =
        [
            Box(50, 100, 400, 60),
            Box(600, 100, 400, 60),
            Box(50, 300, 400, 60),
            Box(600, 300, 400, 60),
            Box(50, 500, 900, 60)
        ];

        var order = LayoutReadingOrder.Order(boxes);

        Assert.Equal(boxes.Length, order.Count);
        Assert.Equal(Enumerable.Range(0, boxes.Length), order.OrderBy(index => index));
    }
}
