using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>路由（设计 §5）：哪些块值得送在线模型、哪些必须跳过。</summary>
public sealed class AiPostProcessRouterTests
{
    private static readonly AiPostProcessOptions Default = new();

    private static OcrResult Result(params OcrBlock[] blocks) => new(
        "task",
        "demo",
        "1.0",
        "zh",
        [new OcrPage(1, 1000, 1400, blocks)],
        TimeSpan.FromSeconds(1),
        0.9,
        []);

    private static OcrBlock Block(string text, OcrBlockKind kind, double? confidence = 0.9) =>
        new(text, 0, 0, 100, 20, confidence, kind);

    [Fact]
    public void Select_SkipsHumanEditedBlocks()
    {
        var result = Result(
            Block("人工改过的段落", OcrBlockKind.Text) with { Source = OcrBlockSource.Human },
            Block("机器识别的段落", OcrBlockKind.Text));

        var candidates = AiPostProcessRouter.Select(result, Default);

        var candidate = Assert.Single(candidates);
        Assert.Equal(1, candidate.BlockIndex);
    }

    [Theory]
    [InlineData(OcrBlockKind.Header)]
    [InlineData(OcrBlockKind.Footer)]
    [InlineData(OcrBlockKind.Footnote)]
    [InlineData(OcrBlockKind.Image)]
    [InlineData(OcrBlockKind.Code)]
    [InlineData(OcrBlockKind.Formula)]
    [InlineData(OcrBlockKind.Other)]
    public void Select_SkipsNonEditableKinds(OcrBlockKind kind)
    {
        var candidates = AiPostProcessRouter.Select(Result(Block("内容", kind)), Default);

        Assert.Empty(candidates);
    }

    [Fact]
    public void Select_KeepsTextTitleListTableKeyValue()
    {
        var result = Result(
            Block("标题", OcrBlockKind.Title),
            Block("正文", OcrBlockKind.Text),
            Block("- 项目", OcrBlockKind.List),
            Block("| a | b |\n| --- | --- |", OcrBlockKind.Table),
            Block("姓名: 张三", OcrBlockKind.KeyValue));

        var candidates = AiPostProcessRouter.Select(result, Default);

        Assert.Equal(5, candidates.Count);
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, candidates.Select(candidate => candidate.BlockIndex));
    }

    [Fact]
    public void Select_SkipsEmptyText()
    {
        var result = Result(Block("   ", OcrBlockKind.Text), Block("正文", OcrBlockKind.Text));

        var candidates = AiPostProcessRouter.Select(result, Default);

        Assert.Single(candidates);
        Assert.Equal(1, candidates[0].BlockIndex);
    }

    [Fact]
    public void Select_RespectsConfidenceThreshold()
    {
        var result = Result(Block("高置信度", OcrBlockKind.Text, 0.95), Block("低置信度", OcrBlockKind.Text, 0.6));
        var options = Default with { ConfidenceThreshold = 0.8 };

        var candidates = AiPostProcessRouter.Select(result, options);

        var candidate = Assert.Single(candidates);
        Assert.Equal(1, candidate.BlockIndex);
    }

    [Fact]
    public void Select_KeepsBlocksWithoutConfidence()
    {
        var result = Result(Block("无置信度", OcrBlockKind.Text, null));
        var options = Default with { ConfidenceThreshold = 0.1 };

        Assert.Single(AiPostProcessRouter.Select(result, options));
    }

    [Fact]
    public void Select_ReturnsCandidatesInReadingOrder()
    {
        var result = new OcrResult(
            "task",
            "demo",
            "1.0",
            "zh",
            [
                new OcrPage(1, 1000, 1400, [Block("第一页正文", OcrBlockKind.Text)]),
                new OcrPage(2, 1000, 1400, [Block("第二页正文", OcrBlockKind.Text)])
            ],
            TimeSpan.FromSeconds(1),
            0.9,
            []);

        var candidates = AiPostProcessRouter.Select(result, Default);

        Assert.Equal(new[] { 1, 2 }, candidates.Select(candidate => candidate.PageNumber));
    }
}
