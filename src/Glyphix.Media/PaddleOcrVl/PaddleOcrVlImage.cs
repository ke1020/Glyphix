using Glyphix.Core.Contracts;
using Glyphix.Media.Orientation;
using SkiaSharp;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>送入模型前的图像数据（PNG 字节 + 实际尺寸，供结果页面还原坐标）。</summary>
internal sealed record PaddleOcrVlImageData(byte[] Png, int Width, int Height);

/// <summary>
/// 图像预处理：解码 → 可选按 EXIF 转正 → 按像素区间缩放（对齐 min/max_pixels）→ PNG 编码。
/// 像素级的倒置/侧置纠偏由引擎层恒开启的「方向分类（PaddleOCR）」处理后传入，这里不再猜方向。
/// EXIF 方向由模型 meta 的 <c>autoRotate</c> 控制（界面不再暴露开关，默认关闭）。
/// </summary>
internal static class PaddleOcrVlImage
{
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    public static PaddleOcrVlImageData Prepare(
        string path,
        int minPixels,
        int maxPixels,
        bool autoRotate = false)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new OcrEngineException("Engine.Error.SourceMissing", detail: path);
        }

        SKBitmap source;
        try
        {
            source = SKBitmap.Decode(bytes)
                     ?? throw new OcrEngineException("Engine.Error.UnsupportedFormat", detail: path);
        }
        catch (ArgumentException ex)
        {
            throw new OcrEngineException("Engine.Error.UnsupportedFormat", detail: ex.Message);
        }

        // EXIF 方向只处理拍摄/扫描件写在元数据里的方向，Skia 解码不会自动应用；由 meta 的 autoRotate 控制。
        // 像素本身的倒置/侧置由引擎层恒开启的「方向分类（PaddleOCR）」处理，两者互不混淆。
        if (autoRotate && TryReadOrigin(bytes, out var origin))
        {
            var oriented = ApplyOrigin(source, origin);
            if (!ReferenceEquals(oriented, source))
            {
                source.Dispose();
                source = oriented;
            }
        }

        using (source)
        {
            var (width, height) = FitWithin(source.Width, source.Height, minPixels, maxPixels);
            using var bitmap = Resize(source, width, height);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100)
                             ?? throw new OcrEngineException("Engine.Error.Inference", detail: "PNG 编码失败");
            return new PaddleOcrVlImageData(data.ToArray(), width, height);
        }
    }

    /// <summary>按总像素上限等比缩放后的尺寸；已在上限内则原样返回。</summary>
    internal static (int Width, int Height) FitWithin(int width, int height, int maxPixels) =>
        FitWithin(width, height, 0, maxPixels);

    /// <summary>
    /// 按 <paramref name="minPixels"/>–<paramref name="maxPixels"/> 区间等比缩放：
    /// 先压到上限，再放大到下限，对齐各多模态模型的 <c>min_pixels</c> / <c>max_pixels</c>。
    /// </summary>
    internal static (int Width, int Height) FitWithin(int width, int height, int minPixels, int maxPixels)
    {
        if (width <= 0 || height <= 0)
        {
            return (Math.Max(1, width), Math.Max(1, height));
        }

        var (fitWidth, fitHeight) = Downscale(width, height, maxPixels);
        return Upscale(fitWidth, fitHeight, minPixels, maxPixels);
    }

    private static (int Width, int Height) Downscale(int width, int height, int maxPixels)
    {
        if (maxPixels <= 0)
        {
            return (width, height);
        }

        var pixels = (long)width * height;
        if (pixels <= maxPixels)
        {
            return (width, height);
        }

        // 向下取整：四舍五入可能让乘积重新超过上限
        var scale = Math.Sqrt((double)maxPixels / pixels);
        return (
            Math.Max(1, (int)Math.Floor(width * scale)),
            Math.Max(1, (int)Math.Floor(height * scale)));
    }

    private static (int Width, int Height) Upscale(int width, int height, int minPixels, int maxPixels)
    {
        if (minPixels <= 0)
        {
            return (width, height);
        }

        // 下限不得压过上限
        if (maxPixels > 0)
        {
            minPixels = Math.Min(minPixels, maxPixels);
        }

        var pixels = (long)width * height;
        if (pixels >= minPixels)
        {
            return (width, height);
        }

        var scale = Math.Sqrt((double)minPixels / pixels);
        return (
            Math.Max(1, (int)Math.Ceiling(width * scale)),
            Math.Max(1, (int)Math.Ceiling(height * scale)));
    }

    /// <summary>
    /// 按区域裁剪同一张页面图，供「先版面、后逐区域识别」使用：只解码一次，
    /// 每块向外扩 <paramref name="margin"/> 像素以保留上下文，并夹到图像边界内。
    /// </summary>
    public static IReadOnlyList<PaddleOcrVlImageData> CropAll(
        byte[] png,
        IReadOnlyList<(double X, double Y, double Width, double Height)> regions,
        int margin = 6)
    {
        ArgumentNullException.ThrowIfNull(png);
        ArgumentNullException.ThrowIfNull(regions);

        if (regions.Count == 0)
        {
            return [];
        }

        using var source = SKBitmap.Decode(png)
                           ?? throw new OcrEngineException("Engine.Error.UnsupportedFormat", detail: "PNG 解码失败");

        var crops = new List<PaddleOcrVlImageData>(regions.Count);
        foreach (var region in regions)
        {
            var left = Math.Max(0, (int)Math.Floor(region.X) - margin);
            var top = Math.Max(0, (int)Math.Floor(region.Y) - margin);
            var right = Math.Min(source.Width, (int)Math.Ceiling(region.X + region.Width) + margin);
            var bottom = Math.Min(source.Height, (int)Math.Ceiling(region.Y + region.Height) + margin);

            var width = right - left;
            var height = bottom - top;
            if (width < 2 || height < 2)
            {
                crops.Add(new PaddleOcrVlImageData([], 0, 0));
                continue;
            }

            using var cropped = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(cropped))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(
                    source,
                    new SKRect(left, top, right, bottom),
                    new SKRect(0, 0, width, height),
                    Sampling);
            }

            using var image = SKImage.FromBitmap(cropped);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            crops.Add(data is null
                ? new PaddleOcrVlImageData([], 0, 0)
                : new PaddleOcrVlImageData(data.ToArray(), width, height));
        }

        return crops;
    }

    /// <summary>读取 EXIF 方向；没有方向信息或已是正向时返回 false。</summary>
    private static bool TryReadOrigin(byte[] bytes, out SKEncodedOrigin origin)
    {
        origin = SKEncodedOrigin.TopLeft;
        try
        {
            using var data = SKData.CreateCopy(bytes);
            using var codec = SKCodec.Create(data);
            if (codec is null)
            {
                return false;
            }

            origin = codec.EncodedOrigin;
            return origin != SKEncodedOrigin.TopLeft;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 按 EXIF 方向把图像转正。镜像 + 旋转的组合（5/7）只做旋转、忽略镜像——
    /// 这类来源极少，且镜像文字本就无法识别。
    /// </summary>
    internal static SKBitmap ApplyOrigin(SKBitmap source, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft)
        {
            return source;
        }

        var swap = origin is SKEncodedOrigin.RightTop or SKEncodedOrigin.LeftBottom or SKEncodedOrigin.LeftTop;
        var width = swap ? source.Height : source.Width;
        var height = swap ? source.Width : source.Height;

        var target = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.White);

        switch (origin)
        {
            case SKEncodedOrigin.TopRight:
                canvas.Translate(width, 0);
                canvas.Scale(-1, 1);
                break;

            case SKEncodedOrigin.BottomRight:
                canvas.Translate(width, height);
                canvas.RotateDegrees(180);
                break;

            case SKEncodedOrigin.BottomLeft:
                canvas.Translate(0, height);
                canvas.Scale(1, -1);
                break;

            case SKEncodedOrigin.RightTop:
            case SKEncodedOrigin.LeftTop:
                canvas.Translate(width, 0);
                canvas.RotateDegrees(90);
                break;

            case SKEncodedOrigin.LeftBottom:
            case SKEncodedOrigin.RightBottom:
                canvas.Translate(0, height);
                canvas.RotateDegrees(-90);
                break;
        }

        canvas.DrawBitmap(source, 0, 0, Sampling);
        return target;
    }

    /// <summary>按顺时针角度（0/90/180/270）旋转整页，供方向纠偏使用。</summary>
    internal static SKBitmap Rotate(SKBitmap source, int degrees) => ImageRotation.Rotate(source, degrees);

    private static SKBitmap Resize(SKBitmap source, int width, int height)
    {
        var target = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.White);
        canvas.DrawBitmap(source, new SKRect(0, 0, source.Width, source.Height), new SKRect(0, 0, width, height), Sampling);
        return target;
    }
}
