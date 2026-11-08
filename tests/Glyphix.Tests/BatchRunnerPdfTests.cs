using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Media;
using Glyphix.Media.Pdf;
using Glyphix.Tests.Support;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// PDF 输入的编排：渲染 → 逐页识别 → 合并多页结果。
/// 引擎只看到单页 PNG，页码由编排层换回 PDF 的真实页码。
/// </summary>
public sealed class BatchRunnerPdfTests : IDisposable
{
    private const string PdfPath = @"C:\docs\扫描件.pdf";

    private readonly FakeAppPaths _paths = new();

    public void Dispose()
    {
        if (Directory.Exists(_paths.Root))
        {
            Directory.Delete(_paths.Root, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_PdfRendersEveryPageAndMergesIntoOneResult()
    {
        var pdf = new FakePdfPageRenderer { PageCounts = { [PdfPath] = 3 } };
        var engine = new RecordingEngine();

        var run = await RunAsync(pdf, engine, pageRange: null);

        // 每页一次引擎调用，参数里是渲染出的页图路径
        Assert.Equal(3, engine.Calls.Count);
        Assert.All(engine.Calls, call => Assert.EndsWith(".png", call.SourcePath, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(
            ["page-0001.png", "page-0002.png", "page-0003.png"],
            engine.Calls.Select(call => Path.GetFileName(call.SourcePath)));

        var result = Assert.IsType<OcrResult>(run.Item?.Result);
        Assert.Equal(PdfPath, result.TaskId);
        Assert.Equal([1, 2, 3], result.Pages.Select(page => page.PageNumber));
        // 每页都带上自己的渲染图，预览与图片块裁图都靠它
        Assert.All(result.Pages, page =>
        {
            Assert.NotNull(page.ImagePath);
            Assert.EndsWith(".png", page.ImagePath, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Equal(BatchItemState.Succeeded, run.FinalState);
    }

    [Fact]
    public async Task RunAsync_PdfHonoursPageRange()
    {
        var pdf = new FakePdfPageRenderer { PageCounts = { [PdfPath] = 5 } };
        var engine = new RecordingEngine();

        var run = await RunAsync(pdf, engine, pageRange: "2,4-5");

        Assert.Equal(
            ["page-0002.png", "page-0004.png", "page-0005.png"],
            engine.Calls.Select(call => Path.GetFileName(call.SourcePath)));
        Assert.Equal([2, 4, 5], run.Item?.Result?.Pages.Select(page => page.PageNumber));
    }

    [Fact]
    public async Task RunAsync_PdfReportsPageProgressWithinRecognitionShare()
    {
        var pdf = new FakePdfPageRenderer { PageCounts = { [PdfPath] = 2 } };
        var engine = new RecordingEngine();

        var run = await RunAsync(pdf, engine, pageRange: null);

        // Progress<T> 异步投递：等页码进度到齐再断言
        for (var i = 0; i < 100 && !run.Progress.Any(entry => entry.TotalPages == 2); i++)
        {
            await Task.Delay(10);
        }

        var pageEntries = run.Progress.Where(entry => entry.TotalPages == 2).ToList();
        Assert.NotEmpty(pageEntries);
        Assert.All(pageEntries, entry => Assert.InRange(entry.Progress, 0, 1));
        // 第一页的进度不会越过 1/2（多页不会在第一页就把进度条顶满）
        Assert.All(pageEntries.Where(entry => entry.Page == 1), entry => Assert.True(entry.Progress <= 0.5));
    }

    [Fact]
    public async Task RunAsync_RealRendererHandsDecodablePageImagesToEngine()
    {
        // 真渲染器 + 真 PDF：验证「渲染 → 落盘 → 交给引擎」这条链路本身没问题，
        // 而不是只有替身能跑通。
        Directory.CreateDirectory(_paths.Root);
        var pdfPath = CreatePdf(Path.Combine(_paths.Root, "real.pdf"), pageCount: 2);
        var renderer = new PdfPageRenderer(
            new MediaOptions { PdfRenderDpi = 96 },
            NullLogger<PdfPageRenderer>.Instance);
        var engine = new RecordingEngine();

        var run = await RunAsync(renderer, engine, pageRange: null, sourcePath: pdfPath);

        Assert.Equal(BatchItemState.Succeeded, run.FinalState);
        Assert.Equal(2, engine.Calls.Count);
        Assert.All(engine.Calls, call =>
        {
            Assert.True(File.Exists(call.SourcePath));
            using var bitmap = SKBitmap.Decode(call.SourcePath);
            Assert.NotNull(bitmap);
        });
    }

    [Fact]
    public async Task RunAsync_PdfWithOnlyInvalidPagesFails()
    {
        var pdf = new FakePdfPageRenderer { PageCounts = { [PdfPath] = 2 } };
        var engine = new RecordingEngine();

        var run = await RunAsync(pdf, engine, pageRange: "9-10");

        Assert.Equal(BatchItemState.Failed, run.FinalState);
        Assert.Empty(engine.Calls);
        Assert.Contains("Pdf.Error.PageRangeEmpty", run.ErrorKeys);
    }

    private async Task<RunResult> RunAsync(
        IPdfPageRenderer pdf,
        RecordingEngine engine,
        string? pageRange,
        string sourcePath = PdfPath)
    {
        var runner = new BatchRunner(
            new SingleEngineRegistry(engine),
            new ParameterMergeService(),
            new NullAiPostProcessor(),
            new NullTaskLog(),
            pdf,
            _paths,
            new NullLogger());

        var progress = new RecordingProgress();
        var request = new BatchRequest(
            [new OcrTaskInput(sourcePath, null, RecordingEngine.EngineId, new OcrParameterOverride(PageRange: pageRange))],
            new BatchOptions(RecordingEngine.EngineId, "zh", true, 1, new Dictionary<string, string>()));

        await runner.RunAsync(request, progress, CancellationToken.None);

        var item = progress.Items.LastOrDefault(entry => entry.ItemResult is not null)?.ItemResult;
        return new RunResult(
            progress.Items[^1].State,
            item,
            progress.Items,
            progress.Items.Select(entry => entry.ErrorMessageKey).OfType<string>().ToList());
    }

    private sealed record RunResult(
        BatchItemState FinalState,
        BatchItemResult? Item,
        IReadOnlyList<BatchProgress> Progress,
        IReadOnlyList<string> ErrorKeys);

    /// <summary>用 SkiaSharp 现场生成 PDF，避免在仓库里放二进制样本。</summary>
    private static string CreatePdf(string path, int pageCount)
    {
        using var stream = File.Create(path);
        using var document = SKDocument.CreatePdf(stream);
        using var font = new SKFont(SKTypeface.Default, 24);

        for (var page = 1; page <= pageCount; page++)
        {
            var canvas = document.BeginPage(595, 842);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            canvas.DrawText($"Page {page}", 60, 100, SKTextAlign.Left, font, paint);
            document.EndPage();
        }

        document.Close();
        return path;
    }

    /// <summary>记录每次调用拿到的源路径，并逐页上报 0→1 的引擎进度。</summary>
    private sealed class RecordingEngine : IOcrEngine
    {
        public const string EngineId = "fake-pdf-engine";

        public List<OcrTaskInput> Calls { get; } = [];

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
            CancellationToken token)
        {
            Calls.Add(input);
            progress?.Report(new OcrProgress(1, 1, 0.5, OcrStage.Recognition));
            progress?.Report(new OcrProgress(1, 1, 1, OcrStage.Finalizing));

            var page = new OcrPage(1, 200, 300, [new OcrBlock("文本", 0, 0, 10, 10, null, OcrBlockKind.Text)]);
            return Task.FromResult(new OcrResult(
                input.SourcePath,
                EngineId,
                "1.0",
                "zh",
                [page],
                TimeSpan.FromMilliseconds(1),
                null,
                []));
        }
    }

    private sealed class SingleEngineRegistry(IOcrEngine engine) : IEngineRegistry
    {
        public IReadOnlyList<EngineDescriptor> GetEngines() => [engine.Descriptor];

        public EngineDescriptor? Find(string engineId) => engine.Descriptor;

        public IOcrEngine? Resolve(string engineId) => engine;
    }

    private sealed class NullAiPostProcessor : IAiPostProcessor
    {
        public Task<AiPostProcessOutcome> ProcessAsync(
            AiPostProcessRequest request,
            IProgress<OcrProgress>? progress,
            CancellationToken token) => throw new InvalidOperationException("PDF 用例不涉及 AI 后处理。");
    }

    private sealed class NullTaskLog : ITaskLogService
    {
        public System.Collections.ObjectModel.ObservableCollection<TaskLogEntry> Entries { get; } = [];

        public void Write(TaskLogLevel level, string messageKey, params object?[] args)
        {
        }

        public void WriteText(TaskLogLevel level, string message)
        {
        }

        public void Clear()
        {
        }
    }

    private sealed class RecordingProgress : IProgress<BatchProgress>
    {
        public List<BatchProgress> Items { get; } = [];

        public void Report(BatchProgress value) => Items.Add(value);
    }

    private sealed class NullLogger : ILogger<BatchRunner>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => false;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
        }
    }
}
