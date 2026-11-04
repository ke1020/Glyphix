namespace Glyphix.Core.Domain;

/// <summary>引擎推理参数的输入形态。</summary>
public enum EngineOptionKind
{
    Text,
    Number
}

/// <summary>引擎推理参数的声明：键名 + 本地化标签 + 输入提示 + 输入形态。</summary>
public sealed record EngineOptionSpec(
    string Key,
    string LabelKey,
    string? Placeholder = null,
    EngineOptionKind Kind = EngineOptionKind.Number,
    bool Wide = false);

/// <summary>
/// 各 OCR 引擎在「引擎推理参数」面板中展示的可调参数：写入
/// <see cref="BatchOptions.EngineOptions"/>，键名与引擎 <c>{引擎}.meta.json</c> 字段一致。
/// 只放普通用户需要调的项；像素边界、随机种子、检测细项等留在模型自身 meta.json。
/// </summary>
public static class EngineOptionCatalog
{
    /// <summary>llama.cpp 多模态引擎：提示词、采样参数，以及版面检测阈值。</summary>
    private static readonly EngineOptionSpec[] LlamaCpp =
    [
        new("prompt", "Batch.Inference.Prompt", "Text Recognition:", EngineOptionKind.Text, Wide: true),
        new("temperature", "Batch.Inference.Temperature", "0.01"),
        new("topP", "Batch.Inference.TopP", "0.001"),
        new("topK", "Batch.Inference.TopK", "1"),
        new("repeatPenalty", "Batch.Inference.RepeatPenalty", "1.0"),
        new("maxTokens", "Batch.Inference.MaxTokens", "2048"),
        new("layoutThreshold", "Batch.Inference.LayoutThreshold", "0.5")
    ];

    /// <summary>PP-OCR（det + rec ONNX）：只保留影响结果的两个阈值。</summary>
    private static readonly EngineOptionSpec[] PpOcr =
    [
        new("detBoxThreshold", "Batch.Inference.DetBoxThreshold", "0.6"),
        new("layoutThreshold", "Batch.Inference.LayoutThreshold", "0.5")
    ];

    /// <summary>按清单 <c>adapter</c> 取该引擎的参数；未知适配器返回空集合（面板不显示）。</summary>
    public static IReadOnlyList<EngineOptionSpec> ForAdapter(string? adapter) =>
        adapter?.Trim().ToLowerInvariant() switch
        {
            "paddleocr-vl-llamacpp" or "minicpm-ocr-llamacpp" or "xiaomi-ocr-llamacpp" => LlamaCpp,
            "ppocr-onnx" => PpOcr,
            _ => []
        };

    /// <summary>是否支持区域级识别开关（印章 / 图表），目前只有 llama.cpp 多模态引擎。</summary>
    public static bool SupportsRegionOptions(string? adapter) =>
        adapter?.Trim().ToLowerInvariant()
            is "paddleocr-vl-llamacpp" or "minicpm-ocr-llamacpp" or "xiaomi-ocr-llamacpp";
}
