namespace Glyphix.Platform;

/// <summary>应用目录（设计文档 §6.3）；启动时创建，失败降级到用户主目录并记录警告。</summary>
public interface IAppPaths
{
    string ConfigDirectory { get; }

    string DataDirectory { get; }

    string CacheDirectory { get; }

    string LogDirectory { get; }

    string ModelDirectory { get; }

    string DownloadDirectory { get; }

    string StagingDirectory { get; }
}
