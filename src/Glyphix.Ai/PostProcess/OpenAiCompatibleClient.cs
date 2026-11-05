using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Glyphix.Core.Domain;
using Microsoft.Extensions.Logging;

namespace Glyphix.Ai.PostProcess;

/// <summary>
/// OpenAI 兼容的对话补全客户端（设计 §7）：<c>POST {BaseUrl}/chat/completions</c>。
/// 代理复用 <see cref="HttpClientFactory"/>（与清单/下载同一套代理配置），只发文本、不发图片。
/// </summary>
public sealed class OpenAiCompatibleClient : IAiChatClient
{
    /// <summary>响应体上限：超出视为异常（防止误把整页 HTML 当 JSON 读进内存）。</summary>
    private const int MaxResponseChars = 2 * 1024 * 1024;

    private const string DefaultBaseUrl = "https://api.openai.com/v1";

    private readonly IProxyEndpointProvider _proxy;
    private readonly ILogger<OpenAiCompatibleClient> _logger;
    private readonly Func<ProxyEndpoint?, TimeSpan, HttpClient> _httpFactory;

    public OpenAiCompatibleClient(IProxyEndpointProvider proxy, ILogger<OpenAiCompatibleClient> logger)
        : this(proxy, logger, static (endpoint, timeout) => HttpClientFactory.Create(endpoint, timeout))
    {
    }

    /// <summary>测试注入点：默认走 <see cref="HttpClientFactory"/>（按代理缓存 handler）。</summary>
    internal OpenAiCompatibleClient(
        IProxyEndpointProvider proxy,
        ILogger<OpenAiCompatibleClient> logger,
        Func<ProxyEndpoint?, TimeSpan, HttpClient> httpFactory)
    {
        _proxy = proxy;
        _logger = logger;
        _httpFactory = httpFactory;
    }

    public async Task<string> CompleteAsync(string apiKey, AiChatRequest request, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ArgumentNullException.ThrowIfNull(request);

        var endpoint = BuildEndpoint(request.BaseUrl);
        var proxy = await _proxy.ResolveAsync(token).ConfigureAwait(false);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(request.TimeoutSeconds, 5, 600));

        using var http = _httpFactory(proxy, timeout);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        try
        {
            try
            {
                return await SendAsync(http, endpoint, request, jsonMode: true, token).ConfigureAwait(false);
            }
            catch (AiPostProcessException ex) when (ex.Reason == AiPostProcessError.UnsupportedResponseFormat)
            {
                // 部分兼容端点不支持 response_format：去掉该字段重试一次。
                _logger.LogInformation("端点不支持 response_format，改为从文本中提取 JSON");
                return await SendAsync(http, endpoint, request, jsonMode: false, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new AiPostProcessException("AiPostProcess.Error.Timeout", AiPostProcessError.Timeout);
        }
        catch (HttpRequestException ex)
        {
            throw new AiPostProcessException(
                "AiPostProcess.Error.Network", AiPostProcessError.Network, null, ex.Message);
        }
    }

    private async Task<string> SendAsync(
        HttpClient http,
        Uri endpoint,
        AiChatRequest request,
        bool jsonMode,
        CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var message = BuildRequest(endpoint, request, jsonMode);
            using var response = await http.SendAsync(message, token).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                return await ReadContentAsync(response, token).ConfigureAwait(false);
            }

            var status = (int)response.StatusCode;
            var body = await ReadBodyAsync(response, token).ConfigureAwait(false);

            if (status == 400 && jsonMode && body.Contains("response_format", StringComparison.OrdinalIgnoreCase))
            {
                throw new AiPostProcessException(
                    "AiPostProcess.Error.UnsupportedResponseFormat",
                    AiPostProcessError.UnsupportedResponseFormat,
                    status,
                    body);
            }

            // 限流与服务端错误重试一次；401/404 之类重试没有意义。
            if (attempt == 0 && (status == 429 || status >= 500) && request.RetryDelay > TimeSpan.Zero)
            {
                _logger.LogWarning("AI 请求失败 {Status}，{Delay} 后重试一次", status, request.RetryDelay);
                await Task.Delay(request.RetryDelay, token).ConfigureAwait(false);
                continue;
            }

            throw MapError(status, body);
        }
    }

    private static HttpRequestMessage BuildRequest(Uri endpoint, AiChatRequest request, bool jsonMode)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["model"] = request.Model,
            ["temperature"] = 0,
            ["messages"] = new object[]
            {
                new Dictionary<string, object?> { ["role"] = "system", ["content"] = request.SystemPrompt },
                new Dictionary<string, object?> { ["role"] = "user", ["content"] = request.UserContent }
            }
        };

        if (jsonMode)
        {
            payload["response_format"] = new Dictionary<string, object?> { ["type"] = "json_object" };
        }

        var json = JsonSerializer.Serialize(payload);
        return new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    private static async Task<string> ReadContentAsync(HttpResponseMessage response, CancellationToken token)
    {
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (body.Length > MaxResponseChars)
        {
            throw InvalidResponse("响应体超过上限");
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                throw InvalidResponse("缺少 choices");
            }

            var message = choices[0];
            var content = message.TryGetProperty("message", out var messageElement)
                          && messageElement.TryGetProperty("content", out var contentElement)
                          && contentElement.ValueKind == JsonValueKind.String
                ? contentElement.GetString()
                : null;

            return string.IsNullOrWhiteSpace(content) ? throw InvalidResponse("content 为空") : content;
        }
        catch (JsonException ex)
        {
            throw InvalidResponse(ex.Message);
        }
    }

    private static async Task<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken token)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            return body.Length > 500 ? body[..500] : body;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or ObjectDisposedException)
        {
            return string.Empty;
        }
    }

    private static AiPostProcessException InvalidResponse(string detail) =>
        new("AiPostProcess.Error.InvalidResponse", AiPostProcessError.InvalidResponse, null, detail);

    private static AiPostProcessException MapError(int status, string body) => status switch
    {
        401 or 403 => new AiPostProcessException("AiPostProcess.Error.Auth", AiPostProcessError.Auth, status, body),
        404 => new AiPostProcessException(
            "AiPostProcess.Error.ModelNotFound", AiPostProcessError.ModelNotFound, status, body),
        429 => new AiPostProcessException(
            "AiPostProcess.Error.RateLimited", AiPostProcessError.RateLimited, status, body),
        >= 500 => new AiPostProcessException("AiPostProcess.Error.Server", AiPostProcessError.Server, status, body),
        _ => new AiPostProcessException(
            "AiPostProcess.Error.InvalidRequest", AiPostProcessError.InvalidRequest, status, body)
    };

    private static Uri BuildEndpoint(string baseUrl)
    {
        var root = string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(root + "/chat/completions", UriKind.Absolute, out var endpoint))
        {
            throw new AiPostProcessException(
                "AiPostProcess.Error.InvalidRequest", AiPostProcessError.InvalidRequest, null, "BaseUrl 不是合法地址");
        }

        return endpoint;
    }
}
