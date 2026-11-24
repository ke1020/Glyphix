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

    /// <summary>
    /// GPU 卸载层数，<c>0</c> 表示纯 CPU。仅在 <see cref="AutoGpuLayers"/> 为 <c>false</c> 时生效。
    /// </summary>
    public int GpuLayers { get; init; }

    /// <summary>
    /// 由运行时探测决定是否启用 GPU：模型 meta 没写 <c>gpuLayers</c> 时为 <c>true</c>，
    /// 探测到可用后端就把层全量卸载；只装了 CPU 版运行时或系统驱动缺失时回落 CPU。
    /// </summary>
    public bool AutoGpuLayers { get; init; } = true;

    /// <summary>生成线程数，0 表示交给 llama.cpp 自行决定。</summary>
    public int Threads { get; init; }

    /// <summary>
    /// 送入模型前的图像像素上限（宽 × 高），对齐各模型 <c>max_pixels</c>。
    /// PaddleOCR-VL 官方默认 1_003_520（28×28×1280）。
    /// </summary>
    public int MaxImagePixels { get; init; } = 1_003_520;

    /// <summary>
    /// 送入模型前的图像像素下限（宽 × 高），对齐各模型 <c>min_pixels</c>；
    /// 0 表示不放大。PaddleOCR-VL 官方默认 112_896（28×28×144）。
    /// </summary>
    public int MinImagePixels { get; init; }

    /// <summary>模型加载超时（秒）。</summary>
    public int StartupTimeoutSeconds { get; init; } = 180;

    /// <summary>单次识别超时（秒）。</summary>
    public int RequestTimeoutSeconds { get; init; } = 600;

    /// <summary>单次输出 token 上限。</summary>
    public int MaxTokens { get; init; } = 4096;

    /// <summary>默认提示词，各引擎在 defaults 中给出。</summary>
    public string Prompt { get; init; } = "OCR:";

    /// <summary>
    /// 纯文本/标题区域的识别提示词。各模型官方写法不同：
    /// PaddleOCR-VL 用 <c>OCR:</c>，MiniCPM-OCR 用 <c>Text Recognition:</c>。
    /// </summary>
    public string TextPrompt { get; init; } = "Text Recognition:";

    /// <summary>表格区域的识别提示词（PaddleOCR-VL <c>Table Recognition:</c> / MiniCPM <c>Recognition: Table in HTML format</c>）。</summary>
    public string TablePrompt { get; init; } = "Recognition: Table in HTML format";

    /// <summary>公式区域的识别提示词（PaddleOCR-VL <c>Formula Recognition:</c> / MiniCPM <c>Recognition: LaTeX</c>）。</summary>
    public string FormulaPrompt { get; init; } = "Recognition: LaTeX";

    /// <summary>图表区域的识别提示词（PaddleOCR-VL <c>Chart Recognition:</c> / MiniCPM <c>Chart to Table:</c>）。</summary>
    public string ChartPrompt { get; init; } = "Chart to Table:";

    /// <summary>印章区域的识别提示词（PaddleOCR-VL <c>Seal Recognition:</c> / MiniCPM <c>Recognition:</c>）。</summary>
    public string SealPrompt { get; init; } = "Recognition:";

    /// <summary>图片区域的识别提示词；留空表示按普通文本处理。</summary>
    public string ImagePrompt { get; init; } = "Recognition:";

    /// <summary>请求体 <c>temperature</c>；0 为贪心解码，同一张图输出可复现。</summary>
    public double Temperature { get; init; }

    /// <summary>请求体 <c>top_p</c>；仅在 <see cref="Temperature"/> 大于 0 时生效。</summary>
    public double TopP { get; init; } = 1.0;

    /// <summary>请求体 <c>top_k</c>；1 表示只取最高概率候选（贪心），0 表示不限制。</summary>
    public int TopK { get; init; }

    /// <summary>请求体 <c>repeat_penalty</c>；大于 1 可抑制长表格、公式的重复循环。</summary>
    public double RepeatPenalty { get; init; } = 1.0;

    /// <summary>请求体 <c>seed</c>；-1 表示由 llama-server 随机播种，固定值可复现采样结果。</summary>
    public int Seed { get; init; } = -1;

    /// <summary>
    /// 请求体 <c>response_format.type</c>：<c>text</c>（默认纯文本）或 <c>json_object</c>（JSON 输出）。
    /// 留空表示不发送该字段，由 llama-server 采用默认行为。
    /// </summary>
    public string? ResponseFormat { get; init; }

    /// <summary>版面模型（PP-DocLayoutV3）的置信度阈值；低于该值的框丢弃。</summary>
    public double LayoutScoreThreshold { get; init; } = 0.5;

    /// <summary>单页最多逐区域识别多少个区域，超出则舍弃尾部（防止一页几十次请求）。</summary>
    public int MaxRegionRequests { get; init; } = 64;

    /// <summary>小于该边长（像素）的区域视为噪声，不送去识别。</summary>
    public int LayoutMinRegionPixels { get; init; } = 8;

    /// <summary>版面阶段的输出 token 预算（仅让 VLM 出框时需要）。</summary>
    public int LayoutMaxTokens { get; init; } = 2048;

    /// <summary>区域裁剪向外扩展的像素，保留周边上下文。</summary>
    public int RegionCropMargin { get; init; } = 6;

    /// <summary>送入模型前按 EXIF 方向（手机拍摄/扫描件）把图像转正。</summary>
    public bool AutoRotate { get; init; }

    /// <summary>对印章区域执行 <see cref="SealPrompt"/>；关闭则跳过印章区域。</summary>
    public bool RecognizeSeals { get; init; } = true;

    /// <summary>
    /// 对图表区域执行 <see cref="ChartPrompt"/>；关闭则按普通文本识别。
    /// 只在模型 meta 里配置，批次面板不提供开关（图表区域始终会被识别）。
    /// </summary>
    public bool RecognizeCharts { get; init; } = true;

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
                Alias = Text(dto.Alias) ?? defaults.Alias,
                EnableJinja = dto.EnableJinja ?? defaults.EnableJinja,
                DisableReasoning = dto.DisableReasoning ?? defaults.DisableReasoning,
                ContextSize = Math.Clamp(dto.ContextSize ?? defaults.ContextSize, 2048, 131072),
                GpuLayers = Math.Clamp(dto.GpuLayers ?? defaults.GpuLayers, 0, 1024),
                // 显式写了 gpuLayers 就以文件为准（哪怕写的是 0），否则交给运行时探测。
                AutoGpuLayers = dto.GpuLayers is null && defaults.AutoGpuLayers,
                Threads = Math.Clamp(dto.Threads ?? defaults.Threads, 0, 256),
                MaxImagePixels = Math.Clamp(dto.MaxImagePixels ?? defaults.MaxImagePixels, 65_536, 16_777_216),
                MinImagePixels = Math.Clamp(dto.MinImagePixels ?? defaults.MinImagePixels, 0, 16_777_216),
                StartupTimeoutSeconds = Math.Clamp(dto.StartupTimeoutSeconds ?? defaults.StartupTimeoutSeconds, 10, 1800),
                RequestTimeoutSeconds = Math.Clamp(dto.RequestTimeoutSeconds ?? defaults.RequestTimeoutSeconds, 10, 3600),
                MaxTokens = Math.Clamp(dto.MaxTokens ?? defaults.MaxTokens, 64, 32768),
                Prompt = Text(dto.Prompt) ?? defaults.Prompt,
                TextPrompt = Text(dto.TextPrompt) ?? defaults.TextPrompt,
                TablePrompt = Text(dto.TablePrompt) ?? defaults.TablePrompt,
                FormulaPrompt = Text(dto.FormulaPrompt) ?? defaults.FormulaPrompt,
                ChartPrompt = Text(dto.ChartPrompt) ?? defaults.ChartPrompt,
                SealPrompt = Text(dto.SealPrompt) ?? defaults.SealPrompt,
                ImagePrompt = Text(dto.ImagePrompt) ?? defaults.ImagePrompt,
                Temperature = Clamp(dto.Temperature, defaults.Temperature, 0, 2),
                TopP = Clamp(dto.TopP, defaults.TopP, 0.0001, 1),
                TopK = Math.Clamp(dto.TopK ?? defaults.TopK, 0, 1024),
                RepeatPenalty = Clamp(dto.RepeatPenalty, defaults.RepeatPenalty, 0.5, 2),
                Seed = Math.Clamp(dto.Seed ?? defaults.Seed, -1, int.MaxValue),
                ResponseFormat = NormalizeResponseFormat(dto.ResponseFormat) ?? defaults.ResponseFormat,
                LayoutScoreThreshold = Clamp(dto.LayoutScoreThreshold, defaults.LayoutScoreThreshold, 0.05, 0.95),
                MaxRegionRequests = Math.Clamp(dto.MaxRegionRequests ?? defaults.MaxRegionRequests, 1, 512),
                LayoutMinRegionPixels = Math.Clamp(dto.LayoutMinRegionPixels ?? defaults.LayoutMinRegionPixels, 1, 256),
                LayoutMaxTokens = Math.Clamp(dto.LayoutMaxTokens ?? defaults.LayoutMaxTokens, 256, 32768),
                RegionCropMargin = Math.Clamp(dto.RegionCropMargin ?? defaults.RegionCropMargin, 0, 64),
                AutoRotate = dto.AutoRotate ?? defaults.AutoRotate,
                RecognizeSeals = dto.RecognizeSeals ?? defaults.RecognizeSeals,
                RecognizeCharts = dto.RecognizeCharts ?? defaults.RecognizeCharts,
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

    /// <summary>空值或非有限值时沿用 <paramref name="fallback"/>，否则钳制到区间内。</summary>
    private static double Clamp(double? value, double fallback, double min, double max) =>
        value is { } v && double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

    /// <summary>去空白后的文本；空白返回 null 以沿用默认。</summary>
    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>只接受 llama-server 认识的两种取值，其余（含空）返回 null 以沿用默认。</summary>
    private static string? NormalizeResponseFormat(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "text" => "text",
            "json_object" => "json_object",
            _ => null
        };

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
        public int? MinImagePixels { get; set; }
        public int? StartupTimeoutSeconds { get; set; }
        public int? RequestTimeoutSeconds { get; set; }
        public int? MaxTokens { get; set; }
        public string? Prompt { get; set; }
        public string? TextPrompt { get; set; }
        public string? TablePrompt { get; set; }
        public string? FormulaPrompt { get; set; }
        public string? ChartPrompt { get; set; }
        public string? SealPrompt { get; set; }
        public string? ImagePrompt { get; set; }
        public double? Temperature { get; set; }
        public double? TopP { get; set; }
        public int? TopK { get; set; }
        public double? RepeatPenalty { get; set; }
        public int? Seed { get; set; }
        public string? ResponseFormat { get; set; }
        public double? LayoutScoreThreshold { get; set; }
        public int? MaxRegionRequests { get; set; }
        public int? LayoutMinRegionPixels { get; set; }
        public int? LayoutMaxTokens { get; set; }
        public int? RegionCropMargin { get; set; }
        public bool? AutoRotate { get; set; }
        public bool? RecognizeSeals { get; set; }
        public bool? RecognizeCharts { get; set; }
        public string[]? ExtraArgs { get; set; }
    }
}
