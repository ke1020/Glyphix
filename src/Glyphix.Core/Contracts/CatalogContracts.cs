using Glyphix.Core.Domain;

namespace Glyphix.Core.Contracts;

/// <summary>清单源解析（设计文档 §10.2）：远程 URL、本地文件或内置离线清单。</summary>
public interface ICatalogSourceProvider
{
    Task<CatalogSource> ResolveAsync(CancellationToken token);
}

/// <summary>模型目录客户端：拉取 catalog + engine/model 清单并组装为领域描述。</summary>
public interface IModelCatalogClient
{
    Task<IReadOnlyList<EngineDescriptor>> FetchCatalogAsync(CatalogQuery query, CancellationToken token);
}

/// <summary>下载服务（内部封装断点续传、SHA-256 校验与 RID 校验）。</summary>
public interface IDownloadService
{
    Task<DownloadResult> DownloadAsync(
        DownloadRequest request,
        IProgress<DownloadProgress>? progress,
        CancellationToken token);
}

/// <summary>模型安装服务：staging → 校验 → 原子切换（设计文档 §10.3）。</summary>
public interface IModelInstallService
{
    Task<ModelInstallState> GetStateAsync(string modelId, CancellationToken token);

    Task InstallAsync(string modelId, IProgress<ModelInstallProgress>? progress, CancellationToken token);

    Task UpdateAsync(string modelId, IProgress<ModelInstallProgress>? progress, CancellationToken token);

    Task UninstallAsync(string modelId, CancellationToken token);

    /// <summary>随包安装的模型标记为已安装（首次启动时调用一次）。</summary>
    Task EnsureBundledModelsAsync(CancellationToken token);
}

/// <summary>
/// 共享运行时安装服务：按当前 RID 下载后端可执行包（如 llama.cpp），
/// 装到 <c>{Data}/tools/{kind}/{rid}/</c>；运行时按 <c>runtimes.json</c> 的 id 独立维护，
/// 多个引擎通过 <c>runtimeId</c> 引用同一份安装，与模型安装解耦。
/// 未声明的运行时或平台无包时状态为 Unsupported。
/// </summary>
public interface IRuntimeInstallService
{
    Task<ModelInstallState> GetStateAsync(string runtimeId, CancellationToken token);

    /// <summary>按后端变体查询安装状态（<paramref name="backend"/> 为空表示清单里的默认变体）。</summary>
    Task<ModelInstallState> GetStateAsync(string runtimeId, string? backend, CancellationToken token);

    /// <summary>读取本地 runtime.json：真实安装的版本/后端以它为准，未安装返回 null。</summary>
    Task<RuntimeInstallInfo?> GetInstalledAsync(string runtimeId, CancellationToken token);

    Task InstallAsync(string runtimeId, IProgress<ModelInstallProgress>? progress, CancellationToken token);

    /// <summary>安装指定后端变体（同一 RID 只保留一份，换变体即覆盖重装）。</summary>
    Task InstallAsync(
        string runtimeId,
        string? backend,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token);

    Task UninstallAsync(string runtimeId, CancellationToken token);

    /// <summary>
    /// 启动时就位随包运行时：清单声明了运行时、本机未安装、且安装包带
    /// <c>bundled-runtimes/{kind}/{rid}/</c> 时，复制到 <c>{Data}/tools/{kind}/{rid}/</c>。
    /// 用户主动移除过的运行时按标记跳过，等随包版本升级后重新生效。
    /// </summary>
    Task EnsureBundledRuntimesAsync(CancellationToken token);

    /// <summary>
    /// 导出：把当前平台已安装的运行时目录打成单文件 zip（供离线分发）。
    /// 运行时包按平台区分（各平台只是包名不同），包内记录 rid，导入端会校验 RID。
    /// </summary>
    Task<RuntimePackageResult> ExportAsync(
        string runtimeId,
        string destinationPath,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token);

    /// <summary>导入：从 zip 还原运行时（等价于在线安装，文件来自包内 payload）。</summary>
    Task<RuntimePackageResult> ImportAsync(
        string packagePath,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token);
}

/// <summary>导出服务：落盘由实现负责，格式化在 Core（设计文档 §10.5）。</summary>
public interface IExportService
{
    Task<ExportResult> ExportAsync(OcrResult result, ExportRequest request, CancellationToken token);
}
