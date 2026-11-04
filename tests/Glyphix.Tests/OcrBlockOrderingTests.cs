using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>阅读顺序与辅助块判定（规范 §3.3 / §5.1）。</summary>
public sealed class OcrBlockOrderingTests
{
    [Fact]
    public void Order_UsesReadingOrderAndKeepsOriginalIndex()
    {
        var blocks = new[]
        {
            new OcrBlock("C", 0, 0, 10, 10, 0.9, OcrBlockKind.Text) { ReadingOrder = 3 },
            new OcrBlock("A", 0, 0, 10, 10, 0.9, OcrBlockKind.Text) { ReadingOrder = 1 },
            new OcrBlock("B", 0, 0, 10, 10, 0.9, OcrBlockKind.Text)
        };

        var ordered = OcrBlockOrdering.OrderWithIndex(blocks);

        // 有 readingOrder 的按它排；缺失的排在最后并保持原序
        Assert.Equal(["A", "C", "B"], ordered.Select(item => item.Block.Text));
        // 下标仍指向原始数组，稳定 block id 依赖这一点
        Assert.Equal(1, ordered[0].Index);
        Assert.Equal(0, ordered[1].Index);
        Assert.Equal(2, ordered[2].Index);
    }

    [Fact]
    public void IsAuxiliary_CoversHeaderFooterAndFootnote()
    {
        Assert.True(OcrBlockOrdering.IsAuxiliary(new OcrBlock("h", 0, 0, 1, 1, null, OcrBlockKind.Header)));
        Assert.True(OcrBlockOrdering.IsAuxiliary(new OcrBlock("f", 0, 0, 1, 1, null, OcrBlockKind.Footer)));
        Assert.True(OcrBlockOrdering.IsAuxiliary(new OcrBlock("n", 0, 0, 1, 1, null, OcrBlockKind.Footnote)));
        Assert.False(OcrBlockOrdering.IsAuxiliary(new OcrBlock("t", 0, 0, 1, 1, null, OcrBlockKind.Text)));
    }
}
