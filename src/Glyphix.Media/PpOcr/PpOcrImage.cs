using Glyphix.Core.Contracts;
using SkiaSharp;

namespace Glyphix.Media.PpOcr;

/// <summary>PP-OCR 图像预处理：解码、缩放、裁剪、CHW 归一化（PaddleOCR 官方口径）。</summary>
internal static class PpOcrImage
{
    private static readonly float[] DetMean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] DetStd = [0.229f, 0.224f, 0.225f];

    private static readonly float[] RecMean = [0.5f, 0.5f, 0.5f];
    private static readonly float[] RecStd = [0.5f, 0.5f, 0.5f];

    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    public static SKBitmap Load(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return SKBitmap.Decode(stream)
                   ?? throw new OcrEngineException("Engine.Error.UnsupportedFormat", detail: path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new OcrEngineException("Engine.Error.SourceMissing", detail: path);
        }
    }

    /// <summary>编码为 PNG 字节，供版面模型（按字节解码）复用同一张页面图。</summary>
    public static byte[] EncodePng(SKBitmap source)
    {
        using var image = SKImage.FromBitmap(source);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>按最长边限制缩放，并把宽高对齐到 32 的倍数。</summary>
    public static SKBitmap ResizeForDetection(SKBitmap source, int limitSideLen)
    {
        var ratio = 1d;
        var longest = Math.Max(source.Width, source.Height);
        if (longest > limitSideLen)
        {
            ratio = (double)limitSideLen / longest;
        }

        var width = Math.Max(32, (int)Math.Round((source.Width * ratio) / 32d) * 32);
        var height = Math.Max(32, (int)Math.Round((source.Height * ratio) / 32d) * 32);
        return Resize(source, width, height);
    }

    public static SKBitmap Resize(SKBitmap source, int width, int height)
    {
        var target = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.Black);
        canvas.DrawBitmap(source, new SKRect(0, 0, source.Width, source.Height), new SKRect(0, 0, width, height), Sampling);
        return target;
    }

    /// <summary>裁出文本框并缩放到识别高度（保持长宽比，宽度封顶）。</summary>
    public static SKBitmap CropForRecognition(SKBitmap source, PpOcrBox box, int height, int maxWidth)
    {
        var x0 = Math.Clamp(box.X, 0, source.Width - 1);
        var y0 = Math.Clamp(box.Y, 0, source.Height - 1);
        var x1 = Math.Clamp(box.Right, x0 + 1, source.Width);
        var y1 = Math.Clamp(box.Bottom, y0 + 1, source.Height);

        var cropWidth = x1 - x0;
        var cropHeight = y1 - y0;
        var width = Math.Clamp((int)Math.Round(cropWidth * height / cropHeight), 8, maxWidth);

        var target = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.Black);
        canvas.DrawBitmap(
            source,
            new SKRect(x0, y0, x1, y1),
            new SKRect(0, 0, width, height),
            Sampling);
        return target;
    }

    /// <summary>转到 NCHW 浮点张量；检测用 ImageNet 均值方差。</summary>
    public static float[] ToDetectionTensor(SKBitmap bitmap) => ToChw(bitmap, DetMean, DetStd, bitmap.Width);

    /// <summary>转到 NCHW 浮点张量；识别用 0.5/0.5，右侧补 0（对齐 PaddleOCR 的 padding 值）。</summary>
    public static float[] ToRecognitionTensor(SKBitmap bitmap, int paddedWidth) =>
        ToChw(bitmap, RecMean, RecStd, Math.Max(bitmap.Width, paddedWidth));

    private static float[] ToChw(SKBitmap bitmap, float[] mean, float[] std, int paddedWidth)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var pixels = bitmap.Pixels;
        var plane = height * paddedWidth;
        var tensor = new float[3 * plane];

        for (var y = 0; y < height; y++)
        {
            var row = y * paddedWidth;
            for (var x = 0; x < width; x++)
            {
                var color = pixels[(y * width) + x];
                tensor[row + x] = ((color.Red / 255f) - mean[0]) / std[0];
                tensor[plane + row + x] = ((color.Green / 255f) - mean[1]) / std[1];
                tensor[(2 * plane) + row + x] = ((color.Blue / 255f) - mean[2]) / std[2];
            }
        }

        return tensor;
    }
}
