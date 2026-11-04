using Glyphix.Core.Domain;
using Glyphix.Media.LlamaCpp;
using Glyphix.Media.PaddleOcrVl;
using SkiaSharp;
using Xunit;

namespace Glyphix.Tests;

/// <summary>MiniCPM 两阶段推理链路：版面区域解析、区域裁剪、表格/HTML 归一与开关。</summary>
public sealed class MiniCpmRegionPipelineTests
{
    [Fact]
    public void TryParseRegions_AcceptsLayoutOnlyJson()
    {
        const string layout = """
            [
              {"type": "title_1", "bbox": [10, 10, 400, 40]},
              {"type": "text", "bbox": [10, 60, 900, 200]},
              {"type": "table", "bbox": [10, 220, 900, 600]}
            ]
            """;

        Assert.True(PaddleOcrVlStructuredParser.TryParseRegions(layout, 1000, 1400, out var regions));

        Assert.Equal(3, regions.Count);
        Assert.Equal(OcrBlockKind.Title, regions[0].Kind);
        Assert.Equal(1, regions[0].Level);
        Assert.Equal(10, regions[0].X, 3);
        Assert.Equal(390, regions[0].Width, 3);
        Assert.Equal(OcrBlockKind.Table, regions[2].Kind);
        Assert.Equal([1, 2, 3], regions.Select(region => region.ReadingOrder));
    }

    [Fact]
    public void TryParseRegions_IgnoresObjectsWithoutTypeOrBox()
    {
        const string layout = """{"page_size": [1000, 1400], "blocks": [{"bbox": [0, 0, 10, 10]}]}""";

        Assert.False(PaddleOcrVlStructuredParser.TryParseRegions(layout, 1000, 1400, out var regions));
        Assert.Empty(regions);
    }

    [Fact]
    public void TryParseRegions_RejectsPlainText()
    {
        Assert.False(PaddleOcrVlStructuredParser.TryParseRegions("Text Recognition: 合同标题", 1000, 1400, out _));
    }

    [Fact]
    public void ConvertHtmlTables_KeepsSurroundingText()
    {
        const string text = """
            说明文字
            <table><tr><th>项目</th><th>金额</th></tr><tr><td>服务费</td><td>100</td></tr></table>
            结尾
            """;

        var converted = PaddleOcrVlOutputParser.ConvertHtmlTables(text);

        Assert.StartsWith("说明文字", converted, StringComparison.Ordinal);
        Assert.Contains("| 项目 | 金额 |", converted, StringComparison.Ordinal);
        Assert.EndsWith("结尾", converted, StringComparison.Ordinal);
    }

    [Fact]
    public void CropAll_ClampsRegionsToImageBounds()
    {
        using var bitmap = new SKBitmap(100, 80);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        var png = data.ToArray();

        var crops = PaddleOcrVlImage.CropAll(png, [(10, 10, 30, 20), (95, 75, 20, 20)], margin: 4);

        Assert.Equal(2, crops.Count);
        Assert.Equal(38, crops[0].Width);   // 左右各外扩 4 像素
        Assert.Equal(28, crops[0].Height);
        Assert.True(crops[1].Width is > 0 and <= 100);
        Assert.True(crops[1].Height is > 0 and <= 80);
        Assert.True(crops[1].Png.Length > 0);
    }

    [Fact]
    public void LayoutGuard_RejectsEnumLiteralType()
    {
        // 实测日志里的退化输出：type 是提示词枚举原样，整页只 1 个框
        const string layout = """
            [{"type": "title_1|title_2|text|table|formula|list|header|footer|image", "bbox": [102, 200, 352, 250]}]
            """;

        Assert.True(PaddleOcrVlStructuredParser.TryParseRegions(layout, 751, 1335, out var regions));
        Assert.False(PaddleOcrVlLayoutGuard.IsPlausible(regions, 751, 1335, out var reason));
        Assert.Contains("枚举字面量", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void LayoutGuard_RejectsTinySingleRegion()
    {
        IReadOnlyList<PaddleOcrVlRegion> regions =
        [
            new(OcrBlockKind.Text, null, 10, 10, 100, 40, 1) { Type = "text" }
        ];

        Assert.False(PaddleOcrVlLayoutGuard.IsPlausible(regions, 1000, 1400, out var reason));
        Assert.Contains("覆盖率", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void LayoutGuard_AcceptsNormalLayout()
    {
        IReadOnlyList<PaddleOcrVlRegion> regions =
        [
            new(OcrBlockKind.Title, 1, 50, 40, 900, 60, 1) { Type = "title_1" },
            new(OcrBlockKind.Text, null, 50, 120, 900, 500, 2) { Type = "text" },
            new(OcrBlockKind.Table, null, 50, 640, 900, 500, 3) { Type = "table" }
        ];

        Assert.True(PaddleOcrVlLayoutGuard.IsPlausible(regions, 1000, 1400, out _));
    }

    [Fact]
    public void ApplyOrigin_RotatesRightTopNinetyDegrees()
    {
        using var source = new SKBitmap(4, 2);
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.Black);
        }

        source.SetPixel(0, 0, SKColors.Red);

        using var rotated = PaddleOcrVlImage.ApplyOrigin(source, SKEncodedOrigin.RightTop);

        Assert.Equal(2, rotated.Width);
        Assert.Equal(4, rotated.Height);
        // 原左上角经顺时针 90° 落到右上角
        Assert.Equal(SKColors.Red, rotated.GetPixel(rotated.Width - 1, 0));
    }

    [Fact]
    public void ApplyOrigin_TopLeftReturnsSameInstance()
    {
        using var source = new SKBitmap(4, 4);

        Assert.Same(source, PaddleOcrVlImage.ApplyOrigin(source, SKEncodedOrigin.TopLeft));
    }

    [Fact]
    public void EngineOptionReader_ParsesBooleansLoosely()
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["autoRotate"] = "TRUE",
            ["recognizeSeals"] = "off",
            ["recognizeCharts"] = "maybe"
        };

        Assert.True(EngineOptionReader.ReadBool(options, "autoRotate"));
        Assert.False(EngineOptionReader.ReadBool(options, "recognizeSeals"));
        Assert.Null(EngineOptionReader.ReadBool(options, "recognizeCharts"));
        Assert.Null(EngineOptionReader.ReadBool(options, "pipeline"));
        Assert.Null(EngineOptionReader.ReadBool(null, "autoRotate"));
    }

    [Fact]
    public void Options_LoadReadsImagePixelBoundsAndSeed()
    {
        var root = Path.Combine(Path.GetTempPath(), "glyphix-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "minicpm-ocr.meta.json");
            File.WriteAllText(path, """{"minImagePixels": 112896, "maxImagePixels": 500000, "seed": 42}""");

            var options = LlamaServerOptions.Load(root, "minicpm-ocr.meta.json", new LlamaServerOptions());
            Assert.Equal(112_896, options.MinImagePixels);
            Assert.Equal(500_000, options.MaxImagePixels);
            Assert.Equal(42, options.Seed);

            File.WriteAllText(path, """{"minImagePixels": -1, "seed": -9}""");
            var fallback = LlamaServerOptions.Load(root, "minicpm-ocr.meta.json", new LlamaServerOptions());
            Assert.Equal(0, fallback.MinImagePixels);
            Assert.Equal(-1, fallback.Seed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
