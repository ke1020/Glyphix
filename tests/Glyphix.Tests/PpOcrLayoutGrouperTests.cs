using Glyphix.Core.Domain;
using Glyphix.Media.PpLayout;
using Glyphix.Media.PpOcr;
using Xunit;

namespace Glyphix.Tests;

/// <summary>「保留版面结构」在 PP-OCR 上的实现：文本行按版面区域聚合，类型/层级/阅读顺序随区域。</summary>
public sealed class PpOcrLayoutGrouperTests
{
    [Fact]
    public void Group_MergesLinesIntoRegionsAndKeepsKindAndLevel()
    {
        PpDocLayoutBox[] regions =
        [
            new("title", OcrBlockKind.Title, 1, 10, 10, 200, 30, 0.9f, 0),
            new("table", OcrBlockKind.Table, null, 10, 100, 300, 100, 0.8f, 1)
        ];
        OcrBlock[] lines =
        [
            new("单元测试", 12, 12, 180, 24, 0.9, OcrBlockKind.Text),
            new("表头", 12, 105, 80, 20, 0.8, OcrBlockKind.Text),
            new("数值", 100, 150, 60, 20, 0.7, OcrBlockKind.Text),
            new("页脚", 10, 500, 100, 20, 0.6, OcrBlockKind.Text)
        ];

        var blocks = PpOcrLayoutGrouper.Group(regions, lines, maxRegions: 64, minRegionPixels: 8);

        Assert.NotNull(blocks);
        Assert.Equal(3, blocks!.Count);
        Assert.Equal(OcrBlockKind.Title, blocks[0].Kind);
        Assert.Equal("单元测试", blocks[0].Text);
        Assert.Equal(1, blocks[0].Level);
        Assert.Equal(OcrBlockKind.Table, blocks[1].Kind);
        Assert.Equal("表头\n数值", blocks[1].Text);
        Assert.Equal(OcrBlockKind.Text, blocks[2].Kind);
        Assert.Equal("页脚", blocks[2].Text);
        Assert.Equal(new[] { 0, 1, 2 }, blocks.Select(block => block.ReadingOrder ?? -1));
    }

    [Fact]
    public void Group_ReturnsNullWithoutRegionsOrLines()
    {
        OcrBlock[] lines = [new("x", 0, 0, 10, 10, 0.5, OcrBlockKind.Text)];

        Assert.Null(PpOcrLayoutGrouper.Group([], lines, maxRegions: 64, minRegionPixels: 8));
        Assert.Null(PpOcrLayoutGrouper.Group(
            [new PpDocLayoutBox("text", OcrBlockKind.Text, null, 0, 0, 100, 20, 0.9f, 0)],
            [],
            maxRegions: 64,
            minRegionPixels: 8));
    }

    [Fact]
    public void Group_IgnoresRegionsSmallerThanMinimum()
    {
        PpDocLayoutBox[] regions =
        [
            new("noise", OcrBlockKind.Text, null, 0, 0, 4, 4, 0.9f, 0)
        ];
        OcrBlock[] lines = [new("正文", 1, 1, 2, 2, 0.5, OcrBlockKind.Text)];

        Assert.Null(PpOcrLayoutGrouper.Group(regions, lines, maxRegions: 64, minRegionPixels: 8));
    }
}
