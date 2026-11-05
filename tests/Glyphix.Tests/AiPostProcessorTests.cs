using Glyphix.Ai.PostProcess;
using Glyphix.Core.Domain;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 编排（设计 §14「编排」）：关闭时零调用；接受/拒绝写回正确；解析失败与请求失败 fail-open；
/// 取消原样上抛；notes 只置 <c>Uncertain</c>；进度走 <see cref="OcrStage.Postprocess"/>。
/// </summary>
public sealed class AiPostProcessorTests
{
    private const string ParagraphText = "本 合 同 自 双 方 签 字 之 日 起\n生 效 。";
    private const string ParagraphMerged = "本合同自双方签字之日起生效。";

    private static AiPostProcessOptions Options() => new()
    {
        Enabled = true,
        Model = "test-model",
        MaxConcurrency = 1
    };

    private static OcrResult Result(params OcrBlock[] blocks) => new(
        "task",
        "engine",
        "1.0",
        "zh",
        [new OcrPage(1, 1000, 1400, blocks)],
        TimeSpan.FromSeconds(1),
        0.9,
        []);

    private static OcrBlock TextBlock(string text, OcrBlockKind kind = OcrBlockKind.Text) =>
        new(text, 10, 20, 300, 40, 0.9, kind);

    private static AiPostProcessor CreateProcessor(
        IAiChatClient chat,
        IAiApiKeyProvider? keyProvider = null,
        CapturingLogger? logger = null) =>
        new(chat, keyProvider ?? new FakeKeyProvider("test-key"), logger ?? new CapturingLogger());

    private static RecordingProgress<OcrProgress> Progress() => new();

    [Fact]
    public async Task Disabled_ShortCircuitsWithoutCalls()
    {
        var result = Result(TextBlock(ParagraphText));
        var chat = new FakeChatClient(_ => throw new InvalidOperationException("关闭时不得发起请求。"));

        var outcome = await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(result, Options() with { Enabled = false }),
            Progress(),
            CancellationToken.None);

