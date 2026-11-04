using System.Globalization;
using System.Text.Json;

namespace Glyphix.Media.PpOcr;

/// <summary>
/// PP-OCR（PaddleOCR det + rec）推理参数。
/// 模型包可用 <c>ppocr.meta.json</c> 覆盖，缺省值对齐 PaddleOCR 官方推理配置。
/// </summary>
public sealed record PpOcrOptions
{
    /// <summary>检测输入的最长边（limit_type=max）。</summary>
    public int DetLimitSideLen { get; init; } = 960;

    /// <summary>概率图二值化阈值。</summary>
    public float DetBinaryThreshold { get; init; } = 0.3f;

    /// <summary>文本框平均得分阈值，低于该值的框丢弃。</summary>
    public float DetBoxThreshold { get; init; } = 0.6f;

    /// <summary>文本框外扩比例（unclip ratio）。</summary>
    public float DetUnclipRatio { get; init; } = 1.6f;

    /// <summary>文本框最小边长（原图像素），过滤噪点。</summary>
    public float DetMinSide { get; init; } = 3f;

    /// <summary>识别输入高度。</summary>
    public int RecImageHeight { get; init; } = 48;

    /// <summary>识别输入最大宽度；超过按比例缩小。</summary>
    public int RecMaxWidth { get; init; } = 640;

    /// <summary>单页最多识别的文本框数量，防止异常图拖死进程。</summary>
    public int MaxBoxes { get; init; } = 512;

    /// <summary>「保留版面结构」时版面模型（PP-DocLayoutV3）的置信度阈值。</summary>
    public float LayoutScoreThreshold { get; init; } = 0.5f;

    /// <summary>小于该边长（像素）的版面区域视为噪声，不参与分组。</summary>
    public int LayoutMinRegionPixels { get; init; } = 8;

    /// <summary>单页最多使用多少个版面区域做分组。</summary>
    public int LayoutMaxRegions { get; init; } = 64;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>从模型目录读取可选的 <c>ppocr.meta.json</c>；缺失或损坏时回退默认值。</summary>
    public static PpOcrOptions Load(string modelDirectory)
    {
        var path = Path.Combine(modelDirectory, "ppocr.meta.json");
        if (!File.Exists(path))
        {
            return new PpOcrOptions();
        }

        try
        {
            var options = JsonSerializer.Deserialize<PpOcrOptions>(File.ReadAllText(path), JsonOptions);
            return options is null ? new PpOcrOptions() : Sanitize(options);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new PpOcrOptions();
        }
    }

    private static PpOcrOptions Sanitize(PpOcrOptions value) => value with
    {
        DetLimitSideLen = Math.Clamp(value.DetLimitSideLen, 32, 4096),
        DetBinaryThreshold = Math.Clamp(value.DetBinaryThreshold, 0.01f, 0.99f),
        DetBoxThreshold = Math.Clamp(value.DetBoxThreshold, 0.01f, 0.99f),
        DetUnclipRatio = Math.Clamp(value.DetUnclipRatio, 1f, 3f),
        DetMinSide = Math.Clamp(value.DetMinSide, 1f, 32f),
        RecImageHeight = Math.Clamp(value.RecImageHeight, 16, 128),
        RecMaxWidth = Math.Clamp(value.RecMaxWidth, 32, 2048),
        MaxBoxes = Math.Clamp(value.MaxBoxes, 1, 4096),
        LayoutScoreThreshold = Math.Clamp(value.LayoutScoreThreshold, 0.05f, 0.95f),
        LayoutMinRegionPixels = Math.Clamp(value.LayoutMinRegionPixels, 1, 256),
        LayoutMaxRegions = Math.Clamp(value.LayoutMaxRegions, 1, 512)
    };

    /// <summary>
    /// 应用批次/任务级引擎选项覆盖：键名与属性同名（首字母小写，如 <c>detBoxThreshold</c>），
    /// 缺失或非法时沿用原值。键集合见 <see cref="Glyphix.Core.Domain.EngineOptionCatalog"/>。
    /// </summary>
    public PpOcrOptions ApplyOverrides(IReadOnlyDictionary<string, string>? options)
    {
        if (options is null || options.Count == 0)
        {
            return this;
        }

        return this with
        {
            DetLimitSideLen = ReadInt(options, "detLimitSideLen", DetLimitSideLen, 32, 4096),
            DetBinaryThreshold = ReadFloat(options, "detBinaryThreshold", DetBinaryThreshold, 0.01f, 0.99f),
            DetBoxThreshold = ReadFloat(options, "detBoxThreshold", DetBoxThreshold, 0.01f, 0.99f),
            DetUnclipRatio = ReadFloat(options, "detUnclipRatio", DetUnclipRatio, 1f, 3f),
            DetMinSide = ReadFloat(options, "detMinSide", DetMinSide, 1f, 32f),
            RecImageHeight = ReadInt(options, "recImageHeight", RecImageHeight, 16, 128),
            RecMaxWidth = ReadInt(options, "recMaxWidth", RecMaxWidth, 32, 2048),
            MaxBoxes = ReadInt(options, "maxBoxes", MaxBoxes, 1, 4096),
            LayoutScoreThreshold = ReadFloat(
                options, "layoutThreshold", LayoutScoreThreshold, 0.05f, 0.95f),
            LayoutMinRegionPixels = ReadInt(
                options, "layoutMinRegionPixels", LayoutMinRegionPixels, 1, 256),
            LayoutMaxRegions = ReadInt(options, "layoutMaxRegions", LayoutMaxRegions, 1, 512)
        };
    }

    private static int ReadInt(
        IReadOnlyDictionary<string, string> options,
        string key,
        int fallback,
        int min,
        int max) =>
        options.TryGetValue(key, out var text)
        && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? Math.Clamp(value, min, max)
            : fallback;

    private static float ReadFloat(
        IReadOnlyDictionary<string, string> options,
        string key,
        float fallback,
        float min,
        float max) =>
        options.TryGetValue(key, out var text)
        && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
        && float.IsFinite(value)
            ? Math.Clamp(value, min, max)
            : fallback;
}
