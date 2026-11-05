using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>校验闸门（设计 §8）：只有过了内容红线的编辑才允许写回 IR。</summary>
public sealed class AiPostProcessValidatorTests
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

    private static OcrBlock Block(string text, OcrBlockKind kind = OcrBlockKind.Text) =>
        new(text, 0, 0, 100, 20, 0.9, kind);

    private static AiValidationResult Validate(OcrResult result, params AiBlockEdit[] edits) =>
        AiPostProcessValidator.Validate(result, AiPostProcessRouter.Select(result, Default), edits, Default);

    private static string ReasonOf(AiValidationResult result, int index) =>
        result.Decisions.Single(decision => decision.BlockIndex == index).Reason;

    [Fact]
    public void Validate_AcceptsLineBreakMerge()
    {
        var result = Result(Block("本 合 同 自 双 方 签 字 之 日 起\n生 效 。"));

        var validation = Validate(result, new AiBlockEdit(1, 0, Text: "本合同自双方签字之日起生效。"));

        Assert.Single(validation.Accepted);
        Assert.Equal("Accepted", ReasonOf(validation, 0));
    }

    [Fact]
    public void Validate_RejectsDroppedContent()
    {
        var result = Result(Block("第一段正文内容"));

        var validation = Validate(result, new AiBlockEdit(1, 0, Text: "第一段"));

        Assert.Empty(validation.Accepted);
        Assert.Equal("CharacterLoss", ReasonOf(validation, 0));
    }

    [Fact]
    public void Validate_RejectsRewriteOfNumbers()
    {
        var result = Result(Block("编号 12"));

        var validation = Validate(result, new AiBlockEdit(1, 0, Text: "编号 21"));

        Assert.Empty(validation.Accepted);
        Assert.Equal("NumberMismatch", ReasonOf(validation, 0));
    }

    [Fact]
    public void Validate_RejectsEmptyText()
    {
        var result = Result(Block("正文内容"));

        var validation = Validate(result, new AiBlockEdit(1, 0, Text: "   "));

        Assert.Empty(validation.Accepted);
        Assert.Equal("EmptyText", ReasonOf(validation, 0));
    }

    [Fact]
    public void Validate_RejectsExpansion()
    {
        var result = Result(Block("标题"));

        var validation = Validate(result, new AiBlockEdit(1, 0, Text: "标题标题标题"));

        Assert.Empty(validation.Accepted);
        Assert.Equal("LengthOutOfRange", ReasonOf(validation, 0));
    }

    [Fact]
    public void Validate_RejectsUnknownAndDuplicateBlocks()
    {
        var result = Result(Block("正 文"));

        var validation = Validate(
            result,
            new AiBlockEdit(1, 99, Text: "正文"),
            new AiBlockEdit(1, 0, Text: "正文"),
            new AiBlockEdit(1, 0, Text: "正文"));

        var unknown = validation.Decisions.Single(decision => decision.BlockIndex == 99);
        Assert.Equal("UnknownBlock", unknown.Reason);
        Assert.Equal("DuplicateEdit", validation.Decisions[^1].Reason);
        Assert.Single(validation.Accepted);
    }

    [Fact]
    public void Validate_RejectsUnchangedText()
    {
        // 模型把「不需要修改」的块原样返回：只差首尾空白也算未改动，不得写回、不得打 AI 标。
        var result = Result(Block("正文内容"));

        var validation = Validate(result, new AiBlockEdit(1, 0, Text: " 正文内容 "));

        Assert.Empty(validation.Accepted);
        Assert.Equal("NoChange", ReasonOf(validation, 0));
    }

    [Fact]
    public void Validate_NormalizesTableEditsToPipeText()
    {
        var original = "| 项目 | 金额 |\n| --- | --- |\n| 合计 | 100 |";
        var result = Result(Block(original, OcrBlockKind.Table));

        var validation = Validate(
            result,
            new AiBlockEdit(1, 0, Table: [["项目", "金额"], ["合计", "100"]]));

        var accepted = Assert.Single(validation.Accepted);
        Assert.Null(accepted.Table);
        Assert.StartsWith("| 项目 | 金额 |", accepted.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_RejectsTableShapeChange()
    {
        var result = Result(Block("| 项目 | 金额 |\n| --- | --- |\n| 合计 | 100 |", OcrBlockKind.Table));

        var validation = Validate(result, new AiBlockEdit(1, 0, Table: [["项目"], ["合计"]]));

        Assert.Empty(validation.Accepted);
        Assert.Equal("TableShapeMismatch", ReasonOf(validation, 0));
    }

    [Fact]
    public void Validate_RejectsTablePayloadForParagraph()
    {
        var result = Result(Block("普通段落"));

        var validation = Validate(result, new AiBlockEdit(1, 0, Table: [["a", "b"]]));

        Assert.Empty(validation.Accepted);
        Assert.Equal("TableShapeMismatch", ReasonOf(validation, 0));
    }

    [Fact]
    public void Validate_RejectsTableDowngradedToPlainText()
    {
        var result = Result(Block("| 项目 | 金额 |\n| --- | --- |", OcrBlockKind.Table));

        var validation = Validate(result, new AiBlockEdit(1, 0, Text: "项目 金额"));

        Assert.Empty(validation.Accepted);
        Assert.Equal("TableShapeMismatch", ReasonOf(validation, 0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public void Validate_RejectsLevelOutOfRange(int level)
    {
        var result = Result(Block("一级标题", OcrBlockKind.Title));

        var validation = Validate(result, new AiBlockEdit(1, 0, Level: level));

        Assert.Empty(validation.Accepted);
        Assert.Equal("InvalidLevel", ReasonOf(validation, 0));
    }

    [Fact]
    public void Validate_RejectsLevelOnParagraph()
    {
        var result = Result(Block("普通段落"));

        var validation = Validate(result, new AiBlockEdit(1, 0, Level: 2));

        Assert.Empty(validation.Accepted);
        Assert.Equal("InvalidLevel", ReasonOf(validation, 0));
    }

    [Fact]
    public void Validate_AcceptsTitleLevelChange()
    {
        var result = Result(Block("一级标题", OcrBlockKind.Title));

        var validation = Validate(result, new AiBlockEdit(1, 0, Level: 1));

        Assert.Equal(1, Assert.Single(validation.Accepted).Level!.Value);
    }

    [Fact]
    public void Validate_RejectsEmptyItemsAndItemsOnParagraph()
    {
        var list = Result(Block("- 项目一\n- 项目二", OcrBlockKind.List));
        var paragraph = Result(Block("普通段落"));

        var emptyItems = Validate(list, new AiBlockEdit(1, 0, Items: []));
        var wrongKind = Validate(paragraph, new AiBlockEdit(1, 0, Items: ["项目"]));

        Assert.Equal("InvalidItems", ReasonOf(emptyItems, 0));
        Assert.Equal("InvalidItems", ReasonOf(wrongKind, 0));
    }

    [Fact]
    public void Validate_AcceptsItemsForList()
    {
        var result = Result(Block("- 项目一\n- 项目二", OcrBlockKind.List));

        var validation = Validate(result, new AiBlockEdit(1, 0, Items: ["项目一", "项目二"]));

        Assert.Equal(2, Assert.Single(validation.Accepted).Items!.Count);
    }

    [Fact]
    public void Validate_AcceptsUncertainOnlyEdit()
    {
        var result = Result(Block("手写内容"));

        var validation = Validate(result, new AiBlockEdit(1, 0, Uncertain: true));

        var accepted = Assert.Single(validation.Accepted);
        Assert.True(accepted.Uncertain);
        Assert.Null(accepted.Text);
    }

    [Fact]
    public void Validate_MixedBatch_KeepsAcceptedAndRejectedSeparately()
    {
        var result = Result(Block("可合并 的 段落"), Block("被删掉的段落"));

        var validation = Validate(
            result,
            new AiBlockEdit(1, 0, Text: "可合并的段落"),
            new AiBlockEdit(1, 1, Text: "被"));

        Assert.Single(validation.Accepted);
        Assert.Equal(2, validation.Decisions.Count);
        Assert.Equal("CharacterLoss", ReasonOf(validation, 1));
    }
}