        Assert.Equal(0, chat.Calls);
        Assert.Same(result, outcome.Result);
        Assert.Empty(outcome.Decisions);
        Assert.Empty(outcome.Warnings);
    }

    [Fact]
    public async Task MissingModel_ShortCircuitsWithoutCalls()
    {
        var chat = new FakeChatClient(_ => throw new InvalidOperationException("未配置模型时不得发起请求。"));

        var outcome = await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(Result(TextBlock(ParagraphText)), Options() with { Model = " " }),
            Progress(),
            CancellationToken.None);

        Assert.Equal(0, chat.Calls);
        Assert.Empty(outcome.Warnings);
    }

    [Fact]
    public async Task NoCandidate_ShortCircuitsWithoutCalls()
    {
        var chat = new FakeChatClient(_ => throw new InvalidOperationException("没有候选块时不得发起请求。"));
        var humanOnly = TextBlock(ParagraphText) with { Source = OcrBlockSource.Human };

        var outcome = await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(Result(humanOnly), Options()),
            Progress(),
            CancellationToken.None);

        Assert.Equal(0, chat.Calls);
        Assert.Empty(outcome.Warnings);
    }

    [Fact]
    public async Task AcceptedEdit_MergesTextAndMarksAiSource()
    {
        var result = Result(TextBlock(ParagraphText), TextBlock("未修改的段落"));
        var chat = new FakeChatClient(request =>
        {
            Assert.Contains("生 效", request.UserContent, StringComparison.Ordinal);
            Assert.Contains("只做格式整理", request.SystemPrompt, StringComparison.Ordinal);
            Assert.Equal("test-model", request.Model);
            return $$"""{"blocks":[{"page":1,"index":0,"text":"{{ParagraphMerged}}"}],"notes":[]}""";
        });

        var outcome = await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(result, Options()),
            Progress(),
            CancellationToken.None);

        Assert.Equal(1, chat.Calls);
        Assert.Empty(outcome.Warnings);

        var blocks = outcome.Result.Pages[0].Blocks;
        Assert.Equal(ParagraphMerged, blocks[0].Text);
        Assert.Equal(OcrBlockSource.Ai, blocks[0].Source);
        Assert.Equal("未修改的段落", blocks[1].Text);
        Assert.Equal(OcrBlockSource.Ocr, blocks[1].Source);

        var decision = Assert.Single(outcome.Decisions);
        Assert.Equal(AiBlockOutcome.Accepted, decision.Outcome);
        Assert.Equal((1, 0), (decision.PageNumber, decision.BlockIndex));
    }

    [Fact]
    public async Task PreserveOriginal_KeepsPreAiTextOnBlock()
    {
        var result = Result(TextBlock(ParagraphText));
        var chat = new FakeChatClient(_ =>
            $$"""{"blocks":[{"page":1,"index":0,"text":"{{ParagraphMerged}}"}]}""");

        var outcome = await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(result, Options()),
            Progress(),
            CancellationToken.None);

        var block = outcome.Result.Pages[0].Blocks[0];
        Assert.Equal(ParagraphMerged, block.Text);
        Assert.Equal(ParagraphText, block.OriginalText);
    }

    [Fact]
    public async Task PreserveOriginalDisabled_DoesNotKeepPreAiText()
    {
        var result = Result(TextBlock(ParagraphText));
        var chat = new FakeChatClient(_ =>
            $$"""{"blocks":[{"page":1,"index":0,"text":"{{ParagraphMerged}}"}]}""");

        var outcome = await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(result, Options() with { PreserveOriginal = false }),
            Progress(),
            CancellationToken.None);

        Assert.Equal(ParagraphMerged, outcome.Result.Pages[0].Blocks[0].Text);
        Assert.Null(outcome.Result.Pages[0].Blocks[0].OriginalText);
    }

    [Fact]
    public async Task GlobalConcurrency_IsCappedAcrossDocuments()
    {
        var current = 0;
        var peak = 0;
        var chat = new AsyncFakeChatClient(async _ =>
        {
            var now = Interlocked.Increment(ref current);
            Interlocked.Exchange(ref peak, Math.Max(peak, now));
            try
            {
                await Task.Delay(20);
                return """{"blocks":[]}""";
            }
            finally
            {
                Interlocked.Decrement(ref current);
            }
        });

        // 单例语义：所有文档共用同一处理器实例，才可能触发跨文档配额。
        var processor = CreateProcessor(chat);
        var options = Options() with { MaxBlocksPerChunk = 1 };
        var result = Result(TextBlock(ParagraphText), TextBlock("第二段"));

        await Task.WhenAll(
            processor.ProcessAsync(new AiPostProcessRequest(result, options), Progress(), CancellationToken.None),
            processor.ProcessAsync(new AiPostProcessRequest(result, options), Progress(), CancellationToken.None));

        Assert.Equal(4, chat.Calls);
        Assert.Equal(1, peak);
    }

    [Fact]
    public async Task NumberRewrite_IsRejectedAndOriginalKept()
    {
        var result = Result(TextBlock("合计 1000 元"));
        var chat = new FakeChatClient(_ => """{"blocks":[{"page":1,"index":0,"text":"合计 1,000 元"}]}""");

        var outcome = await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(result, Options()),
            Progress(),
            CancellationToken.None);

        var decision = Assert.Single(outcome.Decisions);
        Assert.Equal(AiBlockOutcome.Rejected, decision.Outcome);
        Assert.Equal(nameof(AiRejectReason.NumberMismatch), decision.Reason);

        var block = outcome.Result.Pages[0].Blocks[0];
        Assert.Equal("合计 1000 元", block.Text);
        Assert.Equal(OcrBlockSource.Ocr, block.Source);
    }

    [Fact]
    public async Task UnknownBlock_IsRejectedWithoutAffectingOthers()
    {
        var result = Result(TextBlock(ParagraphText));
        var chat = new FakeChatClient(_ =>
            $$"""{"blocks":[{"page":1,"index":99,"text":"{{ParagraphMerged}}"},{"page":1,"index":0,"text":"{{ParagraphMerged}}"}]}""");

        var outcome = await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(result, Options()),
            Progress(),
            CancellationToken.None);

        Assert.Contains(outcome.Decisions, decision =>
            decision.Outcome == AiBlockOutcome.Rejected && decision.Reason == nameof(AiRejectReason.UnknownBlock));
        Assert.Contains(outcome.Decisions, decision => decision.Outcome == AiBlockOutcome.Accepted);
        Assert.Equal(ParagraphMerged, outcome.Result.Pages[0].Blocks[0].Text);
    }

    [Fact]
    public async Task FencedJson_IsParsed()
    {
        var result = Result(TextBlock(ParagraphText));
        var chat = new FakeChatClient(_ =>
            $$"""
            ```json
            {"blocks":[{"page":1,"index":0,"text":"{{ParagraphMerged}}"}]}
            ```
            """);

        var outcome = await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(result, Options()),
            Progress(),
            CancellationToken.None);

        Assert.Equal(ParagraphMerged, outcome.Result.Pages[0].Blocks[0].Text);
    }

    [Fact]
    public async Task UnparsableResponse_FailsOpenWithPartialWarning()
    {
        var result = Result(TextBlock(ParagraphText));
        var chat = new FakeChatClient(_ => "抱歉，我无法处理这段内容。");

        var outcome = await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(result, Options()),
            Progress(),
            CancellationToken.None);

        Assert.Same(result, outcome.Result);
        var warning = Assert.Single(outcome.Warnings);
        Assert.Equal("AiPostProcess.Warning.Partial", warning.MessageKey);
        Assert.Equal(OcrWarningLevel.Warning, warning.Level);
        Assert.Equal(1, warning.PageNumber);
    }

    [Fact]
    public async Task Timeout_ProducesTimeoutWarningAndKeepsText()
    {
        var result = Result(TextBlock(ParagraphText));
        var chat = new FakeChatClient(_ =>
            throw new AiPostProcessException("AiPostProcess.Error.Timeout", AiPostProcessError.Timeout));

        var outcome = await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(result, Options()),
            Progress(),
            CancellationToken.None);

        Assert.Same(result, outcome.Result);
        Assert.Equal("AiPostProcess.Warning.Timeout", Assert.Single(outcome.Warnings).MessageKey);
    }

    [Fact]
    public async Task RequestFailure_LogsKeyOnlyNotText()
    {
        var result = Result(TextBlock(ParagraphText));
        var logger = new CapturingLogger();
        var chat = new FakeChatClient(_ => throw new AiPostProcessException(
            "AiPostProcess.Error.Auth", AiPostProcessError.Auth, 401, detail: ParagraphText));

        var outcome = await CreateProcessor(chat, logger: logger).ProcessAsync(
            new AiPostProcessRequest(result, Options()),
            Progress(),
            CancellationToken.None);

        Assert.Equal("AiPostProcess.Warning.Partial", Assert.Single(outcome.Warnings).MessageKey);
        Assert.Contains(logger.Messages, message => message.Contains("AiPostProcess.Error.Auth", StringComparison.Ordinal));

        // 正式日志（Information 及以上）不得出现原文；原文只允许出现在调试模式的 Debug 日志里。
        Assert.DoesNotContain(
            logger.Entries.Where(entry => entry.Level >= LogLevel.Information),
            entry => entry.Message.Contains(ParagraphText, StringComparison.Ordinal));
    }

    [Fact]
    public async Task DebugLogs_ContainRequestPayloadResponseAndEdits()
    {
        var result = Result(TextBlock(ParagraphText));
        var logger = new CapturingLogger();
        var chat = new FakeChatClient(_ =>
            $$"""{"blocks":[{"page":1,"index":0,"text":"{{ParagraphMerged}}"}]}""");

        await CreateProcessor(chat, logger: logger).ProcessAsync(
            new AiPostProcessRequest(result, Options()),
            Progress(),
            CancellationToken.None);

        var debug = logger.Entries
            .Where(entry => entry.Level == LogLevel.Debug)
            .Select(entry => entry.Message)
            .ToArray();

        // 发给模型的原文、模型返回的原文、逐块判定与改写前后都要可追溯。
        Assert.Contains(debug, message => message.Contains("AI 校对请求", StringComparison.Ordinal)
                                          && message.Contains("本 合 同", StringComparison.Ordinal));
        Assert.Contains(debug, message => message.Contains("AI 校对返回", StringComparison.Ordinal)
                                          && message.Contains(ParagraphMerged, StringComparison.Ordinal));
        Assert.Contains(debug, message => message.Contains("AI 判定", StringComparison.Ordinal)
                                          && message.Contains("Accepted", StringComparison.Ordinal));
        Assert.Contains(debug, message => message.Contains("AI 改写", StringComparison.Ordinal)
                                          && message.Contains(ParagraphMerged, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        var chat = new FakeChatClient(_ => throw new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() => CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(Result(TextBlock(ParagraphText)), Options()),
            Progress(),
            CancellationToken.None));
    }

    [Fact]
    public async Task MissingApiKey_ThrowsCategorizedException()
    {
        var chat = new FakeChatClient(_ => throw new InvalidOperationException("没有密钥时不得发起请求。"));

        var exception = await Assert.ThrowsAsync<AiPostProcessException>(() => CreateProcessor(
                chat,
                new FakeKeyProvider(null))
            .ProcessAsync(
                new AiPostProcessRequest(Result(TextBlock(ParagraphText)), Options()),
                Progress(),
                CancellationToken.None));

        Assert.Equal("AiPostProcess.Error.NotConfigured", exception.MessageKey);
        Assert.Equal(0, chat.Calls);
    }

    [Fact]
    public async Task Note_MarksUncertainAndKeepsAiText()
    {
        var result = Result(TextBlock(ParagraphText));
        var chat = new FakeChatClient(_ =>
            $$"""{"blocks":[{"page":1,"index":0,"text":"{{ParagraphMerged}}"}],"notes":[{"page":1,"index":0,"uncertain":true,"reason":"handwriting"}]}""");

        var outcome = await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(result, Options()),
            Progress(),
            CancellationToken.None);

        var block = outcome.Result.Pages[0].Blocks[0];
        Assert.Equal(ParagraphMerged, block.Text);
        Assert.True(block.Uncertain);
        Assert.Equal(OcrBlockSource.Ai, block.Source);

        // notes 与同块编辑合并，只应有一条决策（不会重复计数）。
        Assert.Equal("Accepted", Assert.Single(outcome.Decisions).Reason);
    }

    [Fact]
    public async Task NoteOnlyBlock_IsCountedAsUncertainDecision()
    {
        var result = Result(TextBlock(ParagraphText));
        var chat = new FakeChatClient(_ =>
            """{"blocks":[],"notes":[{"page":1,"index":0,"uncertain":true,"reason":"handwriting"}]}""");

        var outcome = await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(result, Options()),
            Progress(),
            CancellationToken.None);

        var block = outcome.Result.Pages[0].Blocks[0];
        Assert.Equal(ParagraphText, block.Text);
        Assert.True(block.Uncertain);
        Assert.Null(block.OriginalText);

        // 只标记不确定也算一条写回决策：任务日志的「接受数」才和编排日志一致。
        var decision = Assert.Single(outcome.Decisions);
        Assert.Equal(AiBlockOutcome.Accepted, decision.Outcome);
        Assert.Equal("UncertainOnly", decision.Reason);
    }

    [Fact]
    public async Task Progress_RunsFromStartToCompleteOnPostprocessStage()
    {
        var chat = new FakeChatClient(_ => """{"blocks":[]}""");
        var progress = Progress();

        await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(Result(TextBlock(ParagraphText)), Options()),
            progress,
            CancellationToken.None);

        Assert.All(progress.Items, value => Assert.Equal(OcrStage.Postprocess, value.Stage));
        Assert.Equal(0.05, progress.Items[0].Progress, 3);
        Assert.Equal(1.0, progress.Items[^1].Progress, 3);
        Assert.True(progress.Items.Select(value => value.Progress).SequenceEqual(
            progress.Items.Select(value => value.Progress).OrderBy(value => value)));
    }

    [Fact]
    public async Task RequestPayload_ContainsOnlyBlockTextAndKeys()
    {
        var result = Result(TextBlock(ParagraphText));
        var chat = new FakeChatClient(_ => """{"blocks":[]}""");

        await CreateProcessor(chat).ProcessAsync(
            new AiPostProcessRequest(result, Options()),
            Progress(),
            CancellationToken.None);

        var request = Assert.Single(chat.Requests);
        Assert.Contains("\"page\":1", request.UserContent, StringComparison.Ordinal);
        Assert.Contains("\"index\":0", request.UserContent, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"text\"", request.UserContent, StringComparison.Ordinal);
        // 隐私（设计 §13）：请求体不带任务 id / 路径。
        Assert.DoesNotContain("SourcePath", request.UserContent, StringComparison.Ordinal);
        Assert.DoesNotContain("task", request.UserContent, StringComparison.Ordinal);
    }

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        public List<T> Items { get; } = [];

        public void Report(T value) => Items.Add(value);
    }

    private sealed class CapturingLogger : ILogger<AiPostProcessor>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IEnumerable<string> Messages => Entries.Select(entry => entry.Message);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class FakeKeyProvider(string? secret) : IAiApiKeyProvider
    {
        public Task<string?> GetAsync(string secretKey, CancellationToken token) => Task.FromResult(secret);
    }

    private sealed class FakeChatClient(Func<AiChatRequest, string> handler) : IAiChatClient
    {
        public int Calls { get; private set; }

        public List<AiChatRequest> Requests { get; } = [];

        public Task<string> CompleteAsync(string apiKey, AiChatRequest request, CancellationToken token)
        {
            Calls++;
            Requests.Add(request);
            return Task.FromResult(handler(request));
        }
    }

    /// <summary>并发场景用：处理器可同时调用，计数与列表都必须线程安全。</summary>
    private sealed class AsyncFakeChatClient(Func<AiChatRequest, Task<string>> handler) : IAiChatClient
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<string> CompleteAsync(string apiKey, AiChatRequest request, CancellationToken token)
        {
            Interlocked.Increment(ref _calls);
            return handler(request);
        }
    }
}
