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

/// <summary>
/// 运行时包：同一 RID 可按后端（cpu / cuda-12.4 / vulkan / rocm-10.0 / sycl …）提供多个变体，
/// 装到同一个 <c>{kind}/{rid}</c> 目录，因此同一时刻只有一个后端生效。
/// <c>Urls</c> 为主地址与备用地址。
/// </summary>
public sealed record EngineRuntimePackage(
    string Rid,
    IReadOnlyList<string> Urls,
    long Size,
    string Sha256,
    string Format,
    string Backend = "cpu")
{
    /// <summary>
    /// 附属包（如 CUDA 运行库 <c>cudart-llama-*</c>）：与主包一起下载、解压合并到同一目录，
    /// 缺了它们 CUDA 版 llama-server 会因找不到 DLL/so 启动失败。
    /// </summary>
    public IReadOnlyList<EngineRuntimeLibrary> Libraries { get; init; } = [];

    /// <summary>含附属包的下载总量（界面显示真实下载体积）。</summary>
    public long TotalSize => Size + Libraries.Sum(library => library.Size);
}

/// <summary>运行时附属包：只有下载信息，装到主包可执行文件所在目录。</summary>
public sealed record EngineRuntimeLibrary(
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
    /// <summary>取当前 RID 的默认包（清单里该 RID 的第一个变体）；没有匹配项表示该平台无运行时。</summary>
    public EngineRuntimePackage? ForRid(string rid) =>
        Packages.FirstOrDefault(p => string.Equals(p.Rid, rid, StringComparison.OrdinalIgnoreCase));

    /// <summary>取当前 RID + 指定后端的包；<paramref name="backend"/> 为空表示默认包。</summary>
    public EngineRuntimePackage? ForRid(string rid, string? backend)
    {
        var candidates = PackagesForRid(rid);
        if (candidates.Count == 0)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(backend))
        {
            return candidates[0];
        }

        return candidates.FirstOrDefault(
            p => string.Equals(p.Backend, backend.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>当前 RID 的全部后端变体（按清单顺序，第一个是默认）。</summary>
    public IReadOnlyList<EngineRuntimePackage> PackagesForRid(string rid) =>
        [.. Packages.Where(p => string.Equals(p.Rid, rid, StringComparison.OrdinalIgnoreCase))];
}

/// <summary>
/// 本地已安装运行时的元数据（<c>{Data}/tools/{kind}/{rid}/runtime.json</c>）：
/// UI 显示「实际装的是哪个版本 / 哪个后端」以它为准，而不是清单里声明的版本。
/// </summary>
public sealed record RuntimeInstallInfo(
    string Id,
    string Kind,
    string Version,
    string Rid,
    string Sha256,
    string Url,
    DateTimeOffset InstalledAt)
{
    /// <summary>安装的后端变体；旧版本写下的 runtime.json 没有该字段时为 null。</summary>
    public string? Backend { get; init; }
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

    /// <summary>模型许可名称（清单 <c>license</c>）；「关于」页展示，缺省表示清单未声明。</summary>
    public string? License { get; init; }

    /// <summary>许可或模型主页地址（清单 <c>licenseUrl</c>）。</summary>
    public string? LicenseUrl { get; init; }
}

/// <summary>模型运行要求。</summary>
public sealed record ModelRequirements(
    long MinimumRamBytes,
    bool RequiresAvx2,
    string? MinimumGpuVram,
    string? MinimumMacOSVersion);
