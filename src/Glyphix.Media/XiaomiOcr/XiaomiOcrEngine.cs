using Glyphix.Core.Domain;
using Glyphix.Media.LlamaCpp;
using Microsoft.Extensions.Logging;

namespace Glyphix.Media.XiaomiOcr;

/// <summary>
/// Xiaomi-OCR-0（GGUF 系列）推理实现：与 MiniCPM-OCR / PaddleOCR-VL 共用
/// <see cref="LlamaCppOcrEngine"/> 与 llama.cpp 运行时，差异只在别名与提示词。
/// 模型目录中可存放多套量化权重（每个模型包 = 一个量化 + mmproj），
/// 批参数 <c>model</c> 可指定使用哪一个模型 ID。
/// </summary>
public sealed class XiaomiOcrEngine : LlamaCppOcrEngine
{
    /// <summary>整页文档解析提示词（官方模型卡原文）：Markdown + OTSL 表格 + LaTeX 公式，按阅读顺序。</summary>
    private const string DocumentPrompt =
        "Extract all information from the main body of the document image and represent it in markdown format, "
        + "ignoring headers and footers. Tables should be expressed in OTSL format, formulas in the document "
        + "should be represented using LATEX format, and the parsing should be organized according to the reading order.";

    private static readonly LlamaServerOptions Defaults = new()
    {
        Alias = "xiaomi-ocr",

        // 官方只提供这四条任务指令（Document / Text region / Table region / Formula region），
        // 没有 MiniCPM-OCR、PaddleOCR-VL 那种「Text Recognition:」「Recognition: …」式前缀。
        // 用别的写法模型会复述指令名再编造内容（实测整页都是「文本识别：」加幻觉文本），
        // 所以这里必须逐条对齐官方原文。
        Prompt = DocumentPrompt,
        TextPrompt = "Extract the text in the image.",
        TablePrompt = "Parse the table in the image into OTSL.",
        FormulaPrompt = "Identify the formula in the image and represent it using LATEX format.",
        // 官方没有图表与印章任务：图表按表格（OTSL）识别，印章按普通文本提取
        ChartPrompt = "Parse the table in the image into OTSL.",
        SealPrompt = "Extract the text in the image.",
        // 图片区域没有对应任务，留空即按文本区域处理
        ImagePrompt = string.Empty,

        // 官方示例为 do_sample=False、max_new_tokens=4096，对应贪心解码与 4096 输出上限
        Temperature = 0,
        MaxTokens = 4096,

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
