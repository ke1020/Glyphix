namespace Glyphix.Platform;

/// <summary>应用目录（设计文档 §6.3）；启动时创建，失败降级到用户主目录并记录警告。</summary>
public interface IAppPaths
{
    string ConfigDirectory { get; }

    string DataDirectory { get; }

    string CacheDirectory { get; }

    string LogDirectory { get; }

    string ModelDirectory { get; }

    /// <summary>
    /// 随包分发的模型目录（只读源）：<c>{App}/bundled-models/{engineId}/{modelId}/{version}/</c>。
    /// 首次启动时复制到 <see cref="ModelDirectory"/>；未随包分发时为不存在的路径。
    /// </summary>
    string BundledModelDirectory { get; }

    string DownloadDirectory { get; }

    string StagingDirectory { get; }
}
