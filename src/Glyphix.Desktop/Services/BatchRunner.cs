using System.Diagnostics;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Glyphix.Desktop.Services.Feedback;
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
    private readonly IAiPostProcessor _aiPostProcessor;
    private readonly ITaskLogService _taskLog;
    private readonly ILogger<BatchRunner> _logger;

    public BatchRunner(
        IEngineRegistry registry,
        IParameterMergeService merge,
        IAiPostProcessor aiPostProcessor,
        ITaskLogService taskLog,
        ILogger<BatchRunner> logger)
    {
        _registry = registry;
        _merge = merge;
        _aiPostProcessor = aiPostProcessor;
        _taskLog = taskLog;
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

    /// <summary>
    /// 识别阶段（引擎自身 0→1，含引擎侧后处理）占任务总进度的比例；
    /// 开启 AI 校验时余下部分留给校验，两段首尾相接，进度条不会在换阶段时倒退。
    /// </summary>
    private const double RecognitionShare = 0.85;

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

            // 任务级开关：关掉的项完全跳过 AI 阶段（零网络、零 token）。
            var aiOptions = input.AiPostProcess ? options.AiPostProcess : null;

            // 识别只占总进度的一部分，余下留给 AI 校验：两段拼成同一条任务进度，切换阶段时不倒退。
            var recognitionShare = WillRunAiPostProcess(aiOptions) ? RecognitionShare : 1d;

            var engineProgress = new Progress<OcrProgress>(value =>
                progress?.Report(new BatchProgress(
                    taskId, BatchItemState.Running, value.Progress * recognitionShare, null, null, null, value.Stage)));

            var stopwatch = Stopwatch.StartNew();
            var result = await engine.RecognizeAsync(input, parameters, engineProgress, token).ConfigureAwait(false);
            stopwatch.Stop();

            // 确定性文本整理：与 AI 开关无关，总是执行。把扫描宽度造成的硬换行合回一段、
            // 处理英文行尾连字符；表格/代码/公式等块原样保留。
            result = OcrTextNormalizer.Normalize(result);

            result = await ApplyAiPostProcessAsync(taskId, input.SourcePath, result, aiOptions, progress, token)
                .ConfigureAwait(false);

            // AI 也可能原样带回带换行的文本：再整理一次（幂等），保证最终结果形态一致。
            result = OcrTextNormalizer.Normalize(result);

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

    /// <summary>
    /// AI 后处理（<c>docs/ai-postprocess-design.md</c> §11）：只在开启时调用；失败一律 fail-open——
    /// 保留识别原文并追加一条警告，任务仍算成功（AI 不得让识别结果失效）。
    /// 进度复用 <see cref="OcrStage.Postprocess"/>，并映射到任务进度的末段（识别占前
    /// <see cref="RecognitionShare"/>），与识别阶段合并成一条连续进度。
    /// </summary>
    private async Task<OcrResult> ApplyAiPostProcessAsync(
        string taskId,
        string sourcePath,
        OcrResult result,
        AiPostProcessOptions? aiOptions,
        IProgress<BatchProgress>? progress,
        CancellationToken token)
    {
        if (aiOptions is not { Enabled: true })
        {
            return result;
        }

        try
        {
            // AI 校验的 0.05→1.0 映射到任务进度的 85%→100%，与识别段合并成一条连续进度。
            var aiProgress = new Progress<OcrProgress>(value => progress?.Report(new BatchProgress(
                taskId,
                BatchItemState.Running,
                RecognitionShare + (Math.Clamp(value.Progress, 0, 1) * (1 - RecognitionShare)),
                null,
                null,
                null,
                value.Stage)));

            var outcome = await _aiPostProcessor
                .ProcessAsync(new AiPostProcessRequest(result, aiOptions), aiProgress, token)
                .ConfigureAwait(false);

            ReportAiSummary(outcome);
            return MergeWarnings(outcome.Result, outcome.Warnings);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 只记文案键/状态码，不记响应正文（规范 §9：日志不得包含原文）。
            _logger.LogWarning(
                "AI 后处理失败（{Reason}），保留识别原文：{Path}",
                ex is AiPostProcessException failure ? failure.MessageKey : ex.GetType().Name,
                sourcePath);

            // 超时单独一条文案（设计 §5：超时回退原文）；其余统一按「未生效」处理。
            var messageKey = ex is AiPostProcessException { Reason: AiPostProcessError.Timeout }
                ? "AiPostProcess.Warning.Timeout"
                : "AiPostProcess.Warning.Failed";

            return MergeWarnings(result,
            [
                new OcrWarning(OcrWarningLevel.Warning, messageKey, messageKey, null)
            ]);
        }
    }

    /// <summary>
    /// 任务日志页每任务一条汇总（设计 §13）：只记接受/拒绝计数，不记原文；
    /// 片级失败已由 <see cref="AiPostProcessOutcome.Warnings"/> 记入结果警告。
    /// </summary>
    private void ReportAiSummary(AiPostProcessOutcome outcome)
    {
        var rejected = outcome.Decisions.Count(decision => decision.Outcome == AiBlockOutcome.Rejected);
        var accepted = outcome.Decisions.Count - rejected;

        // 只经 ITaskLogService 落一次：它自己会写文件日志，这里再写 _logger 会重复一条。
        if (outcome.Decisions.Count > 0)
        {
            _taskLog.Write(TaskLogLevel.Info, "Log.AiPostProcess.Summary", accepted, rejected);
        }
    }

    private static OcrResult MergeWarnings(OcrResult result, IReadOnlyList<OcrWarning> warnings) =>
        warnings.Count == 0
            ? result
            : result with { Warnings = [.. result.Warnings, .. warnings] };

    private static string CreateTaskId(OcrTaskInput input) =>
        string.IsNullOrWhiteSpace(input.SourcePath) ? Guid.NewGuid().ToString("N") : input.SourcePath;

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? ParameterMergeService.FallbackEngineId;

    /// <summary>
    /// 与 <c>AiPostProcessor</c> 的短路条件一致：任务未开启 AI、或未配置模型时不会上报校验进度，
    /// 这时识别独占整条任务进度，避免进度条停在中途等一个不会出现的阶段。
    /// </summary>
    private static bool WillRunAiPostProcess(AiPostProcessOptions? ai) =>
        ai is { Enabled: true } && !string.IsNullOrWhiteSpace(ai.Model);
}
