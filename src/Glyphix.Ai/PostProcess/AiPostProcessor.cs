using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Microsoft.Extensions.Logging;

namespace Glyphix.Ai.PostProcess;

/// <summary>
/// 编排实现（设计 §3）：路由 → 分片 → 在线调用 → 校验 → 合并，串起 002/003/006。
/// 失败一律 fail-open：该片块保留原文并追加警告，整篇结果仍可直接入库；
/// 只有用户取消会原样上抛 <see cref="OperationCanceledException"/>。
/// <para>
/// 正式日志只记计数与文案键；开启「调试模式」后另外输出 <see cref="LogLevel.Debug"/> 的详细日志
/// （发给模型的原文、模型返回的原文、逐块判定与改写前后文本），供排查使用。
/// </para>
/// </summary>
public sealed class AiPostProcessor : IAiPostProcessor
{
    /// <summary>路由 + 分片完成时的进度；之后按片推进到 <see cref="EndProgress"/>（设计 §11）。</summary>
    private const double StartProgress = 0.05;

    private const double EndProgress = 0.95;

    private const string PartialWarningKey = "AiPostProcess.Warning.Partial";

    private const string TimeoutWarningKey = "AiPostProcess.Warning.Timeout";

    /// <summary>不转义非 ASCII，中文块文本按原文发送（转义只会白白消耗 token）。</summary>
    private static readonly JsonSerializerOptions PayloadJson = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    private readonly IAiChatClient _chat;
    private readonly IAiApiKeyProvider _apiKeyProvider;
    private readonly ILogger<AiPostProcessor> _logger;
    private readonly object _gateLock = new();
    private SemaphoreSlim? _globalGate;

    public AiPostProcessor(
        IAiChatClient chat,
        IAiApiKeyProvider apiKeyProvider,
        ILogger<AiPostProcessor> logger)
    {
        _chat = chat;
        _apiKeyProvider = apiKeyProvider;
        _logger = logger;
    }

    public async Task<AiPostProcessOutcome> ProcessAsync(
        AiPostProcessRequest request,
        IProgress<OcrProgress>? progress,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);

        var options = request.Options;
        var result = request.Result;

        // 未开启或未配置模型：短路，零网络、零分配（设计 §10.1）。
        if (!options.Enabled || string.IsNullOrWhiteSpace(options.Model))
        {
            return new AiPostProcessOutcome(result, [], []);
        }

        var candidates = AiPostProcessRouter.Select(result, options);
        if (candidates.Count == 0)
        {
            return new AiPostProcessOutcome(result, [], []);
        }

        var chunks = AiPostProcessChunker.Split(candidates, options);
        var totalPages = Math.Max(1, result.Pages.Count);
        progress?.Report(new OcrProgress(candidates[0].PageNumber, totalPages, StartProgress, OcrStage.Postprocess));

