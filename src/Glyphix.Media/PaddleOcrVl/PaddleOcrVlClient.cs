using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Glyphix.Core.Contracts;
using Microsoft.Extensions.Logging;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// llama-server 的 OpenAI 兼容接口调用（<c>/v1/chat/completions</c>）：
/// 文本指令 + <c>image_url</c> data URI 组成单条多模态消息，取回 Markdown 文本。
/// </summary>
internal static class PaddleOcrVlClient
{
    private const int ErrorDetailLimit = 400;

    /// <summary>写入日志的响应正文上限（字符）；超出部分截断，完整内容在 Debug 级别。</summary>
    private const int LoggedBodyLimit = 20_000;

    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// 发送识别请求。<paramref name="onProgress"/> 非空时走 SSE 流式（<c>stream: true</c>），
    /// 每收到一段增量就回调当前累计字符数，用于把「一次请求」这段进度量化出来；
    /// 为空时保持原来的整包读取（不影响其它调用方与既有单测）。
    /// </summary>
    public static async Task<string> RecognizeAsync(
        Uri baseAddress,
        byte[] png,
        PaddleOcrVlRequest request,
        CancellationToken token,
        ILogger? logger = null,
        Action<int>? onProgress = null)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        ArgumentNullException.ThrowIfNull(png);
        ArgumentNullException.ThrowIfNull(request);

        var streaming = onProgress is not null;
        var payload = BuildPayload(request, png, streaming);

        logger?.LogInformation(
            "OCR 请求 {Endpoint}：模型 {Model}，提示词 {Prompt}，temperature {Temperature}，top_p {TopP}，top_k {TopK}，repeat_penalty {RepeatPenalty}，max_tokens {MaxTokens}，图片 {ImageBytes} 字节，请求体 {PayloadBytes} 字节，流式 {Streaming}",
            baseAddress.ToString(),
            request.Model,
            Truncate(request.Prompt, 300),
            request.Temperature,
            request.TopP,
            request.TopK,
            request.RepeatPenalty,
            request.MaxTokens,
            png.Length,
            payload.Length,
            streaming);

        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(baseAddress, "v1/chat/completions"))
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        var stopwatch = Stopwatch.StartNew();
        using var response = await Http
            .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            logger?.LogWarning(
                "OCR 响应 {Endpoint}：HTTP {Status}，耗时 {Elapsed} 毫秒",
                baseAddress.ToString(),
                (int)response.StatusCode,
                stopwatch.ElapsedMilliseconds);
            logger?.LogWarning("OCR 失败响应正文：{Body}", Truncate(error, LoggedBodyLimit));
            throw new OcrEngineException("Engine.Error.Inference", "OCR_5001", Truncate(error));
        }

        var text = streaming
            ? await ReadStreamAsync(response, onProgress!, token).ConfigureAwait(false)
            : ExtractContent(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));

        stopwatch.Stop();
        logger?.LogInformation(
            "OCR 响应 {Endpoint}：HTTP {Status}，耗时 {Elapsed} 毫秒，正文 {Length} 字符",
            baseAddress.ToString(),
            (int)response.StatusCode,
            stopwatch.ElapsedMilliseconds,
            text.Length);
        logger?.LogInformation("OCR 返回内容：{Body}", Truncate(text, LoggedBodyLimit));
        logger?.LogDebug("OCR 返回原文：{Body}", text);

        return text;
    }

    /// <summary>逐行读取 SSE（<c>data: {...}</c>），拼接 <c>delta.content</c> 并回报累计字符数。</summary>
    private static async Task<string> ReadStreamAsync(
        HttpResponseMessage response,
        Action<int> onProgress,
        CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var builder = new StringBuilder();
        string? fallback = null;

        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            var data = line[5..].Trim();
            if (data.Length == 0)
            {
                continue;
            }

            if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
            {
                break;
            }

            var piece = ExtractDeltaContent(data);
            if (piece.Length > 0)
            {
                builder.Append(piece);
                onProgress(builder.Length);
                continue;
            }

            // 少数实现只在最后一条给完整 message，留作兜底
            var whole = ExtractContent(data);
            if (whole.Length > 0)
            {
                fallback = whole;
            }
        }

        return builder.Length > 0 ? builder.ToString() : fallback ?? string.Empty;
    }

    /// <summary>从一条 SSE 数据里取增量文本；没有 <c>choices[0].delta.content</c> 时返回空串。</summary>
    internal static string ExtractDeltaContent(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return string.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                return string.Empty;
            }

            var choice = choices[0];
            return choice.TryGetProperty("delta", out var delta)
                   && delta.ValueKind == JsonValueKind.Object
                   && delta.TryGetProperty("content", out var content)
                   && content.ValueKind == JsonValueKind.String
                ? content.GetString() ?? string.Empty
                : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    /// <summary>构造 chat completions 请求体（纯函数，便于单测确认采样参数与 <c>response_format</c>）。</summary>
    internal static string BuildPayload(PaddleOcrVlRequest request, byte[] png) =>
        BuildPayload(request, png, stream: false);

    internal static string BuildPayload(PaddleOcrVlRequest request, byte[] png, bool stream)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(png);

        var dataUri = string.Concat("data:image/png;base64,", Convert.ToBase64String(png));
        var payload = new Dictionary<string, object?>
        {
            ["model"] = request.Model,
            ["temperature"] = request.Temperature,
            ["top_p"] = request.TopP,
            ["repeat_penalty"] = request.RepeatPenalty,
            ["max_tokens"] = request.MaxTokens,
            ["stream"] = stream,
            ["messages"] = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = string.IsNullOrWhiteSpace(request.Prompt) ? "OCR:" : request.Prompt },
                        new { type = "image_url", image_url = new { url = dataUri } }
                    }
                }
            }
        };

        if (request.TopK > 0)
        {
            payload["top_k"] = request.TopK;
        }

        if (request.Seed >= 0)
        {
            payload["seed"] = request.Seed;
        }

        if (!string.IsNullOrWhiteSpace(request.ResponseFormat))
        {
            payload["response_format"] = new { type = request.ResponseFormat };
        }

        return JsonSerializer.Serialize(payload);
    }

    /// <summary>从 chat completions 响应中取出首个候选的文本；异常结构返回空串。</summary>
    internal static string ExtractContent(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return string.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                return string.Empty;
            }

            var choice = choices[0];
            if (choice.TryGetProperty("message", out var message)
                && message.TryGetProperty("content", out var content))
            {
                return content.ValueKind switch
                {
                    JsonValueKind.String => content.GetString() ?? string.Empty,
                    JsonValueKind.Array => JoinContentParts(content),
                    _ => string.Empty
                };
            }

            return choice.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
                ? text.GetString() ?? string.Empty
                : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static string JoinContentParts(JsonElement parts)
    {
        var builder = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.Object
                && part.TryGetProperty("text", out var text)
                && text.ValueKind == JsonValueKind.String)
            {
                builder.Append(text.GetString());
            }
        }

        return builder.ToString();
    }

    private static string Truncate(string value, int limit = ErrorDetailLimit) =>
        value.Length <= limit ? value : value[..limit] + $"…（已截断，完整长度 {value.Length} 字符）";
}
