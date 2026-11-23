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

    /// <summary>
    /// 随包分发的共享运行时目录（只读源）：<c>{App}/bundled-runtimes/{kind}/{rid}/</c>。
    /// 启动时复制到 <c>{Data}/tools/{kind}/{rid}/</c>；未随包分发时为不存在的路径。
    /// 应用目录在 deb/rpm/AppImage 与解压到受保护位置的绿色版下对普通用户只读，因此只读取、不写入。
    /// </summary>
    string BundledRuntimeDirectory { get; }

    string DownloadDirectory { get; }

    string StagingDirectory { get; }
}
