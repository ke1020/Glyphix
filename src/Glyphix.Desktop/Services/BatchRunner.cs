using System.Diagnostics;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 批量执行器（设计文档 §14.1–§14.3）：并发上限、单任务失败隔离、可取消、进度经 IProgress 上报。
/// 批次参数在任务开始时快照合并，运行中修改批次参数不影响已开始任务。
/// </summary>
public sealed class BatchRunner : IBatchRunner
{
    private readonly IEngineRegistry _registry;
    private readonly IParameterMergeService _merge;
    private readonly ILogger<BatchRunner> _logger;

    public BatchRunner(IEngineRegistry registry, IParameterMergeService merge, ILogger<BatchRunner> logger)
    {
        _registry = registry;
        _merge = merge;
        _logger = logger;
    }

    public async Task RunAsync(BatchRequest request, IProgress<BatchProgress>? progress, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);

        var concurrency = Math.Clamp(request.Options.MaxConcurrency, 1, AppSettingsLimit);
        using var gate = new SemaphoreSlim(concurrency, concurrency);
        var tasks = request.Tasks.Select(input => RunItemAsync(input, request.Options, gate, progress, token)).ToArray();

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private const int AppSettingsLimit = 3;

    private async Task RunItemAsync(
        OcrTaskInput input,
        BatchOptions options,
        SemaphoreSlim gate,
        IProgress<BatchProgress>? progress,
        CancellationToken token)
    {
        var taskId = CreateTaskId(input);
        try
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            progress?.Report(new BatchProgress(taskId, BatchItemState.Canceled, 0, null, null, null));
            return;
        }

        try
        {
            if (token.IsCancellationRequested)
            {
                progress?.Report(new BatchProgress(taskId, BatchItemState.Canceled, 0, null, null, null));
                return;
            }

            progress?.Report(new BatchProgress(
                taskId, BatchItemState.Running, 0, null, null, null, OcrStage.Preparing));

            var engineId = FirstNonEmpty(input.Override?.EngineId, input.EngineId, options.DefaultEngineId);
            var engine = _registry.Resolve(engineId);
            if (engine is null)
            {
                progress?.Report(new BatchProgress(
                    taskId, BatchItemState.Failed, 0, null, null, "Engine.Error.NotInstalled"));
                return;
            }

            var appDefaults = new OcrParameterOverride(
                Language: options.DefaultLanguage,
                EngineId: options.DefaultEngineId,
                PreserveLayout: options.PreserveLayout);

            var engineDefaults = ParameterMergeService.FromEngineDefaults(
                engine.Descriptor.Defaults ?? new EngineParameterDefaults(null, null));

            // 「保留版面结构」是唯一的版面开关：批次值必须盖过清单默认值
            // （清单里各引擎默认 preserveLayout=true，否则批次关掉不会生效）。
            var batchLayer = new OcrParameterOverride(
                Language: input.Language,
                EngineId: input.EngineId,
                PreserveLayout: options.PreserveLayout);

            var parameters = _merge.Merge(
                appDefaults, engineDefaults, batchLayer, input.Override, options.EngineOptions, null);

            var engineProgress = new Progress<OcrProgress>(value =>
                progress?.Report(new BatchProgress(
                    taskId, BatchItemState.Running, value.Progress, null, null, null, value.Stage)));

            var stopwatch = Stopwatch.StartNew();
            var result = await engine.RecognizeAsync(input, parameters, engineProgress, token).ConfigureAwait(false);
            stopwatch.Stop();

            var itemResult = new BatchItemResult(taskId, input.SourcePath, BatchItemState.Succeeded, result, null, null);
            progress?.Report(new BatchProgress(taskId, BatchItemState.Succeeded, 1, itemResult, null, null));
            _logger.LogInformation("识别完成：{Path} 用时 {Elapsed} ms", input.SourcePath, stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            progress?.Report(new BatchProgress(taskId, BatchItemState.Canceled, 0, null, null, null));
        }
        catch (OcrEngineException ex)
        {
            _logger.LogWarning("识别失败：{Path} 原因 {Key}", input.SourcePath, ex.MessageKey);
            progress?.Report(new BatchProgress(
                taskId, BatchItemState.Failed, 0, null, ex.ErrorCode, ex.MessageKey));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogError(ex, "识别异常：{Path}", input.SourcePath);
            progress?.Report(new BatchProgress(
                taskId, BatchItemState.Failed, 0, null, null, "Engine.Error.Unknown"));
        }
        finally
        {
            gate.Release();
        }
    }

    private static string CreateTaskId(OcrTaskInput input) =>
        string.IsNullOrWhiteSpace(input.SourcePath) ? Guid.NewGuid().ToString("N") : input.SourcePath;

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? ParameterMergeService.FallbackEngineId;
}
