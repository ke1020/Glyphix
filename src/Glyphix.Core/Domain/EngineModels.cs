namespace Glyphix.Core.Domain;

/// <summary>引擎能力标志（设计文档 §9.1）。</summary>
[Flags]
public enum EngineCapability
{
    None = 0,
    PrintedText = 1,
    Handwriting = 2,
    Table = 4,
    Formula = 8,
    KeyValue = 16,
    MultiLanguage = 32
}

/// <summary>引擎运行形态（设计文档 §9.1）。</summary>
public enum EngineRuntimeKind
{
    NativeCpu,
    QuantizedLlm,
    OptionalLarge
}

/// <summary>模型分发方式：随包安装 / 按需下载。</summary>
public enum EngineDistribution
{
    Bundled,
    OnDemand
}

/// <summary>模型安装状态（设计文档 §9.1、§13.1）。</summary>
public enum ModelInstallState
{
    NotInstalled,
    Downloading,
    Verifying,
    Installing,
    Installed,
    UpdateAvailable,
    Uninstalling,
    Failed,
    Unsupported
}

/// <summary>引擎描述（设计文档 §9.1 签名保持不变，附加字段为可选项）。</summary>
public sealed record EngineDescriptor(
    string Id,
    string DisplayNameKey,
    string Version,
    EngineCapability Capabilities,
    IReadOnlyList<ModelDescriptor> Models,
    EngineRuntimeKind RuntimeKind,
    IReadOnlyList<string> SupportedRids)
{
    /// <summary>参数量文本（清单可选字段，用于引擎卡片副标题）。</summary>
    public string? ParameterSize { get; init; }

    /// <summary>分发方式（清单可选字段，默认按需下载）。</summary>
    public EngineDistribution Distribution { get; init; } = EngineDistribution.OnDemand;

    /// <summary>引擎清单声明的默认参数，参与参数合并的第二层。</summary>
    public EngineParameterDefaults? Defaults { get; init; }

    /// <summary>
    /// 适配器标识（清单可选字段）。Media 层据此选择推理实现，
    /// 为空表示无本地运行时（走 Stub 适配）。
    /// </summary>
    public string? Adapter { get; init; }

    /// <summary>当前 RID 是否受支持。</summary>
    public bool SupportsRid(string rid) =>
        SupportedRids.Count == 0 || SupportedRids.Contains(rid, StringComparer.OrdinalIgnoreCase);

    /// <summary>依赖的共享运行时 id（清单可选字段，如 <c>llama-cpp</c>）。</summary>
    public string? RuntimeId { get; init; }

    /// <summary>
    /// 辅助组件（如版面模型）：只用于下载/安装，不作为识别引擎出现在引擎选择列表。
    /// </summary>
    public bool Auxiliary { get; init; }

    /// <summary>由 <see cref="RuntimeId"/> 解析出的共享运行时；为空表示无运行时依赖或清单未提供。</summary>
    public RuntimeComponentDescriptor? Runtime { get; init; }
}

/// <summary>运行时包（单个 RID 一个可执行包；<c>Urls</c> 为主地址与备用地址）。</summary>
public sealed record EngineRuntimePackage(
    string Rid,
    IReadOnlyList<string> Urls,
    long Size,
    string Sha256,
    string Format);

/// <summary>
/// 共享运行时组件：多个引擎可引用同一个 id（如 llama.cpp），
/// 独立安装、独立升级，不随引擎/模型重复下载。
/// </summary>
public sealed record RuntimeComponentDescriptor(
    string Id,
    string Kind,
    string Version,
    string? DisplayNameKey,
    IReadOnlyList<EngineRuntimePackage> Packages)
{
    /// <summary>取当前 RID 对应的包；没有匹配项表示该平台无运行时。</summary>
    public EngineRuntimePackage? ForRid(string rid) =>
        Packages.FirstOrDefault(p => string.Equals(p.Rid, rid, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// 模型附属文件：det/rec 权重、字符字典等，逐文件下载与校验。
/// <c>Transform</c> 为 <c>paddle-charset</c> 时，下载内容会从 Paddle 推理配置中提取字符并落盘为字典。
/// </summary>
public sealed record ModelFile(
    string Path,
    IReadOnlyList<string> Urls,
    long Size,
    string? Sha256,
    string? Transform)
{
    /// <summary>是否需要从 Paddle 推理配置（inference.yml）中提取字符字典。</summary>
    public bool IsPaddleCharset => string.Equals(Transform, "paddle-charset", StringComparison.OrdinalIgnoreCase);
}

/// <summary>模型描述（设计文档 §9.1）。</summary>
public sealed record ModelDescriptor(
    string ModelId,
    string EngineId,
    string Version,
    long PackageSize,
    string Sha256,
    IReadOnlyList<string> DownloadUrls,
    IReadOnlyList<string> Languages,
    ModelRequirements Requirements,
    IReadOnlyList<string> SupportedRids)
{
    /// <summary>模型说明的本地化键（清单可选字段）。</summary>
    public string? DescriptionKey { get; init; }

    /// <summary>模型显示名的本地化键（清单可选字段），缺省时界面回退到 <see cref="ModelId"/>。</summary>
    public string? DisplayNameKey { get; init; }

    /// <summary>附属文件（清单声明 <c>files</c> 时非空，按文件逐个下载）。</summary>
    public IReadOnlyList<ModelFile> Files { get; init; } = [];

    /// <summary>清单标记的推荐档位：界面上显示「推荐」标签，引导用户优先安装。</summary>
    public bool Recommended { get; init; }

    /// <summary>权重随安装包分发（首次启动从随包目录复制），无需联网下载。</summary>
    public bool Bundled { get; init; }
}

/// <summary>模型运行要求。</summary>
public sealed record ModelRequirements(
    long MinimumRamBytes,
    bool RequiresAvx2,
    string? MinimumGpuVram,
    string? MinimumMacOSVersion);
