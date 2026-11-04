using SkiaSharp;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// 内容方向检测（EXIF 缺失时的兜底）：截图、扫描件常把页面像素整体转了 90°，EXIF 里却没有方向标记。
/// 做法是先缩样成灰度图，比较水平/垂直投影的离散程度——文字行在「垂直于行方向」的投影上形成明显峰值，
/// 侧向页面则是列投影更陡。判定侧向后再顺时针转 90°，并用左右页边距是否整齐决定要不要再转 180°。
/// 只处理侧向页面；本来就是正向的图不做任何旋转，避免误伤。
/// </summary>
internal static class PageOrientationDetector
{
    /// <summary>缩样后的长边像素；方向判断不需要全分辨率。</summary>
    private const int SampleSide = 480;

    /// <summary>行投影至少要强出列投影这么多，才认为是正向页面。</summary>
    private const double UprightRatio = 1.15;

    /// <summary>页边距整齐度差距倍数：右边缘明显更整齐说明页面上下颠倒。</summary>
    private const double UpsideDownRatio = 2.0;

    /// <summary>
    /// 判断需要顺时针旋转多少度才能转正（0 / 90 / 180 / 270）。
    /// 180° 只作为侧向判定的补充（转 90° 后的上下颠倒校正），不用于修正正向页面。
    /// </summary>
    public static int DetectClockwiseDegrees(SKBitmap source)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (source.Width < 32 || source.Height < 32)
        {
            return 0;
        }

        var (gray, width, height, threshold) = Sample(source);
        var rowScore = Variation(CountRows(gray, width, height, threshold));
        var columnScore = Variation(CountColumns(gray, width, height, threshold));

        if (rowScore <= 0 && columnScore <= 0)
        {
            return 0;
        }

        if (rowScore >= columnScore * UprightRatio)
        {
            return 0;
        }

