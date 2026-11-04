using Glyphix.Core.Domain;
using Glyphix.Media.PpLayout;

namespace Glyphix.Media.PpOcr;

/// <summary>
/// 「保留版面结构」：把整页识别出的文本行按 PP-DocLayoutV3 的版面区域聚合为块，
/// 保留区域类型（标题/表格/公式…）、层级与阅读顺序；未落入任何区域的文本行按原顺序补在末尾。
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
            // 文本行中心点落在哪个区域就归入哪个区域（跨栏/跨区域的长行按中心归属）
            var centerX = line.X + (line.Width / 2);
            var centerY = line.Y + (line.Height / 2);
            var owner = IndexOf(usable, centerX, centerY);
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
            blocks.Add(orphan with { ReadingOrder = blocks.Count });
        }

        return blocks;
    }

    private static int IndexOf(IReadOnlyList<PpDocLayoutBox> regions, double x, double y)
    {
        for (var index = 0; index < regions.Count; index++)
        {
            var region = regions[index];
            if (x >= region.X && x <= region.X + region.Width
                && y >= region.Y && y <= region.Y + region.Height)
            {
                return index;
            }
        }

        return -1;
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
