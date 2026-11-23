using Glyphix.Core.Domain;

namespace Glyphix.Core.Contracts;

/// <summary>模型包（导出/导入）操作结果。</summary>
public sealed record ModelPackageResult(
    bool Success,
    string? ModelId,
    string? Version,
    long Bytes,
    string? ErrorCode,
    string? ErrorMessageKey,
    string? Detail)
{
    public static ModelPackageResult Ok(string modelId, string version, long bytes) =>
        new(true, modelId, version, bytes, null, null, null);

    public static ModelPackageResult Fail(string messageKey, string? detail = null, string? errorCode = null) =>
        new(false, null, null, 0, errorCode, messageKey, detail);
}

/// <summary>
/// 模型包分发：把已安装的模型打成单文件包（供离线分发给他人），以及从包还原到本机模型目录。
/// 包内只含权重与可选元数据，不含运行时（llama.cpp 等仍需单独安装）。
/// </summary>
/// <remarks>
/// 导入走与在线安装相同的“先 staging 再原子切换”路径，因此失败/取消不会留下半个可用模型；
/// 与在线安装的差别是：校验来源是包内清单（不支持远程地址回退），也不写下载缓存。
/// </remarks>
public interface IModelPackageService
{
    /// <summary>导出：<paramref name="destinationPath"/> 为 .zip 目标路径，覆盖同名文件。</summary>
    Task<ModelPackageResult> ExportAsync(
        string modelId,
        string destinationPath,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token);

    /// <summary>导入：读取 <paramref name="packagePath"/>，校验后落盘到 {ModelDirectory}/{engineId}/{modelId}/{version}/。</summary>
    Task<ModelPackageResult> ImportAsync(
        string packagePath,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token);
}

/// <summary>运行时包（导出/导入）操作结果。</summary>
public sealed record RuntimePackageResult(
    bool Success,
    string? RuntimeId,
    string? Version,
    long Bytes,
    string? ErrorMessageKey,
    string? Detail)
{
    public static RuntimePackageResult Ok(string runtimeId, string version, long bytes) =>
        new(true, runtimeId, version, bytes, null, null);

    public static RuntimePackageResult Fail(string messageKey, string? detail = null) =>
        new(false, null, null, 0, messageKey, detail);
}
