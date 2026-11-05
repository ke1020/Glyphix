using Avalonia.Controls;
using Glyphix.Core.Domain;
using Glyphix.Desktop.Services.Localization;
using Glyphix.Desktop.ViewModels;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 队列状态机：引擎线程的进度经 Progress&lt;T&gt; 异步投递，可能晚于终态到达；
/// 终态（已完成/失败/取消）不允许再被迟到的「识别中」覆盖。
/// </summary>
public sealed class BatchTaskItemStatusTests
{
    [Fact]
    public void LateRunningProgress_DoesNotRevertSucceeded()
    {
        using var item = CreateItem();
        item.ResetForRun();

        item.Apply(Running(), null);
        item.Apply(Terminal(BatchItemState.Succeeded), null);
        item.Apply(Running(), null);

        Assert.Equal(BatchItemState.Succeeded, item.State);
        Assert.True(item.IsSucceeded);
        Assert.Equal("Batch.Status.Succeeded", item.StatusText);
    }

    [Fact]
    public void LateRunningProgress_DoesNotRevertFailedOrCanceled()
    {
        using var item = CreateItem();

        item.ResetForRun();
        item.Apply(Running(), null);
        item.Apply(Terminal(BatchItemState.Failed), null);
        item.Apply(Running(), null);
        Assert.Equal(BatchItemState.Failed, item.State);

        item.ResetForRun();
        item.Apply(Running(), null);
        item.Apply(Terminal(BatchItemState.Canceled), null);
        item.Apply(Running(), null);
        Assert.Equal(BatchItemState.Canceled, item.State);
    }

    [Fact]
    public void Running_StatusTextFollowsEngineStage()
    {
        using var item = CreateItem();
        item.ResetForRun();

        Assert.Equal("Batch.Status.Pending", item.StatusText);

        var expected = new (OcrStage Stage, string Key)[]
        {
            (OcrStage.Preparing, "Batch.Status.Optimizing"),
            (OcrStage.Orientation, "Batch.Status.Orientation"),
            (OcrStage.Layout, "Batch.Status.Layout"),
            (OcrStage.Recognition, "Batch.Status.Recognizing"),
            (OcrStage.Postprocess, "Batch.Status.Postprocess"),
            (OcrStage.Finalizing, "Batch.Status.Finalizing")
        };

        foreach (var (stage, key) in expected)
        {
            item.Apply(Running(stage), null);
            Assert.Equal(key, item.StatusText);
            Assert.Equal(stage, item.Stage);
        }

        item.Apply(Terminal(BatchItemState.Succeeded), null);
        Assert.Equal("Batch.Status.Succeeded", item.StatusText);
        Assert.Null(item.Stage);
    }

    [Fact]
    public void Running_WithoutStage_FallsBackToRecognizing()
    {
        using var item = CreateItem();
        item.ResetForRun();

        item.Apply(Running(null), null);

        Assert.Equal("Batch.Status.Running", item.StatusText);
    }

    private static BatchProgress Running(OcrStage? stage = null) =>
        new("sample.png", BatchItemState.Running, 0.4, null, null, null, stage);

    private static BatchProgress Terminal(BatchItemState state) =>
        new("sample.png", state, 1, null, null, null);

    private static BatchTaskItemViewModel CreateItem() => new(
        "sample.png",
        1024,
        DateTimeOffset.Now,
        _ => "engine",
        _ => { },
        _ => { },
        _ => { },
        _ => { },
        new StubLocalizer());

    private sealed class StubLocalizer : ILocalizer
    {
        public event EventHandler? LanguageChanged
        {
            add { }
            remove { }
        }

        public string CurrentLanguage => "zh-CN";

        public IReadOnlyList<LanguageDescriptor> Languages => [new("zh-CN", "Language.Chinese")];

        public string this[string key] => key;

        public string Format(string key, params object?[] args) => key;

        public ResourceDictionary CreateResourceDictionary() => [];

        public void SetLanguage(string language)
        {
        }
    }
}
