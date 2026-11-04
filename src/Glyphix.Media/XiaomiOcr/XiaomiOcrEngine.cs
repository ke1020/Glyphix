using Glyphix.Core.Domain;
using Glyphix.Media.LlamaCpp;
using Microsoft.Extensions.Logging;

namespace Glyphix.Media.XiaomiOcr;

/// <summary>
/// Xiaomi-OCR-0（GGUF 系列）推理实现：与 MiniCPM-OCR / PaddleOCR-VL 共用
/// <see cref="LlamaCppOcrEngine"/> 与 llama.cpp 运行时，差异只在别名与启动参数。
/// 模型目录中可存放多套量化权重（每个模型包 = 一个量化 + mmproj），
/// 批参数 <c>model</c> 可指定使用哪一个模型 ID。
/// </summary>
public sealed class XiaomiOcrEngine : LlamaCppOcrEngine
{
    private static readonly LlamaServerOptions Defaults = new()
    {
        Alias = "xiaomi-ocr",
        Prompt = "Extract all text from the image in reading order. Output Markdown only.",
        EnableJinja = true,
        DisableReasoning = true
    };

    public XiaomiOcrEngine(
        EngineDescriptor descriptor,
        MediaOptions mediaOptions,
        ILogger<XiaomiOcrEngine> logger)
        : base(descriptor, mediaOptions, logger, Defaults, "xiaomi-ocr.meta.json", "Xiaomi-OCR")
    {
    }
}
