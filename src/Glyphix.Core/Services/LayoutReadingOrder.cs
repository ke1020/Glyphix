namespace Glyphix.Core.Services;

/// <summary>
/// 版面阅读顺序（XY-cut）：先按垂直空白带切栏（左栏整体在前），切不开再按水平空白带切段，
/// 都切不开才退回「由上到下、由左到右」。
///
/// 为什么不用「按 Y 再按 X」：双栏页左右两栏的首行 Y 接近，逐行比较会得到
/// 「左①右①左②右②」的交错顺序。通栏元素（整宽标题/表格/图）会跨越栏间空白带，
/// 因此它们先按水平空白被切成上下段，段内再切栏——这正是 XY-cut 处理通栏标题的方式。
///
/// 只决定顺序，不修改任何坐标或文本；调用方负责把顺序写回 <c>Order</c>/<c>ReadingOrder</c>。
/// </summary>
public static class LayoutReadingOrder
{
    /// <summary>页面像素坐标下的矩形框。</summary>
    public readonly record struct Box(double X, double Y, double Width, double Height)
    {
        public double Right => X + Width;

        public double Bottom => Y + Height;
    }

    /// <summary>栏间空白带至少为页面宽度的 2%。</summary>
    private const double MinColumnGapRatio = 0.02;

    /// <summary>段落间空白带至少为页面高度的 1.2%。</summary>
    private const double MinRowGapRatio = 0.012;

    private const double MinColumnGapPixels = 8;

    private const double MinRowGapPixels = 6;

    /// <summary>
    /// 返回阅读顺序下的框下标排列。空白带阈值按所有框的包围盒推算，避免依赖 DPI 或页面尺寸入参。
    /// </summary>
    public static IReadOnlyList<int> Order(IReadOnlyList<Box> boxes)
    {
        ArgumentNullException.ThrowIfNull(boxes);

        if (boxes.Count == 0)
        {
            return [];
        }

        if (boxes.Count == 1)
        {
            return [0];
        }

        var boundsWidth = boxes.Max(box => box.Right) - boxes.Min(box => box.X);
        var boundsHeight = boxes.Max(box => box.Bottom) - boxes.Min(box => box.Y);

        var columnGap = Math.Max(boundsWidth * MinColumnGapRatio, MinColumnGapPixels);
        var rowGap = Math.Max(boundsHeight * MinRowGapRatio, MinRowGapPixels);

        var result = new List<int>(boxes.Count);
        Split(boxes, [.. Enumerable.Range(0, boxes.Count)], columnGap, rowGap, result);
        return result;
    }

    private static void Split(
        IReadOnlyList<Box> boxes,
        List<int> indices,
        double columnGap,
        double rowGap,
        List<int> result)
    {
        if (indices.Count <= 1)
        {
            result.AddRange(indices);
            return;
        }

        // 栏优先：只有「没有块跨越的垂直空白带」才说明是分栏。先切最左侧的一条。
        if (TrySplit(boxes, indices, vertical: true, columnGap, out var first, out var second)
            || TrySplit(boxes, indices, vertical: false, rowGap, out first, out second))
        {
            Split(boxes, first, columnGap, rowGap, result);
            Split(boxes, second, columnGap, rowGap, result);
            return;
        }

        // 兜底：同一行内按 X，行间按 Y（与旧行为一致）。
        foreach (var index in indices.OrderBy(i => boxes[i].Y).ThenBy(i => boxes[i].X))
        {
            result.Add(index);
        }
    }

    /// <summary>
    /// 在投影区间并集里找第一条满足阈值的空白带（vertical 时投影到 X 轴，否则 Y 轴），
    /// 按空白带中線把当前组分成前后两半。找不到返回 false。
    /// </summary>
    private static bool TrySplit(
        IReadOnlyList<Box> boxes,
        List<int> indices,
        bool vertical,
        double minGap,
        out List<int> first,
        out List<int> second)
    {
        first = [];
        second = [];

        var spans = indices
            .Select(index => (Index: index, Start: Start(boxes[index], vertical), End: End(boxes[index], vertical)))
            .OrderBy(span => span.Start)
            .ThenBy(span => span.End)
            .ToArray();

        var reach = spans[0].End;
        var gapStart = double.NaN;
        var gapEnd = double.NaN;

        foreach (var span in spans)
        {
            // 首条满足阈值即用：分栏看最左侧栏间带，分段看最上方段间带。
            if (span.Start - reach >= minGap)
            {
                gapStart = reach;
                gapEnd = span.Start;
                break;
            }

            if (span.End > reach)
            {
                reach = span.End;
            }
        }

        if (double.IsNaN(gapStart))
        {
            return false;
        }

        var boundary = gapStart + ((gapEnd - gapStart) / 2);
        foreach (var index in indices)
        {
            var center = Start(boxes[index], vertical) + ((End(boxes[index], vertical) - Start(boxes[index], vertical)) / 2);
            (center < boundary ? first : second).Add(index);
        }

        return first.Count > 0 && second.Count > 0;
    }

    private static double Start(Box box, bool vertical) => vertical ? box.X : box.Y;

    private static double End(Box box, bool vertical) => vertical ? box.Right : box.Bottom;
}
