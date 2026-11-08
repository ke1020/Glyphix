using System.Collections.ObjectModel;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Tests.Support;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 编排层（设计 §14「编排」）：AI 后处理只在开启时调用；失败一律 fail-open（保留原文 + 一条警告，
/// 任务仍算成功）；取消原样上抛；进度复用 <see cref="OcrStage.Postprocess"/>；日志不含原文。
/// </summary>
public sealed class BatchRunnerAiPostProcessTests
{
    private const string SourcePath = @"C:\docs\sample.png";
    private const string OriginalText = "机密原文：合同金额 1234";

    private static OcrResult CreateResult(IReadOnlyList<OcrWarning>? warnings = null, string text = OriginalText) =>
        new(
            "task",
            FakeEngine.EngineId,
            "1.0",
            "zh",
            [new OcrPage(1, 1000, 1400, [new OcrBlock(text, 10, 20, 300, 40, 0.9, OcrBlockKind.Text)])],
            TimeSpan.FromSeconds(1),
            0.9,
            warnings ?? []);

    private static AiPostProcessOptions EnabledOptions() => new() { Enabled = true, Model = "gpt-test" };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NotEnabled_NeverCallsProcessor(bool useNullOptions)
    {
        var processor = new FakeAiPostProcessor(ThrowIfCalled);
        var original = CreateResult();

        var run = await RunAsync(original, useNullOptions ? null : EnabledOptions() with { Enabled = false }, processor);

        Assert.Equal(0, processor.Calls);
        Assert.Equal(BatchItemState.Succeeded, run.FinalState);
        Assert.Same(original, run.Item!.Result);
        Assert.Empty(run.Item.Result!.Warnings);
    }

    [Fact]
    public async Task TaskSwitchOff_SkipsProcessorEvenWhenOptionsEnabled()
    {
        var processor = new FakeAiPostProcessor(ThrowIfCalled);
        var original = CreateResult();

        var run = await RunAsync(original, EnabledOptions(), processor, taskAiEnabled: false);

        Assert.Equal(0, processor.Calls);
        Assert.Equal(BatchItemState.Succeeded, run.FinalState);
        Assert.Same(original, run.Item!.Result);
        Assert.Empty(run.Item.Result!.Warnings);
    }

    [Fact]
    public async Task Success_UsesAiResultAndAppendsWarnings()
    {
        var originalWarning = new OcrWarning(OcrWarningLevel.Info, "Engine.Warning.Original", "Engine.Warning.Original", null);
        var aiWarning = new OcrWarning(
            OcrWarningLevel.Warning, "AiPostProcess.Warning.Partial", "AiPostProcess.Warning.Partial", 1);

        var original = CreateResult([originalWarning]);
        // 契约（设计 §4.2）：outcome.Warnings 由调用方追加，Result 里只有合并后的 IR。
        var aiResult = original with { Pages = [] };

        var processor = new FakeAiPostProcessor(
            (_, _, _) => Task.FromResult(new AiPostProcessOutcome(aiResult, [], [aiWarning])));

        var run = await RunAsync(original, EnabledOptions(), processor);

        Assert.Equal(1, processor.Calls);
        Assert.Equal(BatchItemState.Succeeded, run.FinalState);
        Assert.Empty(run.Item!.Result!.Pages);
        Assert.Equal(
            new[] { "Engine.Warning.Original", "AiPostProcess.Warning.Partial" },
            run.Item.Result.Warnings.Select(warning => warning.Code));
    }

    [Fact]
    public async Task Decisions_AreSummarizedInTaskLog()
    {
        AiBlockDecision[] decisions =
        [
            AiBlockDecision.Accept(1, 0),
            AiBlockDecision.Reject(1, 1, AiRejectReason.NumberMismatch)
        ];

        var processor = new FakeAiPostProcessor((request, _, _) =>
            Task.FromResult(new AiPostProcessOutcome(request.Result, decisions, [])));

        var run = await RunAsync(CreateResult(), EnabledOptions(), processor);

        var entry = Assert.Single(run.TaskLog.Writes);
        Assert.Equal(TaskLogLevel.Info, entry.Level);
        Assert.Equal("Log.AiPostProcess.Summary", entry.MessageKey);
        Assert.Equal(new object?[] { 1, 1 }, entry.Args);
    }

