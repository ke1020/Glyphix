namespace Glyphix.Media;

/// <summary>
/// Media 层运行参数。
/// 文本类文件走真实文本读取；图片文件在模型已安装时走 ONNX 推理，
/// 未安装时 Debug 构建可开启演示结果以便走通 UI 流程（设计文档 Q-05）。
/// </summary>
public sealed class MediaOptions
{
    /// <summary>Debug 构建开启：未接入运行时的引擎返回演示结果，并在结果中标注演示警告。</summary>
    public bool EnableDemoEngine { get; init; }

    /// <summary>
    /// 模型安装根目录（<c>{ModelDirectory}/{engineId}/{modelId}/{version}/</c>）。
    /// 为空表示没有本地模型，推理引擎会报“模型未安装”。
    /// </summary>
    public string? ModelDirectory { get; init; }

    /// <summary>
    /// 引擎运行时根目录（<c>{RuntimeDirectory}/llama.cpp/{rid}/</c>），由引擎中心按平台下载安装。
    /// 为空表示只探测程序目录与 PATH。
    /// </summary>
    public string? RuntimeDirectory { get; init; }

    /// <summary>
    /// PDF 页渲染 DPI（默认 200，取值夹在 72–400）：太低小字识别不出来，太高渲染慢且占内存。
    /// 渲染出的 PNG 决定下游识别用的图像分辨率。
    /// </summary>
    public int? PdfRenderDpi { get; init; }
}
