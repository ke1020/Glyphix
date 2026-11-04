using Glyphix.Core.Contracts;
using SkiaSharp;

namespace Glyphix.Media.Orientation;

/// <summary>位图旋转与 PNG 编码（方向纠偏、逐区域裁剪共用）。</summary>
internal static class ImageRotation
{
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    /// <summary>按顺时针角度（0/90/180/270）旋转整页，空白处补白。</summary>
    public static SKBitmap Rotate(SKBitmap source, int degrees)
    {
        ArgumentNullException.ThrowIfNull(source);

        var swap = degrees is 90 or 270;
        var width = swap ? source.Height : source.Width;
        var height = swap ? source.Width : source.Height;

        var target = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.White);
        canvas.Translate(width / 2f, height / 2f);
        canvas.RotateDegrees(degrees);
        canvas.Translate(-source.Width / 2f, -source.Height / 2f);
        canvas.DrawBitmap(source, 0, 0, Sampling);
        return target;
    }

    /// <summary>编码为 PNG 字节（保持无损，避免二次有损压缩影响文字）。</summary>
    public static byte[] EncodePng(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100)
                         ?? throw new OcrEngineException("Engine.Error.Inference", detail: "PNG 编码失败");
        return data.ToArray();
    }
}