    [Fact]
    public async Task PassesOptionsSnapshotToProcessor()
    {
        var options = EnabledOptions() with { Model = "snapshot-model", TimeoutSeconds = 7 };
        var original = CreateResult();

        var processor = new FakeAiPostProcessor(
            (request, _, _) => Task.FromResult(new AiPostProcessOutcome(request.Result, [], [])));

        await RunAsync(original, options, processor);

        Assert.NotNull(processor.LastRequest);
        Assert.Same(options, processor.LastRequest!.Options);
        Assert.Same(original, processor.LastRequest.Result);
    }

    [Fact]
    public async Task Failure_KeepsOriginalAndAddsWarning()
    {
        var original = CreateResult();
        var processor = new FakeAiPostProcessor((_, _, _) => throw new AiPostProcessException(
            "AiPostProcess.Error.Auth", AiPostProcessError.Auth, 401));

        var run = await RunAsync(original, EnabledOptions(), processor);

        Assert.Equal(BatchItemState.Succeeded, run.FinalState);

        var result = run.Item!.Result!;
        Assert.Equal(OriginalText, result.Pages[0].Blocks[0].Text);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal("AiPostProcess.Warning.Failed", warning.Code);
        Assert.Equal("AiPostProcess.Warning.Failed", warning.MessageKey);
        Assert.Equal(OcrWarningLevel.Warning, warning.Level);
    }

    [Fact]
    public async Task Timeout_UsesDedicatedWarningKey()
    {
        var processor = new FakeAiPostProcessor((_, _, _) => throw new AiPostProcessException(
            "AiPostProcess.Error.Timeout", AiPostProcessError.Timeout));

        var run = await RunAsync(CreateResult(), EnabledOptions(), processor);

        var warning = Assert.Single(run.Item!.Result!.Warnings);
        Assert.Equal("AiPostProcess.Warning.Timeout", warning.MessageKey);
        Assert.Equal(BatchItemState.Succeeded, run.FinalState);
    }