        if (chunks.Count == 0)
        {
            return new AiPostProcessOutcome(result, [], []);
        }

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug(
                "AI 校对分片：模型 {Model}，候选 {Candidates} 块 → {Chunks} 片（单片上限 {MaxBlocks} 块 / {MaxChars} 字符）",
                options.Model, candidates.Count, chunks.Count, options.MaxBlocksPerChunk, options.MaxCharsPerChunk);
            _logger.LogDebug("AI 校对系统提示词：{Prompt}", AiPrompt.SystemPrompt);
        }

        var apiKey = await _apiKeyProvider.GetAsync(options.ApiKeySecretKey, token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            // 缺密钥属于配置问题：交给 BatchRunner 的 fail-open 处理并记文案键。
            throw new AiPostProcessException("AiPostProcess.Error.NotConfigured", AiPostProcessError.InvalidRequest);
        }

        var stopwatch = Stopwatch.StartNew();
        var outcomes = await RunChunksAsync(chunks, result, options, apiKey, totalPages, progress, token)
            .ConfigureAwait(false);
        stopwatch.Stop();

        var accepted = new List<AiBlockEdit>();
        var decisions = new List<AiBlockDecision>();
        var warnings = new List<OcrWarning>();
        foreach (var outcome in outcomes)
        {
            accepted.AddRange(outcome.Edits);
            decisions.AddRange(outcome.Decisions);
            if (outcome.Warning is { } warning)
            {
                warnings.Add(warning);
            }
        }

        var merged = AiPostProcessMerger.Apply(result, accepted, options.PreserveOriginal);
        LogAppliedEdits(result, merged, accepted);
        progress?.Report(new OcrProgress(candidates[0].PageNumber, totalPages, 1.0, OcrStage.Postprocess));

        // 只记计数与耗时，不记原文（规范 §9、设计 §13）。
        _logger.LogInformation(
            "AI 后处理完成：模型 {Model}，片 {Chunks}，接受 {Accepted}，拒绝 {Rejected}，耗时 {Elapsed} ms",
            options.Model,
            chunks.Count,
            accepted.Count,
            decisions.Count(decision => decision.Outcome == AiBlockOutcome.Rejected),
            stopwatch.ElapsedMilliseconds);

        return new AiPostProcessOutcome(merged, decisions, warnings);
    }

    private async Task<ChunkOutcome[]> RunChunksAsync(
        IReadOnlyList<AiChunk> chunks,
        OcrResult result,
        AiPostProcessOptions options,
        string apiKey,
        int totalPages,
        IProgress<OcrProgress>? progress,
        CancellationToken token)
    {
        var outcomes = new ChunkOutcome[chunks.Count];
        var completed = 0;

        // 片间并发受 MaxConcurrency 约束（设计 §12）；结果仍按片序合并，避免乱序。
        var degree = Math.Clamp(options.MaxConcurrency, 1, 4);
        using var gate = new SemaphoreSlim(degree, degree);

        var tasks = chunks.Select(async (chunk, index) =>
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                outcomes[index] = await ProcessChunkAsync(chunk, chunks.Count, result, options, apiKey, token)
                    .ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }

            var done = Interlocked.Increment(ref completed);
            progress?.Report(new OcrProgress(
                chunk.Blocks[0].PageNumber,
                totalPages,
                StartProgress + ((EndProgress - StartProgress) * done / chunks.Count),
                OcrStage.Postprocess));
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return outcomes;
    }

    /// <summary>
    /// 单次在线调用（设计 §12 全局限流）：所有文档共用同一闸门，容量按首次请求的
    /// <c>MaxConcurrency</c> 固化——在线 API 的 QPS 与本地识别算力无关，必须有跨文档硬上限。
    /// 运行中改设置只影响新批次；文档内并发仍按各自快照限流。
    /// </summary>
    private async Task<string> CompleteAsync(
        AiChunk chunk,
        int chunkCount,
        AiPostProcessOptions options,
        string apiKey,
        CancellationToken token)
    {
        var userContent = BuildUserContent(chunk);

        // 调试模式的详细日志：含发给模型的原文（正式日志只记计数，见设计 §13）。
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug(
                "AI 校对请求（片 {Chunk}/{Chunks}，{Count} 块）：{Payload}",
                chunk.Index + 1, chunkCount, chunk.Blocks.Count, userContent);
        }

        var gate = ResolveGlobalGate(options.MaxConcurrency);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var content = await _chat.CompleteAsync(
                apiKey,
                new AiChatRequest
                {
                    BaseUrl = options.BaseUrl,
                    Model = options.Model,
                    SystemPrompt = AiPrompt.SystemPrompt,
                    UserContent = userContent,
                    TimeoutSeconds = options.TimeoutSeconds
                },
                token).ConfigureAwait(false);

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug(
                    "AI 校对返回（片 {Chunk}/{Chunks}）：{Content}",
                    chunk.Index + 1, chunkCount, content);
            }

            return content;
        }
        finally
        {
            gate.Release();
        }
    }

    private SemaphoreSlim ResolveGlobalGate(int maxConcurrency)
    {
        if (_globalGate is { } existing)
        {
            return existing;
        }

        lock (_gateLock)
        {
            var capacity = Math.Clamp(maxConcurrency, 1, 4);
            return _globalGate ??= new SemaphoreSlim(capacity, capacity);
        }
    }

    private async Task<ChunkOutcome> ProcessChunkAsync(
        AiChunk chunk,
        int chunkCount,
        OcrResult result,
        AiPostProcessOptions options,
        string apiKey,
        CancellationToken token)
    {
        var page = chunk.Blocks[0].PageNumber;

        try
        {
            var content = await CompleteAsync(chunk, chunkCount, options, apiKey, token).ConfigureAwait(false);

            if (!AiResponseParser.TryParse(content, out var parsed))
            {
                _logger.LogWarning("AI 响应无法解析，保留原文：片 {Chunk}/{Chunks}", chunk.Index + 1, chunkCount);
                return ChunkOutcome.Failed(Warning(PartialWarningKey, page));
            }

            return Validate(chunk, chunkCount, result, parsed, options);
        }
        catch (OperationCanceledException)
        {
            // 用户取消必须原样上抛，不能被 fail-open 吞掉（设计 §11）。
            throw;
        }
        catch (AiPostProcessException ex) when (ex.Reason == AiPostProcessError.Timeout)
        {
            _logger.LogWarning("AI 请求超时，保留原文：片 {Chunk}/{Chunks}", chunk.Index + 1, chunkCount);
            return ChunkOutcome.Failed(Warning(TimeoutWarningKey, page));
        }
        catch (AiPostProcessException ex)
        {
            // 正式日志只记文案键与状态码；响应正文/原文只出现在调试模式的 Debug 日志里。
            _logger.LogWarning(
                "AI 请求失败，保留原文：片 {Chunk}/{Chunks}，原因 {Reason}，状态 {Status}",
                chunk.Index + 1,
                chunkCount,
                ex.MessageKey,
                ex.StatusCode);
            return ChunkOutcome.Failed(Warning(PartialWarningKey, page));
        }
    }

    private ChunkOutcome Validate(
        AiChunk chunk,
        int chunkCount,
        OcrResult result,
        AiParsedResponse parsed,
        AiPostProcessOptions options)
    {
        var validation = AiPostProcessValidator.Validate(result, chunk.Blocks, parsed.Edits, options);

        // 按引用键归一，再把 notes 的不确定标记贴到同一条编辑上（Merger 只认白名单字段）。
        var byKey = new Dictionary<(int Page, int Index), AiBlockEdit>();
        foreach (var edit in validation.Accepted)
        {
            byKey[(edit.PageNumber, edit.BlockIndex)] = edit;
        }

        var decisions = new List<AiBlockDecision>(validation.Decisions);

        var known = chunk.Blocks.Select(block => (block.PageNumber, block.BlockIndex)).ToHashSet();
        foreach (var note in parsed.Notes)
        {
            var key = (note.PageNumber, note.BlockIndex);
            if (!note.Uncertain || !known.Contains(key))
            {
                continue;
            }

            if (byKey.TryGetValue(key, out var existing))
            {
                byKey[key] = existing with { Uncertain = true };
                continue;
            }

            byKey[key] = new AiBlockEdit(note.PageNumber, note.BlockIndex, Uncertain: true);
            // 只标记不确定也要补一条决策，保证「接受数」在两处日志里口径一致。
            decisions.Add(AiBlockDecision.MarkUncertain(note.PageNumber, note.BlockIndex));
        }

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            foreach (var decision in decisions)
            {
                _logger.LogDebug(
                    "AI 判定（片 {Chunk}/{Chunks}）：第 {Page} 页块 {Index} → {Outcome}（{Reason}）",
                    chunk.Index + 1, chunkCount, decision.PageNumber, decision.BlockIndex,
                    decision.Outcome, decision.Reason);
            }
        }

        return new ChunkOutcome([.. byKey.Values], decisions, null);
    }

    /// <summary>只发送块文本与引用键；不带路径、文件名或页面图片（设计 §13 隐私条款）。</summary>
    private static string BuildUserContent(AiChunk chunk)
    {
        var blocks = chunk.Blocks
            .Select(candidate => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["page"] = candidate.PageNumber,
                ["index"] = candidate.BlockIndex,
                ["type"] = TypeName(candidate.Block.Kind),
                ["text"] = candidate.Block.Text ?? string.Empty
            })
            .ToArray();

        return JsonSerializer.Serialize(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["blocks"] = blocks },
            PayloadJson);
    }

    private static string TypeName(OcrBlockKind kind) => kind switch
    {
        OcrBlockKind.Title => "title",
        OcrBlockKind.List => "list",
        OcrBlockKind.Table => "table",
        OcrBlockKind.KeyValue => "keyvalue",
        _ => "text"
    };

    /// <summary>
    /// 调试模式的逐块改写明细：只列真正发生变化的块（原文 → 新文），
    /// 用来解释「哪些块被 AI 改了、改成了什么」。
    /// </summary>
    private void LogAppliedEdits(OcrResult before, OcrResult after, IReadOnlyList<AiBlockEdit> edits)
    {
        if (!_logger.IsEnabled(LogLevel.Debug) || edits.Count == 0)
        {
            return;
        }

        var originals = IndexBlocks(before);
        var updated = IndexBlocks(after);
        foreach (var edit in edits)
        {
            var key = (edit.PageNumber, edit.BlockIndex);
            var oldText = originals.GetValueOrDefault(key)?.Text;
            var newText = updated.GetValueOrDefault(key)?.Text;
            if (string.Equals(oldText, newText, StringComparison.Ordinal))
            {
                continue;
            }

            _logger.LogDebug(
                "AI 改写：第 {Page} 页块 {Index}\n原文：{Before}\n新文：{After}",
                edit.PageNumber, edit.BlockIndex, oldText, newText);
        }
    }

    private static Dictionary<(int Page, int Index), OcrBlock> IndexBlocks(OcrResult result)
    {
        var index = new Dictionary<(int Page, int Index), OcrBlock>();
        foreach (var page in result.Pages)
        {
            for (var i = 0; i < page.Blocks.Count; i++)
            {
                index[(page.PageNumber, i)] = page.Blocks[i];
            }
        }

        return index;
    }

    private static OcrWarning Warning(string messageKey, int pageNumber) =>
        new(OcrWarningLevel.Warning, messageKey, messageKey, pageNumber);

    private sealed record ChunkOutcome(
        IReadOnlyList<AiBlockEdit> Edits,
        IReadOnlyList<AiBlockDecision> Decisions,
        OcrWarning? Warning)
    {
        public static ChunkOutcome Failed(OcrWarning warning) => new([], [], warning);
    }
}
