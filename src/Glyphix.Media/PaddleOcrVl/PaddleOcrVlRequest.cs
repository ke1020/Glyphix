using Glyphix.Media.LlamaCpp;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// 单次 chat completions 请求参数：模型级选项来自 <see cref="LlamaServerOptions"/>，
/// 提示词与采样参数可被批次级（任务队列「推理参数」）覆盖。
/// </summary>
public sealed record PaddleOcrVlRequest
{
    /// <summary>对外模型名，必须与 llama-server 启动时的 <c>--alias</c> 一致。</summary>
    public required string Model { get; init; }

    public string Prompt { get; init; } = "OCR:";

    public int MaxTokens { get; init; } = 4096;

    public double Temperature { get; init; }

    public double TopP { get; init; } = 1.0;

    /// <summary><c>top_k</c>；1 表示只取最高概率候选（贪心），0 表示不限制。</summary>
    public int TopK { get; init; }

    public double RepeatPenalty { get; init; } = 1.0;

    /// <summary><c>seed</c>；-1 表示由服务端随机播种。</summary>
    public int Seed { get; init; } = -1;

    /// <summary><c>text</c> / <c>json_object</c>；null 表示不发送 <c>response_format</c>。</summary>
    public string? ResponseFormat { get; init; }

    public static PaddleOcrVlRequest FromOptions(LlamaServerOptions options, string? prompt)
    {
        ArgumentNullException.ThrowIfNull(options);

        return new PaddleOcrVlRequest
        {
            Model = options.Alias,
            Prompt = string.IsNullOrWhiteSpace(prompt) ? options.Prompt : prompt,
            MaxTokens = options.MaxTokens,
            Temperature = options.Temperature,
            TopP = options.TopP,
            TopK = options.TopK,
            RepeatPenalty = options.RepeatPenalty,
            Seed = options.Seed,
            ResponseFormat = options.ResponseFormat
        };
    }

    /// <summary>
    /// 应用批次/任务级推理参数覆盖。键名：<c>prompt</c>、<c>temperature</c>、<c>topP</c>、<c>topK</c>、
    /// <c>repeatPenalty</c>、<c>seed</c>、<c>maxTokens</c>；取值非法或留空时沿用原值。
    /// </summary>
    public PaddleOcrVlRequest ApplyOverrides(IReadOnlyDictionary<string, string>? options)
    {
        if (options is null || options.Count == 0)
        {
            return this;
        }

        return this with
        {
            Prompt = ReadText(options, "prompt", Prompt),
            Temperature = ReadDouble(options, "temperature", Temperature, 0, 2),
            TopP = ReadDouble(options, "topP", TopP, 0.0001, 1),
            TopK = (int)ReadDouble(options, "topK", TopK, 0, 1024),
            RepeatPenalty = ReadDouble(options, "repeatPenalty", RepeatPenalty, 0.5, 2),
            Seed = (int)ReadDouble(options, "seed", Seed, -1, int.MaxValue),
            MaxTokens = (int)ReadDouble(options, "maxTokens", MaxTokens, 64, 32768)
        };
    }

    private static string ReadText(IReadOnlyDictionary<string, string> options, string key, string fallback) =>
        options.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : fallback;

    private static double ReadDouble(
        IReadOnlyDictionary<string, string> options,
        string key,
        double fallback,
        double min,
        double max)
    {
        if (!options.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        if (!double.TryParse(
                value.Trim(),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsed)
            || !double.IsFinite(parsed))
        {
            return fallback;
        }

        return Math.Clamp(parsed, min, max);
    }
}
