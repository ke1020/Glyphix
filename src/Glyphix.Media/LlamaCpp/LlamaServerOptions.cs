using System.Text.Json;

namespace Glyphix.Media.LlamaCpp;

/// <summary>
/// llama-server 运行参数（GGUF 多模态引擎共用）。
/// 模型包目录下可放 <c>{引擎}.meta.json</c> 覆盖，缺省值由各引擎传入 defaults 决定。
/// </summary>
public sealed record LlamaServerOptions
{
    /// <summary>llama-server 可执行文件路径；相对路径按模型目录解析，留空则自动探测。</summary>
    public string? LlamaServerPath { get; init; }

    /// <summary>对外模型名（<c>--alias</c>），必须与请求里的 <c>model</c> 字段一致。</summary>
    public string Alias { get; init; } = "local";

    /// <summary>启用 <c>--jinja</c>（使用 GGUF 内嵌的官方聊天模板），多模态模型通常需要。</summary>
    public bool EnableJinja { get; init; }

    /// <summary>传 <c>--reasoning off</c> 关闭思考输出，OCR 任务更稳定。</summary>
    public bool DisableReasoning { get; init; }

    /// <summary>上下文长度；视觉 token 占比高，低于 4096 容易截断长表格。</summary>
    public int ContextSize { get; init; } = 8192;

    /// <summary>GPU 卸载层数，0 表示纯 CPU。</summary>
    public int GpuLayers { get; init; }

    /// <summary>生成线程数，0 表示交给 llama.cpp 自行决定。</summary>
    public int Threads { get; init; }

    /// <summary>送入模型前的图像像素上限（宽 × 高）。</summary>
    public int MaxImagePixels { get; init; } = 1_003_520;

    /// <summary>模型加载超时（秒）。</summary>
    public int StartupTimeoutSeconds { get; init; } = 180;

    /// <summary>单次识别超时（秒）。</summary>
    public int RequestTimeoutSeconds { get; init; } = 600;

    /// <summary>单次输出 token 上限。</summary>
    public int MaxTokens { get; init; } = 4096;

    /// <summary>默认提示词，各引擎在 defaults 中给出。</summary>
    public string Prompt { get; init; } = "OCR:";

    /// <summary>追加给 llama-server 的额外参数（如 <c>--no-warmup</c>）。</summary>
    public string[] ExtraArgs { get; init; } = [];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// 读取模型目录下可选的 <paramref name="fileName"/>；缺失或损坏时返回 <paramref name="defaults"/>。
    /// 未在文件中出现的字段一律沿用 defaults，避免不同引擎的提示词/别名互相污染。
    /// </summary>
    public static LlamaServerOptions Load(string modelDirectory, string fileName, LlamaServerOptions defaults)
    {
        ArgumentNullException.ThrowIfNull(defaults);

        var path = Path.Combine(modelDirectory, fileName);
        if (!File.Exists(path))
        {
            return defaults;
        }

        try
        {
            var dto = JsonSerializer.Deserialize<OptionsDto>(File.ReadAllText(path), JsonOptions);
            if (dto is null)
            {
                return defaults;
            }

            return new LlamaServerOptions
            {
                LlamaServerPath = dto.LlamaServerPath ?? defaults.LlamaServerPath,
                Alias = string.IsNullOrWhiteSpace(dto.Alias) ? defaults.Alias : dto.Alias.Trim(),
                EnableJinja = dto.EnableJinja ?? defaults.EnableJinja,
                DisableReasoning = dto.DisableReasoning ?? defaults.DisableReasoning,
                ContextSize = Math.Clamp(dto.ContextSize ?? defaults.ContextSize, 2048, 131072),
                GpuLayers = Math.Clamp(dto.GpuLayers ?? defaults.GpuLayers, 0, 1024),
                Threads = Math.Clamp(dto.Threads ?? defaults.Threads, 0, 256),
                MaxImagePixels = Math.Clamp(dto.MaxImagePixels ?? defaults.MaxImagePixels, 65_536, 16_777_216),
                StartupTimeoutSeconds = Math.Clamp(dto.StartupTimeoutSeconds ?? defaults.StartupTimeoutSeconds, 10, 1800),
                RequestTimeoutSeconds = Math.Clamp(dto.RequestTimeoutSeconds ?? defaults.RequestTimeoutSeconds, 10, 3600),
                MaxTokens = Math.Clamp(dto.MaxTokens ?? defaults.MaxTokens, 64, 32768),
                Prompt = string.IsNullOrWhiteSpace(dto.Prompt) ? defaults.Prompt : dto.Prompt.Trim(),
                ExtraArgs = dto.ExtraArgs is { Length: > 0 }
                    ? [.. dto.ExtraArgs.Where(arg => !string.IsNullOrWhiteSpace(arg))]
                    : defaults.ExtraArgs
            };
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return defaults;
        }
    }

    private sealed class OptionsDto
    {
        public string? LlamaServerPath { get; set; }
        public string? Alias { get; set; }
        public bool? EnableJinja { get; set; }
        public bool? DisableReasoning { get; set; }
        public int? ContextSize { get; set; }
        public int? GpuLayers { get; set; }
        public int? Threads { get; set; }
        public int? MaxImagePixels { get; set; }
        public int? StartupTimeoutSeconds { get; set; }
        public int? RequestTimeoutSeconds { get; set; }
        public int? MaxTokens { get; set; }
        public string? Prompt { get; set; }
        public string[]? ExtraArgs { get; set; }
    }
}