        // 侧向：顺时针转 90° 后文字行变成水平，再看左右页边距判断是否需要再转 180°
        var (rotated, rotatedWidth, rotatedHeight) = RotateClockwise90(gray, width, height);
        return IsUpsideDown(rotated, rotatedWidth, rotatedHeight, threshold) ? 270 : 90;
    }

    /// <summary>把位图缩样并转成灰度（先铺白底，透明 PNG 不会变成黑块）。</summary>
    private static (byte[] Gray, int Width, int Height, byte Threshold) Sample(SKBitmap source)
    {
        var scale = Math.Min(1.0, SampleSide / (double)Math.Max(source.Width, source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));

        using var target = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(target))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(
                source,
                new SKRect(0, 0, source.Width, source.Height),
                new SKRect(0, 0, width, height),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        }

        var gray = new byte[width * height];
        var pixels = target.Pixels;
        for (var index = 0; index < gray.Length; index++)
        {
            var color = pixels[index];
            gray[index] = (byte)((299 * color.Red + 587 * color.Green + 114 * color.Blue) / 1000);
        }

        return (gray, width, height, Otsu(gray));
    }

    /// <summary>把灰度图顺时针旋转 90°（宽高互换）。</summary>
    private static (byte[] Gray, int Width, int Height) RotateClockwise90(byte[] gray, int width, int height)
    {
        var rotatedWidth = height;
        var rotatedHeight = width;
        var rotated = new byte[gray.Length];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // 顺时针：原 (x, y) → 新 (height - 1 - y, x)
                rotated[x * rotatedWidth + (height - 1 - y)] = gray[y * width + x];
            }
        }

        return (rotated, rotatedWidth, rotatedHeight);
    }

    /// <summary>
    /// 转 90° 后是否上下颠倒：正常排版左侧页边距整齐（左边缘离散小），
    /// 颠倒后则是右侧页边距整齐。差距不够明显时一律不动。
    /// </summary>
    private static bool IsUpsideDown(byte[] gray, int width, int height, byte threshold)
    {
        var counts = CountRows(gray, width, height, threshold);
        var peak = counts.Max();
        if (peak <= 0)
        {
            return false;
        }

        var cutoff = Math.Max(1, (int)(peak * 0.05));
        var bands = FindBands(counts, cutoff, height);
        if (bands.Count < 6)
        {
            return false;
        }

        var lefts = new List<double>(bands.Count);
        var rights = new List<double>(bands.Count);

        foreach (var (top, bottom) in bands)
        {
            var minX = width;
            var maxX = -1;
            for (var y = top; y <= bottom; y++)
            {
                var offset = y * width;
                for (var x = 0; x < width; x++)
                {
                    if (gray[offset + x] > threshold)
                    {
                        continue;
                    }

                    if (x < minX)
                    {
                        minX = x;
                    }

                    if (x > maxX)
                    {
                        maxX = x;
                    }
                }
            }

            if (maxX >= 0)
            {
                lefts.Add(minX);
                rights.Add(maxX);
            }
        }

        if (lefts.Count < 6)
        {
            return false;
        }

        var leftDeviation = StandardDeviation(lefts);
        var rightDeviation = StandardDeviation(rights);

        return rightDeviation < width * 0.15
               && leftDeviation > rightDeviation * UpsideDownRatio;
    }

    /// <summary>找出连续的非空行区间（同一文本行的上下边界）。</summary>
    private static List<(int Top, int Bottom)> FindBands(int[] counts, int cutoff, int height)
    {
        var bands = new List<(int Top, int Bottom)>();
        var start = -1;

        for (var y = 0; y < height; y++)
        {
            var ink = counts[y] >= cutoff;
            if (ink && start < 0)
            {
                start = y;
            }
            else if (!ink && start >= 0)
            {
                if (y - start >= 2)
                {
                    bands.Add((start, y - 1));
                }

                start = -1;
            }
        }

        if (start >= 0 && height - start >= 2)
        {
            bands.Add((start, height - 1));
        }

        return bands;
    }

    private static int[] CountRows(byte[] gray, int width, int height, byte threshold)
    {
        var counts = new int[height];
        for (var y = 0; y < height; y++)
        {
            var offset = y * width;
            var count = 0;
            for (var x = 0; x < width; x++)
            {
                if (gray[offset + x] <= threshold)
                {
                    count++;
                }
            }

            counts[y] = count;
        }

        return counts;
    }

    private static int[] CountColumns(byte[] gray, int width, int height, byte threshold)
    {
        var counts = new int[width];
        for (var y = 0; y < height; y++)
        {
            var offset = y * width;
            for (var x = 0; x < width; x++)
            {
                if (gray[offset + x] <= threshold)
                {
                    counts[x]++;
                }
            }
        }

        return counts;
    }

    /// <summary>离散系数平方（方差 / 均值²）；投影越陡（行/列区分越明显）值越大。</summary>
    private static double Variation(int[] counts)
    {
        if (counts.Length == 0)
        {
            return 0;
        }

        double sum = 0;
        foreach (var count in counts)
        {
            sum += count;
        }

        var mean = sum / counts.Length;
        if (mean <= 0.0001)
        {
            return 0;
        }

        double variance = 0;
        foreach (var count in counts)
        {
            var diff = count - mean;
            variance += diff * diff;
        }

        return variance / counts.Length / (mean * mean);
    }

    private static double StandardDeviation(IReadOnlyList<double> values)
    {
        var mean = values.Average();
        double variance = 0;
        foreach (var value in values)
        {
            var diff = value - mean;
            variance += diff * diff;
        }

        return Math.Sqrt(variance / values.Count);
    }

    /// <summary>Otsu 阈值：把页面分成「纸」和「字」两类的分界灰度。</summary>
    private static byte Otsu(byte[] gray)
    {
        var histogram = new int[256];
        foreach (var pixel in gray)
        {
            histogram[pixel]++;
        }

        double total = gray.Length;
        double sum = 0;
        for (var level = 0; level < 256; level++)
        {
            sum += level * histogram[level];
        }

        double sumBackground = 0;
        var weightBackground = 0;
        double bestVariance = -1;
        byte threshold = 128;

        for (var level = 0; level < 256; level++)
        {
            weightBackground += histogram[level];
            if (weightBackground == 0)
            {
                continue;
            }

            var weightForeground = (int)total - weightBackground;
            if (weightForeground == 0)
            {
                break;
            }

            sumBackground += level * histogram[level];
            var meanBackground = sumBackground / weightBackground;
            var meanForeground = (sum - sumBackground) / weightForeground;
            var between = (double)weightBackground * weightForeground
                          * (meanBackground - meanForeground) * (meanBackground - meanForeground);

            if (between > bestVariance)
            {
                bestVariance = between;
                threshold = (byte)level;
            }
        }

        return threshold;
    }
}
