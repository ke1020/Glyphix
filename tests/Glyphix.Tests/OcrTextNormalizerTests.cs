using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>块文本确定性整理：段内硬换行合并与行尾连字符（不依赖 AI 校对）。</summary>
public sealed class OcrTextNormalizerTests
{
    [Fact]
    public void MergeLines_JoinsChineseWithoutSpace()
    {
        var text = OcrTextNormalizer.MergeLines("第一行文字被扫描宽度\n截断成两行");

        Assert.Equal("第一行文字被扫描宽度截断成两行", text);
    }

    [Fact]
    public void MergeLines_JoinsEnglishWordsWithSpace()
    {
        var text = OcrTextNormalizer.MergeLines("The quick brown\nfox jumps");

        Assert.Equal("The quick brown fox jumps", text);
    }

    [Fact]
    public void MergeLines_GluesHyphenatedWord()
    {
        var text = OcrTextNormalizer.MergeLines("This is an exam-\nple of the rule");

        Assert.Equal("This is an example of the rule", text);
    }

    [Fact]
    public void MergeLines_KeepsAcronymHyphen()
    {
        // 行尾词以大写字母结尾（缩写/专名）：连字符是固定写法，不能删
        var text = OcrTextNormalizer.MergeLines("Use PP-\nOCRv6 for this page");

        Assert.Equal("Use PP-\nOCRv6 for this page", text);
    }

    [Fact]
    public void MergeLines_KeepsHyphenBeforeCapitalizedWord()
    {
        // 下一行大写开头：更像专名（Git-Hub），不做粘连
        var text = OcrTextNormalizer.MergeLines("Read the Git-\nHub docs");

        Assert.Equal("Read the Git-\nHub docs", text);
    }

    [Fact]
    public void MergeLines_KeepsUrlIntact()
    {
        var text = OcrTextNormalizer.MergeLines("See https://exa-\nmple.com/page for details");

        Assert.Equal("See https://exa-\nmple.com/page for details", text);
    }

    [Fact]
    public void MergeLines_KeepsBlankLineAsParagraphBreak()
    {
        var text = OcrTextNormalizer.MergeLines("第一段第一行\n第一段第二行\n\n第二段");

        Assert.Equal("第一段第一行第一段第二行\n\n第二段", text);
    }

    [Fact]
    public void MergeLines_ReturnsSameTextWhenSingleLine()
    {
        const string text = "没有换行的一段文字";

        Assert.Same(text, OcrTextNormalizer.MergeLines(text));
    }

    [Fact]
    public void NormalizeBlocks_OnlyTouchesNaturalLanguageBlocks()
    {
        var blocks = new[]
        {
            new OcrBlock("标题\n折行", 0, 0, 10, 10, 0.9, OcrBlockKind.Title),
            new OcrBlock("正文\n折行", 0, 0, 10, 10, 0.9, OcrBlockKind.Text),
            new OcrBlock("| a | b |\n| --- | --- |", 0, 0, 10, 10, 0.9, OcrBlockKind.Table),
            new OcrBlock("int a = 1;\nint b = 2;", 0, 0, 10, 10, 0.9, OcrBlockKind.Code)
        };

        var normalized = OcrTextNormalizer.NormalizeBlocks(blocks);

        Assert.Equal("标题折行", normalized[0].Text);
        Assert.Equal("正文折行", normalized[1].Text);
        // 表格与代码块原样保留（含换行）
        Assert.Equal("| a | b |\n| --- | --- |", normalized[2].Text);
        Assert.Equal("int a = 1;\nint b = 2;", normalized[3].Text);
    }

    [Fact]
    public void NormalizeBlocks_ReturnsSameInstanceWhenNothingChanged()
    {
        var blocks = new[]
        {
            new OcrBlock("单行正文", 0, 0, 10, 10, 0.9, OcrBlockKind.Text)
        };

        Assert.Same(blocks, OcrTextNormalizer.NormalizeBlocks(blocks));
    }

    [Fact]
    public void Normalize_RewritesPagesOnlyWhenTextChanged()
    {
        var untouched = CreateResult("单行正文");
        Assert.Same(untouched, OcrTextNormalizer.Normalize(untouched));

        var folded = CreateResult("被截断的一\n行文字");
        var normalized = OcrTextNormalizer.Normalize(folded);

        Assert.Equal("被截断的一行文字", normalized.Pages[0].Blocks[0].Text);
        // 元数据与坐标保持不动
        Assert.Equal(folded.EngineId, normalized.EngineId);
        Assert.Equal(folded.Pages[0].Blocks[0].X, normalized.Pages[0].Blocks[0].X);
    }

    private static OcrResult CreateResult(string text) => new(
        "task",
        "engine",
        "1.0",
        "zh",
        [new OcrPage(1, 100, 100, [new OcrBlock(text, 1, 2, 3, 4, 0.9, OcrBlockKind.Text)])],
        TimeSpan.Zero,
        0.9,
        []);
}
