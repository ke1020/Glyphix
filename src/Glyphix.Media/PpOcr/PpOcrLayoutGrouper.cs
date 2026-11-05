using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Glyphix.Media.PpLayout;

namespace Glyphix.Media.PpOcr;

/// <summary>
/// 「保留版面结构」：把整页识别出的文本行按 PP-DocLayoutV3 的版面区域聚合为块，
/// 保留区域类型（标题/表格/公式…）、层级与阅读顺序；未落入任何区域的文本行按几何位置插回阅读顺序。
/// 未启用版面检测或版面结果不可用时返回 null，由调用方沿用逐行文本块。
/// </summary>
internal static class PpOcrLayoutGrouper
{
    public static IReadOnlyList<OcrBlock>? Group(
        IReadOnlyList<PpDocLayoutBox> regions,
        IReadOnlyList<OcrBlock> lines,
        int maxRegions,
        int minRegionPixels)
    {
        ArgumentNullException.ThrowIfNull(regions);
        ArgumentNullException.ThrowIfNull(lines);

        if (regions.Count == 0 || lines.Count == 0)
        {
            return null;
        }

        var usable = regions
            .Where(region => region.Width >= minRegionPixels && region.Height >= minRegionPixels)
            .OrderBy(region => region.Order)
            .Take(Math.Max(1, maxRegions))
            .ToArray();

        if (usable.Length == 0)
        {
            return null;
        }

        var buckets = new List<OcrBlock>[usable.Length];
        for (var index = 0; index < buckets.Length; index++)
        {
            buckets[index] = [];
        }

        var orphans = new List<OcrBlock>();
        foreach (var line in lines)
        {
            // 落在哪个区域就归入哪个区域：重叠时取与行矩形交集面积最大的区域（见 IndexOf）。
            var owner = IndexOf(usable, line);
            if (owner >= 0)
            {
                buckets[owner].Add(line);
            }
            else
            {
                orphans.Add(line);
            }
        }

        var blocks = new List<OcrBlock>(usable.Length + orphans.Count);

        for (var index = 0; index < usable.Length; index++)
        {
            var bucket = buckets[index];
            if (bucket.Count == 0)
            {
                continue;
            }

            var ordered = bucket.OrderBy(line => line.Y).ThenBy(line => line.X).ToArray();
            var text = string.Join(
                "\n",
                ordered.Select(line => line.Text.Trim()).Where(text => text.Length > 0));
            if (text.Length == 0)
            {
                continue;
            }

            var region = usable[index];
            blocks.Add(new OcrBlock(
                text,
                region.X,
                region.Y,
                region.Width,
                region.Height,
                Average(ordered),
                region.Kind)
            {
                Level = region.Level,
                ReadingOrder = blocks.Count
            });
        }

        foreach (var orphan in orphans)
        {
            blocks.Add(orphan with { ReadingOrder = null });
        }

        // 未命中任何区域的文本行不能直接追加到末尾：页脚区域也在 blocks 里，
        // 追加会让页脚上方的正文跑到页脚下面（表现为"最后一块正文上不去"）。
        // 有孤儿行时整页按几何位置重排一次，与版面解码同一套 XY-cut。
        if (orphans.Count > 0)
        {
            var order = LayoutReadingOrder.Order(
                [.. blocks.Select(block => new LayoutReadingOrder.Box(block.X, block.Y, block.Width, block.Height))]);
            var reordered = new List<OcrBlock>(blocks.Count);
            for (var position = 0; position < order.Count; position++)
            {
                reordered.Add(blocks[order[position]] with { ReadingOrder = position });
            }

            // 数组顺序与阅读顺序保持一致，避免下游还要再排一次。
            blocks = reordered;
        }

        return blocks;
    }

    /// <summary>
    /// 文本行归属：取与行矩形**交集面积最大**的区域。旧的「中心点 + 首个命中」在区域重叠时
    /// 会按数组顺序抢行（大区域先出现就把小区域的文本吞掉），交集面积对重叠更稳健。
    /// </summary>
    private static int IndexOf(IReadOnlyList<PpDocLayoutBox> regions, OcrBlock line)
    {
        var best = -1;
        var bestArea = 0d;

        for (var index = 0; index < regions.Count; index++)
        {
            var region = regions[index];
            var overlapX = Math.Min(line.X + line.Width, region.X + region.Width) - Math.Max(line.X, region.X);
            var overlapY = Math.Min(line.Y + line.Height, region.Y + region.Height) - Math.Max(line.Y, region.Y);
            if (overlapX <= 0 || overlapY <= 0)
            {
                continue;
            }

            var area = overlapX * overlapY;
            if (area > bestArea)
            {
                best = index;
                bestArea = area;
            }
        }

        return best;
    }

    private static double? Average(IReadOnlyList<OcrBlock> blocks)
    {
        var values = blocks
            .Where(block => block.Confidence is not null)
            .Select(block => block.Confidence!.Value)
            .ToArray();

        return values.Length == 0 ? null : values.Average();
    }
}