    [Fact]
    public async Task Failure_LogOmitsRecognizedText()
    {
        // detail 视为可能夹带响应正文：日志只允许出现文案键与路径。
        var processor = new FakeAiPostProcessor((_, _, _) => throw new AiPostProcessException(
            "AiPostProcess.Error.InvalidResponse", AiPostProcessError.InvalidResponse, detail: OriginalText));

        var run = await RunAsync(CreateResult(), EnabledOptions(), processor);

        Assert.Contains(run.Logger.Messages, message => message.Contains("AiPostProcess.Error.InvalidResponse", StringComparison.Ordinal));
        Assert.DoesNotContain(run.Logger.Messages, message => message.Contains(OriginalText, StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnknownException_FailsOpenWithoutLoggingText()
    {
        var processor = new FakeAiPostProcessor((_, _, _) => throw new InvalidOperationException(OriginalText));

        var run = await RunAsync(CreateResult(), EnabledOptions(), processor);

        Assert.Equal(BatchItemState.Succeeded, run.FinalState);
        Assert.Equal("AiPostProcess.Warning.Failed", Assert.Single(run.Item!.Result!.Warnings).Code);
        Assert.Contains(run.Logger.Messages, message => message.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
        Assert.DoesNotContain(run.Logger.Messages, message => message.Contains(OriginalText, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancellation_PropagatesAsCanceled()
    {
        var processor = new FakeAiPostProcessor((_, _, _) => throw new OperationCanceledException());

        var run = await RunAsync(CreateResult(), EnabledOptions(), processor);

        Assert.Equal(BatchItemState.Canceled, run.FinalState);
        Assert.DoesNotContain(run.Progress, entry => entry.State == BatchItemState.Succeeded);
        Assert.DoesNotContain(run.Progress, entry => entry.ItemResult?.Result is { Warnings.Count: > 0 });
    }

    [Fact]
    public async Task PostprocessProgress_IsMergedIntoTaskProgress()
    {
        var processor = new FakeAiPostProcessor((request, progress, _) =>
        {
            progress?.Report(new OcrProgress(1, 1, 0.5, OcrStage.Postprocess));
            return Task.FromResult(new AiPostProcessOutcome(request.Result, [], []));
        });

        var run = await RunAsync(CreateResult(), EnabledOptions(), processor);

        // Progress<T> 异步投递，等它到达再断言。
        for (var i = 0; i < 100 && !run.Progress.Any(entry => entry.Stage == OcrStage.Postprocess); i++)
        {
            await Task.Delay(10);
        }

        // AI 校验的进度映射到任务进度末段（识别占 85%），不会把已完成的识别进度覆盖回去。
        var entry = Assert.Single(run.Progress, item => item.Stage == OcrStage.Postprocess);
        Assert.Equal(BatchItemState.Running, entry.State);
        Assert.Equal(0.925, entry.Progress, 6);
        Assert.Equal(BatchItemState.Succeeded, run.FinalState);
    }

    private static Task<AiPostProcessOutcome> ThrowIfCalled(
        AiPostProcessRequest request, IProgress<OcrProgress>? progress, CancellationToken token) =>
        throw new InvalidOperationException("关闭时不得调用 AI 后处理。");

    private static async Task<RunResult> RunAsync(
        OcrResult original,
        AiPostProcessOptions? aiOptions,
        IAiPostProcessor processor,
        bool taskAiEnabled = true)
    {
        var logger = new CapturingLogger();
        var taskLog = new FakeTaskLog();
        var runner = new BatchRunner(
            new FakeRegistry(new FakeEngine(original)),
            new ParameterMergeService(),
            processor,
            taskLog,
            new FakePdfPageRenderer(),
            new FakeAppPaths(),
            logger);

        var progress = new RecordingProgress<BatchProgress>();
        var request = new BatchRequest(
            [new OcrTaskInput(SourcePath, null, FakeEngine.EngineId, null, AiPostProcess: taskAiEnabled)],
            new BatchOptions(
                FakeEngine.EngineId,
                "zh",
                true,
                1,
                new Dictionary<string, string>(StringComparer.Ordinal),
                aiOptions));

        await runner.RunAsync(request, progress, CancellationToken.None);

        var item = progress.Items.LastOrDefault(entry => entry.ItemResult is not null)?.ItemResult;
        return new RunResult(progress.Items[^1].State, item, logger, progress.Items, taskLog);
    }

    private sealed record RunResult(
        BatchItemState FinalState,
        BatchItemResult? Item,
        CapturingLogger Logger,
        IReadOnlyList<BatchProgress> Progress,
        FakeTaskLog TaskLog);

    private sealed class FakeTaskLog : ITaskLogService
    {
        public ObservableCollection<TaskLogEntry> Entries { get; } = [];

        public List<(TaskLogLevel Level, string MessageKey, object?[] Args)> Writes { get; } = [];

        public void Write(TaskLogLevel level, string messageKey, params object?[] args) =>
            Writes.Add((level, messageKey, args));

        public void WriteText(TaskLogLevel level, string message) =>
            Writes.Add((level, message, []));

        public void Clear() => Writes.Clear();
    }

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        public List<T> Items { get; } = [];

        public void Report(T value) => Items.Add(value);
    }

    private sealed class CapturingLogger : ILogger<BatchRunner>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    private sealed class FakeAiPostProcessor(
        Func<AiPostProcessRequest, IProgress<OcrProgress>?, CancellationToken, Task<AiPostProcessOutcome>> handler)
        : IAiPostProcessor
    {
        public int Calls { get; private set; }

        public AiPostProcessRequest? LastRequest { get; private set; }

        public Task<AiPostProcessOutcome> ProcessAsync(
            AiPostProcessRequest request,
            IProgress<OcrProgress>? progress,
            CancellationToken token)
        {
            Calls++;
            LastRequest = request;
            return handler(request, progress, token);
        }
    }

    private sealed class FakeEngine(OcrResult result) : IOcrEngine
    {
        public const string EngineId = "fake-engine";

        public EngineDescriptor Descriptor { get; } = new(
            EngineId,
            "Engine.Fake.DisplayName",
            "1.0",
            EngineCapability.PrintedText,
            [],
            EngineRuntimeKind.NativeCpu,
            ["win-x64"]);

        public Task<OcrResult> RecognizeAsync(
            OcrTaskInput input,
            EffectiveOcrParameters parameters,
            IProgress<OcrProgress>? progress,
            CancellationToken token) => Task.FromResult(result);
    }

    private sealed class FakeRegistry(IOcrEngine engine) : IEngineRegistry
    {
        public IReadOnlyList<EngineDescriptor> GetEngines() => [engine.Descriptor];

        public EngineDescriptor? Find(string engineId) => engine.Descriptor;

        public IOcrEngine? Resolve(string engineId) => engine;
    }
}
