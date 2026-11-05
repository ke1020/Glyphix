using System.Net;
using System.Text;
using System.Text.Json;
using Glyphix.Ai;
using Glyphix.Ai.PostProcess;
using Glyphix.Core.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 协议层（设计 §7.4）：全部走假 <see cref="HttpMessageHandler"/>，不联网。
/// 覆盖正常返回、response_format 回退、错误分类、重试一次、超时与非法响应体。
/// </summary>
public sealed class OpenAiCompatibleClientTests
{
    private const string Content = """{"blocks":[]}""";

    private static AiChatRequest Request() => new()
    {
        BaseUrl = "https://example.test/v1/",
        Model = "test-model",
        SystemPrompt = "system",
        UserContent = """{"blocks":[]}""",
        TimeoutSeconds = 60,
        // 退避缩短到 1ms：RetryDelay 为 0 在客户端语义里表示「不重试」。
        RetryDelay = TimeSpan.FromMilliseconds(1)
    };

    private static OpenAiCompatibleClient CreateClient(HttpMessageHandler handler, TimeSpan? timeout = null) =>
        new(
            new FakeProxyProvider(),
            NullLogger<OpenAiCompatibleClient>.Instance,
            (_, _) => new HttpClient(handler, disposeHandler: false)
            {
                Timeout = timeout ?? TimeSpan.FromSeconds(10)
            });

    private static HttpResponseMessage ChatResponse(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":"
            + JsonSerializer.Serialize(content)
            + "}}]}",
            Encoding.UTF8,
            "application/json")
    };

    private static HttpResponseMessage Error(int status, string body) => new((HttpStatusCode)status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    [Fact]
    public async Task Success_ReturnsContentAndSendsBearerToken()
    {
        string? authorization = null;
        var handler = new ScriptedHandler((request, _) =>
        {
            authorization = request.Headers.Authorization?.ToString();
            Assert.Equal("https://example.test/v1/chat/completions", request.RequestUri!.ToString());
            return ChatResponse(Content);
        });

        var result = await CreateClient(handler).CompleteAsync("secret-key", Request(), CancellationToken.None);

        Assert.Equal(Content, result);
        Assert.Equal("Bearer secret-key", authorization);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task RequestBody_UsesJsonModeAndZeroTemperature()
    {
        var handler = new ScriptedHandler((_, _) => ChatResponse(Content));

        await CreateClient(handler).CompleteAsync("key", Request(), CancellationToken.None);

        var body = handler.Bodies[0];
        Assert.Contains("\"temperature\":0", body, StringComparison.Ordinal);
        Assert.Contains("\"response_format\"", body, StringComparison.Ordinal);
        Assert.Contains("\"model\":\"test-model\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnsupportedResponseFormat_DropsFieldAndRetriesOnce()
    {
        var handler = new ScriptedHandler((_, call) => call == 1
            ? Error(400, """{"error":{"message":"response_format is not supported"}}""")
            : ChatResponse(Content));

        var result = await CreateClient(handler).CompleteAsync("key", Request(), CancellationToken.None);

        Assert.Equal(Content, result);
        Assert.Equal(2, handler.Calls);
        Assert.Contains("\"response_format\"", handler.Bodies[0], StringComparison.Ordinal);
        Assert.DoesNotContain("\"response_format\"", handler.Bodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unauthorized_DoesNotRetry()
    {
        var handler = new ScriptedHandler((_, _) => Error(401, """{"error":"invalid key"}"""));

        var exception = await Assert.ThrowsAsync<AiPostProcessException>(
            () => CreateClient(handler).CompleteAsync("bad-key", Request(), CancellationToken.None));

        Assert.Equal(AiPostProcessError.Auth, exception.Reason);
        Assert.Equal("AiPostProcess.Error.Auth", exception.MessageKey);
        Assert.Equal(401, exception.StatusCode);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task RateLimited_RetriesOnceThenSucceeds()
    {
        var handler = new ScriptedHandler((_, call) => call == 1
            ? Error(429, """{"error":"slow down"}""")
            : ChatResponse(Content));

        var result = await CreateClient(handler).CompleteAsync("key", Request(), CancellationToken.None);

        Assert.Equal(Content, result);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task ServerError_MapsToServerAfterSingleRetry()
    {
        var handler = new ScriptedHandler((_, _) => Error(500, """{"error":"boom"}"""));

        var exception = await Assert.ThrowsAsync<AiPostProcessException>(
            () => CreateClient(handler).CompleteAsync("key", Request(), CancellationToken.None));

        Assert.Equal(AiPostProcessError.Server, exception.Reason);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task NonJsonBody_MapsToInvalidResponse()
    {
        var handler = new ScriptedHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>gateway</html>", Encoding.UTF8, "text/html")
        });

        var exception = await Assert.ThrowsAsync<AiPostProcessException>(
            () => CreateClient(handler).CompleteAsync("key", Request(), CancellationToken.None));

        Assert.Equal(AiPostProcessError.InvalidResponse, exception.Reason);
    }

    [Fact]
    public async Task EmptyContent_MapsToInvalidResponse()
    {
        var handler = new ScriptedHandler((_, _) => ChatResponse("   "));

        var exception = await Assert.ThrowsAsync<AiPostProcessException>(
            () => CreateClient(handler).CompleteAsync("key", Request(), CancellationToken.None));

        Assert.Equal(AiPostProcessError.InvalidResponse, exception.Reason);
    }

    [Fact]
    public async Task ClientTimeout_MapsToTimeout()
    {
        var handler = new DelayingHandler(TimeSpan.FromMilliseconds(500));

        var exception = await Assert.ThrowsAsync<AiPostProcessException>(() => CreateClient(
                handler,
                TimeSpan.FromMilliseconds(50))
            .CompleteAsync("key", Request(), CancellationToken.None));

        Assert.Equal(AiPostProcessError.Timeout, exception.Reason);
        Assert.Equal("AiPostProcess.Error.Timeout", exception.MessageKey);
    }

    private sealed class ScriptedHandler(Func<HttpRequestMessage, int, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            Bodies.Add(request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken));

            return responder(request, Calls);
        }
    }

    private sealed class DelayingHandler(TimeSpan delay) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(delay, cancellationToken);
            return ChatResponse(Content);
        }
    }

    private sealed class FakeProxyProvider : IProxyEndpointProvider
    {
        public Task<ProxyEndpoint?> ResolveAsync(CancellationToken token) => Task.FromResult<ProxyEndpoint?>(null);
    }
}
