using System.Text;
using System.Text.Json;
using Glyphix.Core.Contracts;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// llama-server 的 OpenAI 兼容接口调用（<c>/v1/chat/completions</c>）：
/// 文本指令 + <c>image_url</c> data URI 组成单条多模态消息，取回 Markdown 文本。
/// </summary>
internal static class PaddleOcrVlClient
{
    private const int ErrorDetailLimit = 400;

    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static async Task<string> RecognizeAsync(
        Uri baseAddress,
        byte[] png,
        string prompt,
        string modelName,
        int maxTokens,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        ArgumentNullException.ThrowIfNull(png);

        var dataUri = string.Concat("data:image/png;base64,", Convert.ToBase64String(png));
        var payload = JsonSerializer.Serialize(new
        {
            model = modelName,
            temperature = 0,
            max_tokens = maxTokens,
            stream = false,
            messages = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = string.IsNullOrWhiteSpace(prompt) ? "OCR:" : prompt },
                        new { type = "image_url", image_url = new { url = dataUri } }
                    }
                }
            }
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseAddress, "v1/chat/completions"))
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        using var response = await Http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new OcrEngineException("Engine.Error.Inference", "OCR_5001", Truncate(body));
        }

        return ExtractContent(body);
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

    private static string Truncate(string value) =>
        value.Length <= ErrorDetailLimit ? value : value[..ErrorDetailLimit];
}
