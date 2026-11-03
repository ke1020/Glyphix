namespace Glyphix.Core.Domain;

/// <summary>单条识别任务输入（设计文档 §9.2）。</summary>
public sealed record OcrTaskInput(
    string SourcePath,
    string? Language,
    string? EngineId,
    OcrParameterOverride? Override);

/// <summary>参数覆盖；可空字段语义为“未覆盖”，禁止用空字符串冒充。</summary>
public sealed record OcrParameterOverride(
    string? Language = null,
    string? EngineId = null,
    bool? PreserveLayout = null,
    string? PageRange = null,
    string? OutputFormatHint = null);

/// <summary>批次参数（设计文档 §9.2）。</summary>
public sealed record BatchOptions(
    string DefaultEngineId,
    string DefaultLanguage,
    bool PreserveLayout,
    int MaxConcurrency,
    IReadOnlyDictionary<string, string> EngineOptions);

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
    IReadOnlyList<OcrWarning> Warnings);

public sealed record OcrPage(
    int PageNumber,
    int Width,
    int Height,
    IReadOnlyList<OcrBlock> Blocks);

public sealed record OcrBlock(
    string Text,
    double X,
    double Y,
    double Width,
    double Height,
    double? Confidence,
    OcrBlockKind Kind);

public enum OcrBlockKind
{
    Text,
    Title,
    Table,
    Formula,
    KeyValue,
    Image,
    Other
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

/// <summary>识别进度（跨线程用 IProgress 上报，库层不引用 Dispatcher）。</summary>
public sealed record OcrProgress(int PageNumber, int TotalPages, double Progress);
