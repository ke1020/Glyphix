using Glyphix.Media.PaddleOcrVl;
using SkiaSharp;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 无 EXIF 时按内容方向自动转正（截图/扫描件整体转 90° 的情况）：
/// 正向页面不旋转，侧向页面返回能转正的顺时针角度。
/// </summary>
public sealed class PageOrientationDetectorTests
{
    [Fact]
    public void Detect_UprightPage_ReturnsZero()
    {
        using var page = CreatePage();

        Assert.Equal(0, PageOrientationDetector.DetectClockwiseDegrees(page));
    }

    [Fact]
    public void Detect_ClockwiseRotatedPage_NeedsCounterClockwise()
    {
        using var page = CreatePage();
        using var sideways = PaddleOcrVlImage.Rotate(page, 90);

        var degrees = PageOrientationDetector.DetectClockwiseDegrees(sideways);

        Assert.Equal(270, degrees);
        using var fixedPage = PaddleOcrVlImage.Rotate(sideways, degrees);
        Assert.Equal(page.Width, fixedPage.Width);
        Assert.Equal(page.Height, fixedPage.Height);
    }

    [Fact]
    public void Detect_CounterClockwiseRotatedPage_NeedsClockwise()
    {
        using var page = CreatePage();
        using var sideways = PaddleOcrVlImage.Rotate(page, 270);

        var degrees = PageOrientationDetector.DetectClockwiseDegrees(sideways);

        Assert.Equal(90, degrees);
        using var fixedPage = PaddleOcrVlImage.Rotate(sideways, degrees);
        Assert.Equal(page.Width, fixedPage.Width);
        Assert.Equal(page.Height, fixedPage.Height);
    }

    [Fact]
    public void Detect_BlankPage_ReturnsZero()
    {
        using var blank = new SKBitmap(new SKImageInfo(600, 800, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(blank))
        {
            canvas.Clear(SKColors.White);
        }

        Assert.Equal(0, PageOrientationDetector.DetectClockwiseDegrees(blank));
    }

    /// <summary>左对齐、右端参差的「文本行」，用来模拟真实页面。</summary>
    private static SKBitmap CreatePage()
    {
        var bitmap = new SKBitmap(new SKImageInfo(600, 800, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);

        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = false };
        var widths = new[] { 470, 430, 500, 390, 460, 440, 510, 400, 480, 420, 450, 395, 465, 435 };
        for (var index = 0; index < widths.Length; index++)
        {
            var top = 60 + (index * 46);
            canvas.DrawRect(new SKRect(50, top, 50 + widths[index], top + 22), paint);
        }

        return bitmap;
    }
}
