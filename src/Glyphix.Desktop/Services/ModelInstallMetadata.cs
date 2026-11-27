namespace Glyphix.Desktop.Services;

/// <summary>
/// 模型安装元数据（版本目录下的 <c>install.json</c>）：记录这一版权重是怎么来的——来源地址、
/// 安装时间，以及按文件安装时每个文件的哈希。
/// <para>
/// 属于本机状态而不是模型内容：导出成模型包时剔除，导入时按本次导入的事实重新生成。
/// </para>
/// </summary>
internal sealed record ModelInstallMetadata(
    string ModelId,
    string EngineId,
    string Version,
    string Sha256,
    DateTimeOffset InstalledAt)
{
    /// <summary>元数据文件名，位于版本目录根部。</summary>
    internal const string FileName = "install.json";

    /// <summary>按文件安装时记录每个文件的哈希与落盘大小；整包安装为 null。</summary>
    public IReadOnlyList<InstalledFile>? Files { get; init; }
}

/// <summary>单个已安装文件的记录（仅按文件安装时写入）。</summary>
internal sealed record InstalledFile(string Path, string Sha256, long Size);
