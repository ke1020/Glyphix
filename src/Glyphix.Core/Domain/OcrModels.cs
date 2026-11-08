namespace Glyphix.Core.Domain;

/// <summary>单条识别任务输入（设计文档 §9.2）。</summary>
/// <param name="AiPostProcess">
/// 任务级 AI 后处理开关：是否对这一条任务调用在线模型校对。
/// 默认关闭（隐私优先）；端点/模型/密钥等参数仍来自批次快照 <see cref="BatchOptions.AiPostProcess"/>。
/// </param>
public sealed record OcrTaskInput(
    string SourcePath,
    string? Language,
    string? EngineId,
    OcrParameterOverride? Override,
    bool AiPostProcess = false);

/// <summary>参数覆盖；可空字段语义为“未覆盖”，禁止用空字符串冒充。</summary>
public sealed record OcrParameterOverride(
    string? Language = null,
    string? EngineId = null,
    bool? PreserveLayout = null,
    string? PageRange = null,
    string? OutputFormatHint = null);

/// <summary>批次参数（设计文档 §9.2）。</summary>
/// <param name="AiPostProcess">
/// AI 后处理连接参数快照（端点/模型/超时等）；是否真的调用由每条任务的
/// <see cref="OcrTaskInput.AiPostProcess"/> 决定。作为批次参数的一部分在任务开始时确定，
/// 运行中改设置不影响已开始的批次。
/// </param>
public sealed record BatchOptions(
    string DefaultEngineId,
    string DefaultLanguage,
    bool PreserveLayout,
    int MaxConcurrency,
    IReadOnlyDictionary<string, string> EngineOptions,
    AiPostProcessOptions? AiPostProcess = null);

/// <summary>合并后的最终生效参数。</summary>
public sealed record EffectiveOcrParameters(
    string EngineId,
    string Language,
    bool PreserveLayout,
    string? PageRange,
    IReadOnlyDictionary<string, string> EngineOptions);

/// <summary>引擎清单中的默认参数。</summary>
public sealed record EngineParameterDefaults(string? Language, bool? PreserveLayout);

/// <summary>识别结果（设计文档 §9.3）。</summary>
public sealed record OcrResult(
    string TaskId,
    string EngineId,
    string EngineVersion,
    string Language,
    IReadOnlyList<OcrPage> Pages,
    TimeSpan Duration,
    double? AverageConfidence,
    IReadOnlyList<OcrWarning> Warnings)
{
    /// <summary>引擎返回的原始文本（未经解析），用于对账与排查；为 null 表示引擎未提供。</summary>
    public string? RawOutput { get; init; }
}

public sealed record OcrPage(
    int PageNumber,
    int Width,
    int Height,
    IReadOnlyList<OcrBlock> Blocks)
{
    /// <summary>
    /// 该页的位图路径：位图来源指向原图，PDF 来源指向本页渲染出的 PNG。
    /// 为空表示没有可显示的页面图（叠加视图只画框），供预览与图片块裁图使用。
    /// </summary>
    public string? ImagePath { get; init; }
}

/// <summary>
/// 统一 IR 的块（OCR 识别结果 AI 处理规范 §3.3）。
/// 位置参数保持既有签名，新增字段以 init 属性附加，避免破坏既有解析器与测试。
/// </summary>
public sealed record OcrBlock(
    string Text,
    double X,
    double Y,
    double Width,
    double Height,
    double? Confidence,
    OcrBlockKind Kind)
{
    /// <summary>阅读顺序；多栏文档不得按 y 排序，为空时回退到列表顺序（规范 §3.3）。</summary>
    public int? ReadingOrder { get; init; }

    /// <summary>标题层级 1–6，仅 <see cref="OcrBlockKind.Title"/> 有意义。</summary>
    public int? Level { get; init; }

    /// <summary>来源：OCR 原样 / AI 后处理 / 人工编辑（规范 §3.3）。</summary>
    public OcrBlockSource Source { get; init; } = OcrBlockSource.Ocr;

    /// <summary>AI 无法确定、保留原文的块（规范 §4.4）。</summary>
    public bool Uncertain { get; init; }

    /// <summary>
    /// AI 改写前的原文（设计 §10.1 <c>PreserveOriginal</c>）：仅内存供对照，不导出。
    /// 为空表示未被 AI 改写本块文本，或该批次关闭了保留原文。
    /// </summary>
    public string? OriginalText { get; init; }

    /// <summary>列表项；非空时优先按其渲染（规范 §5.1）。</summary>
    public IReadOnlyList<string>? Items { get; init; }

    /// <summary>图片块裁图的绝对路径（规范 §3.3 <c>imagePath</c>）；为空表示未生成裁图。</summary>
    public string? ImagePath { get; init; }

    public double Right => X + Width;

    public double Bottom => Y + Height;
}

public enum OcrBlockKind
{
    Text,
    Title,
    Table,
    Formula,
    KeyValue,
    Image,
    List,
    Code,
    Header,
    Footer,
    Footnote,
    Other
}

/// <summary>块内容来源，用于区分 OCR 原样、AI 与人工修改（规范 §3.3）。</summary>
public enum OcrBlockSource
{
    Ocr,
    Ai,
    Human
}

public sealed record OcrWarning(
    OcrWarningLevel Level,
    string Code,
    string MessageKey,
    int? PageNumber);

public enum OcrWarningLevel
{
    Info,
    Warning,
    Error
}

/// <summary>
/// 识别阶段：任务队列据此显示细化状态（优化图片 → 校正方向 → 分析版面 → 识别文字 → 校对结果 → 生成结果）。
/// 引擎按实际处理顺序上报，未上报阶段时界面回落到「识别中」。
/// </summary>
public enum OcrStage
{
    /// <summary>解码 / 缩放 / EXIF 等图像预处理。</summary>
    Preparing,

    /// <summary>方向分类，把倒置/侧置页面转正。</summary>
    Orientation,

    /// <summary>版面检测与区域划分。</summary>
    Layout,

    /// <summary>文本（含逐区域）识别。</summary>
    Recognition,

    /// <summary>结果解析与归一（HTML/OTSL 表格、版面聚合）。</summary>
    Postprocess,

    /// <summary>组装页面与结果对象。</summary>
    Finalizing
}

/// <summary>识别进度（跨线程用 IProgress 上报，库层不引用 Dispatcher）。</summary>
public sealed record OcrProgress(
    int PageNumber,
    int TotalPages,
    double Progress,
    OcrStage Stage = OcrStage.Recognition);
