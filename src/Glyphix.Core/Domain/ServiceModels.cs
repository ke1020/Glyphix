namespace Glyphix.Core.Domain;

/// <summary>清单源（设计文档 §10.2）。</summary>
public sealed record CatalogSource(Uri? RemoteUri, string? LocalPath, string Description);

/// <summary>清单查询条件。</summary>
public sealed record CatalogQuery(string Rid, bool ForceRefresh);

/// <summary>下载请求（设计文档 §10.2）。</summary>
public sealed record DownloadRequest(
    Uri Url,
    string DestinationPath,
    string? ExpectedSha256,
    bool AllowResume,
    string? ExpectedRid);

/// <summary>下载结果。</summary>
public sealed record DownloadResult(
    bool Success,
    string? DestinationPath,
    string? Sha256,
    long BytesWritten,
    string? ErrorCode,
    string? ErrorMessageKey);

/// <summary>下载进度。</summary>
public sealed record DownloadProgress(long BytesReceived, long? TotalBytes, double Progress);

/// <summary>模型安装进度。</summary>
public sealed record ModelInstallProgress(
    ModelInstallState State,
    double Progress,
    string? MessageKey);

/// <summary>导出请求（设计文档 §10.5）。</summary>
public sealed record ExportRequest(string Format, string DestinationPath, ExportOptions Options);

public sealed record ExportOptions(
    bool IncludeCoordinates,
    bool IncludeConfidence,
    bool MergePages);

public sealed record ExportResult(
    bool Success,
    string? DestinationPath,
    string? ErrorCode,
    string? ErrorMessageKey);

/// <summary>更新检查结果；未配置清单或请求失败用 <c>MessageKey</c> 表达，不抛异常。</summary>
public sealed record UpdateCheckResult(
    bool IsSupported,
    string? LatestVersion,
    bool IsNewer,
    string? DownloadUrl,
    string? MessageKey);
