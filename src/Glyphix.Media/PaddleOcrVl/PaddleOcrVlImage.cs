using Glyphix.Core.Contracts;
using SkiaSharp;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>送入模型前的图像数据（PNG 字节 + 实际尺寸，供结果页面还原坐标）。</summary>
internal sealed record PaddleOcrVlImageData(byte[] Png, int Width, int Height);

/// <summary>
/// 图像预处理：解码 → 按像素上限等比缩小（对齐 mmproj 的 <c>image_max_pixels</c>）→ PNG 编码。
/// 模型只输出 Markdown 不含坐标，因此这里不裁切、不旋转。
/// </summary>
internal static class PaddleOcrVlImage
{
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    public static PaddleOcrVlImageData Prepare(string path, int maxPixels)
    {
        SKBitmap source;
        try
        {
            using var stream = File.OpenRead(path);
            source = SKBitmap.Decode(stream)
                     ?? throw new OcrEngineException("Engine.Error.UnsupportedFormat", detail: path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new OcrEngineException("Engine.Error.SourceMissing", detail: path);
        }

        using (source)
        {
            var (width, height) = FitWithin(source.Width, source.Height, maxPixels);
            using var bitmap = Resize(source, width, height);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100)
                             ?? throw new OcrEngineException("Engine.Error.Inference", detail: "PNG 编码失败");
            return new PaddleOcrVlImageData(data.ToArray(), width, height);
        }
    }

    /// <summary>按总像素上限等比缩放后的尺寸；已在上限内则原样返回。</summary>
    internal static (int Width, int Height) FitWithin(int width, int height, int maxPixels)
    {
        if (width <= 0 || height <= 0 || maxPixels <= 0)
        {
            return (Math.Max(1, width), Math.Max(1, height));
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

    private static SKBitmap Resize(SKBitmap source, int width, int height)
    {
        var target = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.White);
        canvas.DrawBitmap(source, new SKRect(0, 0, source.Width, source.Height), new SKRect(0, 0, width, height), Sampling);
        return target;
    }
}
