using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>合并（设计 §9）：只写白名单字段，保留 bbox / 置信度 / 阅读顺序。</summary>
public sealed class AiPostProcessMergerTests
{
    private static OcrResult Result(params OcrBlock[] blocks) => new(
        "task",
        "demo",
        "1.0",
        "zh",
        [new OcrPage(1, 1000, 1400, blocks)],
        TimeSpan.FromSeconds(1),
        0.9,
        []);

    [Fact]
    public void Apply_WritesTextAndMarksAiSource()
    {
        var original = new OcrBlock("原 文", 10, 20, 300, 40, 0.87, OcrBlockKind.Text) { ReadingOrder = 3 };
        var result = Result(original);

        var merged = AiPostProcessMerger.Apply(result, [new AiBlockEdit(1, 0, Text: "原文")]);
        var block = merged.Pages[0].Blocks[0];

        Assert.Equal("原文", block.Text);
        Assert.Equal(OcrBlockSource.Ai, block.Source);
        Assert.Equal(10, block.X);
        Assert.Equal(20, block.Y);
        Assert.Equal(300, block.Width);
        Assert.Equal(40, block.Height);
        Assert.Equal(0.87, block.Confidence!.Value);
        Assert.Equal(3, block.ReadingOrder!.Value);
    }

    [Fact]
    public void Apply_WritesLevelAndItems()
    {
        var result = Result(
            new OcrBlock("标题", 0, 0, 100, 20, 0.9, OcrBlockKind.Title),
            new OcrBlock("- 一\n- 二", 0, 30, 100, 20, 0.9, OcrBlockKind.List));

        var merged = AiPostProcessMerger.Apply(
            result,
            [new AiBlockEdit(1, 0, Level: 2), new AiBlockEdit(1, 1, Items: ["一", "二"])]);

        Assert.Equal(2, merged.Pages[0].Blocks[0].Level!.Value);
        Assert.Equal(new[] { "一", "二" }, merged.Pages[0].Blocks[1].Items!);
    }

    [Fact]
    public void Apply_RecordsOriginalTextWhenPreserveOriginalEnabled()
    {
        var result = Result(new OcrBlock("原 文", 10, 20, 300, 40, 0.87, OcrBlockKind.Text));

        var merged = AiPostProcessMerger.Apply(
            result,
            [new AiBlockEdit(1, 0, Text: "原文")],
            preserveOriginal: true);

        Assert.Equal("原文", merged.Pages[0].Blocks[0].Text);
        Assert.Equal("原 文", merged.Pages[0].Blocks[0].OriginalText);
    }

    [Fact]
    public void Apply_DoesNotRecordOriginalTextForNonTextEdits()
    {
        var result = Result(new OcrBlock("标题", 0, 0, 100, 20, 0.9, OcrBlockKind.Title) { Level = 1 });

        var merged = AiPostProcessMerger.Apply(
            result,
            [new AiBlockEdit(1, 0, Level: 2)],
            preserveOriginal: true);

        Assert.Equal(2, merged.Pages[0].Blocks[0].Level!.Value);
        Assert.Null(merged.Pages[0].Blocks[0].OriginalText);
    }

    [Fact]
    public void Apply_LeavesOriginalTextNullWhenDisabled()
    {
        var result = Result(new OcrBlock("原 文", 0, 0, 100, 20, 0.9, OcrBlockKind.Text));

        var merged = AiPostProcessMerger.Apply(result, [new AiBlockEdit(1, 0, Text: "原文")]);

        Assert.Equal("原文", merged.Pages[0].Blocks[0].Text);
        Assert.Null(merged.Pages[0].Blocks[0].OriginalText);
    }

    [Fact]
    public void Apply_NeverClearsUncertain()
    {
        var result = Result(new OcrBlock("内容", 0, 0, 100, 20, 0.5, OcrBlockKind.Text) { Uncertain = true });

        var merged = AiPostProcessMerger.Apply(result, [new AiBlockEdit(1, 0, Text: "内容", Uncertain: false)]);

        Assert.True(merged.Pages[0].Blocks[0].Uncertain);
    }

    [Fact]
    public void Apply_SetsUncertainFromNotesWithoutMarkingAiSource()
    {
        var result = Result(new OcrBlock("手写内容", 0, 0, 100, 20, 0.5, OcrBlockKind.Text));

        var merged = AiPostProcessMerger.Apply(result, [new AiBlockEdit(1, 0, Uncertain: true)]);

        // 只标「不确定」没有改文本：来源仍是 OCR，避免预览里出现正文与原文一致的「AI 校对」。
        Assert.True(merged.Pages[0].Blocks[0].Uncertain);
        Assert.Equal(OcrBlockSource.Ocr, merged.Pages[0].Blocks[0].Source);
    }

    [Fact]
    public void Apply_IgnoresUnchangedText()
    {
        var result = Result(new OcrBlock("原文", 0, 0, 100, 20, 0.9, OcrBlockKind.Text));

        var merged = AiPostProcessMerger.Apply(
            result,
            [new AiBlockEdit(1, 0, Text: "原文")],
            preserveOriginal: true);

        // 空改动不产生新实例：文本、来源、原文备注都不变。
        Assert.Same(result, merged);
    }

    [Fact]
    public void Apply_IgnoresOutOfRangeIndex()
    {
        var result = Result(new OcrBlock("内容", 0, 0, 100, 20, 0.9, OcrBlockKind.Text));

        var merged = AiPostProcessMerger.Apply(result, [new AiBlockEdit(1, 9, Text: "内容")]);

        Assert.Same(result, merged);
    }

    [Fact]
    public void Apply_NoEdits_ReturnsSameInstance()
    {
        var result = Result(new OcrBlock("内容", 0, 0, 100, 20, 0.9, OcrBlockKind.Text));

        Assert.Same(result, AiPostProcessMerger.Apply(result, []));
    }

    [Fact]
    public void Apply_LeavesOtherPagesUntouched()
    {
        var result = new OcrResult(
            "task",
            "demo",
            "1.0",
            "zh",
            [
                new OcrPage(1, 1000, 1400, [new OcrBlock("第一页", 0, 0, 10, 10, 0.9, OcrBlockKind.Text)]),
                new OcrPage(2, 1000, 1400, [new OcrBlock("第二页", 0, 0, 10, 10, 0.9, OcrBlockKind.Text)])
            ],
            TimeSpan.FromSeconds(1),
            0.9,
            []);

        var merged = AiPostProcessMerger.Apply(result, [new AiBlockEdit(1, 0, Text: "第一页整理后")]);

        Assert.Same(result.Pages[1], merged.Pages[1]);
        Assert.Equal("第二页", merged.Pages[1].Blocks[0].Text);
    }
}
