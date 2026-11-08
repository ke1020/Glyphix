namespace Glyphix.Core.Domain;

/// <summary>批量请求：任务列表 + 批次参数快照。</summary>
public sealed record BatchRequest(
    IReadOnlyList<OcrTaskInput> Tasks,
    BatchOptions Options);

/// <summary>单项任务状态（设计文档 §14.1）。</summary>
public enum BatchItemState
{
    Pending,
    Running,
    Succeeded,
    Failed,
    Canceled,
    Skipped
}

/// <summary>单项任务结果；失败项保留本地化文案键以便给用户可行动提示。</summary>
public sealed record BatchItemResult(
    string TaskId,
    string SourcePath,
    BatchItemState State,
    OcrResult? Result,
    string? ErrorCode,
    string? ErrorMessageKey);

/// <summary>
/// 批量进度：每项产生一条，UI 线程内消费。
/// <paramref name="Stage"/> 仅在有引擎阶段上报时非空，用于把「识别中」细化为具体阶段。
/// </summary>
public sealed record BatchProgress(
    string TaskId,
    BatchItemState State,
    double Progress,
    BatchItemResult? ItemResult,
    string? ErrorCode,
    string? ErrorMessageKey,
    OcrStage? Stage = null,
    int? Page = null,
    int? TotalPages = null);
