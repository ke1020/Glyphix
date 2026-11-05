using Glyphix.Core.Domain;
using Glyphix.Media.PaddleOcrVl;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// PaddleOCR-VL 的逐区域提示词：必须是官方的任务前缀（OCR: / Table Recognition: …），
/// 不能沿用 MiniCPM 的 Text Recognition: / Recognition: 体系，否则区域识别会退化。
/// </summary>
public sealed class PaddleOcrVlRegionPromptTests
{
    [Theory]
    [InlineData(OcrBlockKind.Text, null, "OCR:")]
    [InlineData(OcrBlockKind.Title, null, "OCR:")]
    [InlineData(OcrBlockKind.List, null, "OCR:")]
    [InlineData(OcrBlockKind.Table, null, "Table Recognition:")]
    [InlineData(OcrBlockKind.KeyValue, null, "Table Recognition:")]
    [InlineData(OcrBlockKind.Formula, null, "Formula Recognition:")]
    public void RegionPrompt_UsesOfficialTaskPrefix(OcrBlockKind kind, string? type, string expected)
    {
        var region = Region(kind, type);

        Assert.Equal(expected, PaddleOcrVlEngine.RegionPrompt(region, recognizeSeals: false, recognizeCharts: false));
    }

    [Theory]
    [InlineData(true, "Chart Recognition:")]
    [InlineData(false, "OCR:")]
    public void RegionPrompt_ChartFollowsSwitch(bool recognizeCharts, string expected)
    {
        var region = Region(OcrBlockKind.Image, "chart");

        Assert.Equal(expected, PaddleOcrVlEngine.RegionPrompt(region, recognizeSeals: false, recognizeCharts));
    }

    [Fact]
    public void RegionPrompt_ImageUsesImagePrompt_NotChartSwitch()
    {
        // 图片区域与图表开关解耦：无论图表是否识别，图片都按 ImagePrompt 处理
        var region = Region(OcrBlockKind.Image, "image");

        Assert.Equal("Chart Recognition:", PaddleOcrVlEngine.RegionPrompt(region, recognizeSeals: false, recognizeCharts: false));
    }

    [Theory]
    [InlineData(true, "Seal Recognition:")]
    [InlineData(false, "")]
    public void RegionPrompt_SealFollowsSwitch(bool recognizeSeals, string expected)
    {
        var region = Region(OcrBlockKind.Image, "seal");

        Assert.Equal(expected, PaddleOcrVlEngine.RegionPrompt(region, recognizeSeals, recognizeCharts: false));
    }

    private static PaddleOcrVlRegion Region(OcrBlockKind kind, string? type) =>
        new(kind, null, 0, 0, 100, 40, 1) { Type = type };
}
