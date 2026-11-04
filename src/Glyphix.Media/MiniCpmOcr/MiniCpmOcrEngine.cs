using Glyphix.Core.Domain;
using Glyphix.Media.LlamaCpp;
using Microsoft.Extensions.Logging;

namespace Glyphix.Media.MiniCpmOcr;

/// <summary>
/// MiniCPM-OCR（GGUF）推理实现：本机 llama-server + 多模态 chat completions。
/// 通用流程见 <see cref="LlamaCppOcrEngine"/>；差异只在别名、提示词与启动参数：
/// 官方部署要求 <c>--jinja</c>（GGUF 内嵌聊天模板）与 <c>--reasoning off</c>。
/// </summary>
public sealed class MiniCpmOcrEngine : LlamaCppOcrEngine
{
    private static readonly LlamaServerOptions Defaults = new()
    {
        Alias = "minicpm-ocr",
        // 官方定位是「区域级识别器」：只提供区域内容识别提示词
        // （Text Recognition: / Recognition: Table in HTML format / Recognition: LaTeX / Recognition: / Chart to Table:），
        // 版面框与区域类别（kind/type，含 Title）由外部 PP-DocLayoutV3 给出，模型自身不输出。
        // 自定义「输出带 kind/bbox 的 JSON」提示词属于分布外请求，只会得到照抄枚举或假框，
        // 因此默认按整页识别取文本；坐标由解析器按阅读顺序估算，表格由 HTML 转成 Markdown 表格。
        Prompt = "Text Recognition:",
        TextPrompt = "Text Recognition:",
        TablePrompt = "Recognition: Table in HTML format",
        FormulaPrompt = "Recognition: LaTeX",
        ChartPrompt = "Chart to Table:",
        SealPrompt = "Recognition:",
        ImagePrompt = "Recognition:",
        // 官方部署文档给出的推荐采样参数（vllm_deploy.md）
        Temperature = 0.01,
        TopP = 0.001,
        TopK = 1,
        MaxTokens = 2048,
        EnableJinja = true,
        DisableReasoning = true
    };

    public MiniCpmOcrEngine(
        EngineDescriptor descriptor,
        MediaOptions mediaOptions,
        ILogger<MiniCpmOcrEngine> logger)
        : base(descriptor, mediaOptions, logger, Defaults, "minicpm-ocr.meta.json", "MiniCPM-OCR")
    {
    }
}
