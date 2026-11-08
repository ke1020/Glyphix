using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>PDF 页码范围解析：界面输入 → 实际渲染的页号列表。</summary>
public sealed class PageRangeParserTests
{
    [Fact]
    public void Parse_EmptyRangeMeansAllPages()
    {
        Assert.Equal([1, 2, 3], PageRangeParser.Parse(null, 3));
        Assert.Equal([1, 2, 3], PageRangeParser.Parse("   ", 3));
    }

    [Fact]
    public void Parse_SupportsRangesListsAndMixed()
    {
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], PageRangeParser.Parse("1-8", 10));
        Assert.Equal([1, 3, 5], PageRangeParser.Parse("1,3,5", 10));
        Assert.Equal([1, 2, 3, 7], PageRangeParser.Parse("1-3, 7", 10));
        // 反向范围按升序补齐
        Assert.Equal([3, 4, 5], PageRangeParser.Parse("5-3", 10));
    }

    [Fact]
    public void Parse_DropsOutOfRangeAndDuplicates()
    {
        Assert.Equal([2, 4, 9], PageRangeParser.Parse("9,4,4,2", 9));
        // 全部越界 → 空列表（调用方据此报「没有可识别页」，不静默改成全量）
        Assert.Empty(PageRangeParser.Parse("20-30", 5));
        Assert.Empty(PageRangeParser.Parse("4-", 5));
    }

    [Fact]
    public void Parse_ZeroPagesReturnsEmpty()
    {
        Assert.Empty(PageRangeParser.Parse("1-3", 0));
    }
}
