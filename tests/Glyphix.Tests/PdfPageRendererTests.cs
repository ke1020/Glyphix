using Glyphix.Core.Contracts;
using Glyphix.Media;
using Glyphix.Media.Pdf;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Xunit;

namespace Glyphix.Tests;

/// <summary>PDF 页渲染：用 SkiaSharp 现场生成 PDF，验证页数探测与逐页 PNG 产出。</summary>
public sealed class PdfPageRendererTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "glyphix-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void IsPdf_MatchesExtensionCaseInsensitively()
    {
        var renderer = CreateRenderer();

        Assert.True(renderer.IsPdf("a.pdf"));
        Assert.True(renderer.IsPdf(@"C:\docs\扫描件.PDF"));
        Assert.False(renderer.IsPdf("a.png"));
        Assert.False(renderer.IsPdf("pdf"));
    }

    [Fact]
    public void Render_ProducesOnePngPerRequestedPage()
    {
        Directory.CreateDirectory(_directory);
        var pdf = CreatePdf(pageCount: 3);
        var renderer = CreateRenderer();

        Assert.Equal(3, renderer.GetPageCount(pdf));

        var output = Path.Combine(_directory, "pages");
        var images = renderer.Render(pdf, [1, 3], output, CancellationToken.None);

        Assert.Equal([1, 3], images.Select(image => image.PageNumber));
        Assert.All(images, image =>
        {
            Assert.True(File.Exists(image.ImagePath));
            Assert.True(image.Width > 0);
            Assert.True(image.Height > 0);

            // 落盘文件必须是可解码的 PNG，尺寸与上报值一致
            using var bitmap = SKBitmap.Decode(image.ImagePath);
            Assert.NotNull(bitmap);
            Assert.Equal(image.Width, bitmap.Width);
            Assert.Equal(image.Height, bitmap.Height);
        });

        // 只渲染选中的页：没有请求的第 2 页不应存在
        Assert.False(File.Exists(Path.Combine(output, "page-0002.png")));
    }

    [Fact]
    public void Render_WithoutPagesThrowsActionableError()
    {
        Directory.CreateDirectory(_directory);
        var pdf = CreatePdf(pageCount: 1);
        var renderer = CreateRenderer();

        var error = Assert.Throws<OcrEngineException>(
            () => renderer.Render(pdf, [], Path.Combine(_directory, "pages"), CancellationToken.None));

        Assert.Equal("Pdf.Error.NoPages", error.MessageKey);
    }

    [Fact]
    public void GetPageCount_OnBrokenFileThrowsActionableError()
    {
        Directory.CreateDirectory(_directory);
        var broken = Path.Combine(_directory, "broken.pdf");
        File.WriteAllText(broken, "not a pdf");

        var error = Assert.Throws<OcrEngineException>(() => CreateRenderer().GetPageCount(broken));

        Assert.Equal("Pdf.Error.OpenFailed", error.MessageKey);
    }

    private static PdfPageRenderer CreateRenderer() => new(
        new MediaOptions { PdfRenderDpi = 96 },
        NullLogger<PdfPageRenderer>.Instance);

    /// <summary>用 SkiaSharp 画一份多页 PDF，避免在仓库里放二进制样本。</summary>
    private string CreatePdf(int pageCount)
    {
        var path = Path.Combine(_directory, "sample.pdf");
        using var stream = File.Create(path);
        using var document = SKDocument.CreatePdf(stream);
        using var font = new SKFont(SKTypeface.Default, 24);

        for (var page = 1; page <= pageCount; page++)
        {
            var canvas = document.BeginPage(595, 842);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            canvas.DrawText($"Page {page}", 60, 100, SKTextAlign.Left, font, paint);
            canvas.DrawRect(SKRect.Create(60, 140, 200, 80), paint);
            document.EndPage();
        }

        document.Close();
        return path;
    }
}
