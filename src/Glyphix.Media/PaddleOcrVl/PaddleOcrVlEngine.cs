using Glyphix.Core.Domain;
using Glyphix.Media.LlamaCpp;
using Microsoft.Extensions.Logging;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// PaddleOCR-VL（GGUF）推理实现：运行时托管、图像预处理、版面流水线见
/// <see cref="LlamaCppOcrEngine"/>，这里只描述模型自身的差异。
/// <para>
/// 官方部署同样是「版面检测 → 逐区域识别」两段式：版面由 PP-DocLayout（PP-StructureV3）给出，
/// VLM 只负责区域内容识别且**不输出坐标**，因此只接受真实版面模型（PP-DocLayout）出框。
/// </para>
/// <para>
/// 与 MiniCPM 的提示词体系不同：PaddleOCR-VL 用 <c>OCR:</c> 这类任务前缀
/// （<c>Table Recognition:</c> / <c>Formula Recognition:</c> / <c>Chart Recognition:</c> / <c>Seal Recognition:</c>），
/// 不是 <c>Text Recognition:</c> / <c>Recognition: Table in HTML format</c>。
/// </para>
/// </summary>
public sealed class PaddleOcrVlEngine : LlamaCppOcrEngine
{
    /// <summary>
    /// 官方 llama.cpp 用法：纯文本任务前缀 + mmproj，不需要 --jinja；
    /// 图像像素边界对齐官方 <c>min_pixels</c> / <c>max_pixels</c>（28×28×144 / 28×28×1280）。
    /// </summary>
    internal static readonly LlamaServerOptions Defaults = new()
    {
        Alias = "paddleocr-vl",
        Prompt = "OCR:",
        TextPrompt = "OCR:",
        TablePrompt = "Table Recognition:",
        FormulaPrompt = "Formula Recognition:",
        ChartPrompt = "Chart Recognition:",
        SealPrompt = "Seal Recognition:",
        ImagePrompt = "Chart Recognition:",
        MinImagePixels = 112_896
    };

    public PaddleOcrVlEngine(
        EngineDescriptor descriptor,
        MediaOptions mediaOptions,
        ILogger<PaddleOcrVlEngine> logger)
        : base(descriptor, mediaOptions, logger, Defaults, "paddleocr-vl.meta.json", "PaddleOCR-VL")
    {
    }

    /// <summary>按区域类型选用官方的任务提示词；返回空串表示按开关跳过该区域。</summary>
    protected override string PromptForRegion(PaddleOcrVlRegion region, bool recognizeSeals, bool recognizeCharts) =>
        RegionPrompt(region, recognizeSeals, recognizeCharts, Options);

    internal static string RegionPrompt(PaddleOcrVlRegion region, bool recognizeSeals, bool recognizeCharts) =>
        RegionPrompt(region, recognizeSeals, recognizeCharts, Defaults);

    internal static string RegionPrompt(
        PaddleOcrVlRegion region,
        bool recognizeSeals,
        bool recognizeCharts,
        LlamaServerOptions options)
    {
        var type = region.Type?.ToLowerInvariant() ?? string.Empty;

        if (type.Contains("chart", StringComparison.Ordinal))
        {
            return recognizeCharts ? options.ChartPrompt : options.TextPrompt;
        }

        if (type.Contains("seal", StringComparison.Ordinal) || type.Contains("stamp", StringComparison.Ordinal))
        {
            return recognizeSeals ? options.SealPrompt : string.Empty;
        }

        return region.Kind switch
        {
            OcrBlockKind.Table or OcrBlockKind.KeyValue => options.TablePrompt,
            OcrBlockKind.Formula => options.FormulaPrompt,
            // 图片区域与图表开关解耦：固定用 ImagePrompt，留空表示按普通文本处理
            OcrBlockKind.Image => string.IsNullOrWhiteSpace(options.ImagePrompt)
                ? options.TextPrompt
                : options.ImagePrompt,
            _ => options.TextPrompt
        };
    }
}
