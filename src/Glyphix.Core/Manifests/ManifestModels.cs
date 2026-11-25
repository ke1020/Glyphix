using Glyphix.Core.Domain;

namespace Glyphix.Core.Manifests;

/// <summary>清单解析错误码；用户可见文案由 UI 通过 MessageKey 本地化。</summary>
public static class ManifestErrorCodes
{
    public const string InvalidJson = "Manifest.InvalidJson";
    public const string SchemaTooNew = "Manifest.SchemaTooNew";
    public const string MissingField = "Manifest.MissingField";
    public const string InvalidId = "Manifest.InvalidId";
    public const string InvalidSha256 = "Manifest.InvalidSha256";
    public const string InvalidUrl = "Manifest.InvalidUrl";
    public const string NoPackageForRid = "Manifest.NoPackageForRid";
}

public sealed record ManifestError(string Code, string MessageKey, string? Detail = null);

public sealed record ManifestResult<T>(T? Value, IReadOnlyList<ManifestError> Errors)
    where T : class
{
    public bool IsSuccess => Value is not null && Errors.Count == 0;

    public static ManifestResult<T> Ok(T value) => new(value, []);

    public static ManifestResult<T> Fail(params ManifestError[] errors) => new(null, errors);
}

/// <summary>
/// catalog.json（设计文档 §7.2）：只承载索引与下载源，引擎清单与模型清单各自合并为单个文件。
/// </summary>
public sealed record CatalogDocument(
    int SchemaVersion,
    DateTimeOffset GeneratedAt,
    string EnginesManifest,
    string ModelsManifest,
    string? RuntimesManifest = null);

/// <summary>engines.json（内含全部引擎清单）。</summary>
public sealed record EngineManifest(
    int SchemaVersion,
    string Id,
    string DisplayNameKey,
    string Version,
    EngineRuntimeKind RuntimeKind,
    IReadOnlyList<EngineCapability> Capabilities,
    IReadOnlyList<string> SupportedRids,
    IReadOnlyList<string> Models,
    EngineParameterDefaults Defaults)
{
    public string? ParameterSize { get; init; }

    public EngineDistribution Distribution { get; init; } = EngineDistribution.OnDemand;

    /// <summary>推理适配器标识（可选），例如 <c>ppocr-onnx</c>。</summary>
    public string? Adapter { get; init; }

    /// <summary>依赖的共享运行时 id（可选），在 runtimes.json 中定义，例如 <c>llama-cpp</c>。</summary>
    public string? RuntimeId { get; init; }

    /// <summary>
    /// 辅助组件（如版面模型）：可在引擎中心安装，但不出现在识别引擎选择列表里。
    /// </summary>
    public bool Auxiliary { get; init; }
}

/// <summary>runtimes.json 中的共享运行时：多个引擎可引用同一 id。</summary>
public sealed record RuntimeComponentManifest(
    string Id,
    string Kind,
    string Version,
    string? DisplayNameKey,
    IReadOnlyList<RuntimePackageManifest> Packages);

/// <summary>
/// 运行时包清单项：<c>format</c> 支持 <c>zip</c> / <c>tar.gz</c>；
/// <c>urls</c> 按顺序给出同一包的主地址与备用地址。
/// 同一 <c>rid</c> 可以有多个 <c>backend</c> 变体，安装时只保留一个。
/// </summary>
public sealed record RuntimePackageManifest(
    string Rid,
    IReadOnlyList<string> Urls,
    long Size,
    string Sha256,
    string Format,
    string Backend = "cpu")
{
    /// <summary>附属包（如 CUDA 运行库 cudart）：与主包解压合并到同一目录。</summary>
    public IReadOnlyList<RuntimePackageLibraryManifest> Libraries { get; init; } = [];

    /// <summary>含附属包的下载总量。</summary>
    public long TotalSize => Size + Libraries.Sum(library => library.Size);
}

/// <summary>运行时附属包清单项：<c>libraries</c> 数组里的一个下载源（与主包同样支持 zip / tar.gz）。</summary>
public sealed record RuntimePackageLibraryManifest(
    IReadOnlyList<string> Urls,
    long Size,
    string Sha256,
    string Format);

/// <summary>models/*.json。</summary>
public sealed record ModelManifest(
    int SchemaVersion,
    string ModelId,
    string EngineId,
    string Version,
    IReadOnlyList<string> Languages,
    ModelRequirements Requirements,
    IReadOnlyList<PackageArtifact> Packages)
{
    public string? DescriptionKey { get; init; }

    /// <summary>模型显示名的本地化键（同一系列下的档位名，如 Tiny / Small / Medium）。</summary>
    public string? DisplayNameKey { get; init; }

    /// <summary>附属文件（det/rec/字典等），非空时按文件逐个下载，忽略 <see cref="Packages"/>。</summary>
    public IReadOnlyList<ModelFile> Files { get; init; } = [];

    /// <summary>推荐项：同一系列里引导用户优先安装的档位，界面显示「推荐」标签。缺省为不推荐。</summary>
    public bool Recommended { get; init; }

    /// <summary>
    /// 随包分发：权重随安装包一起发布，首次启动时从 <c>{App}/bundled-models</c> 复制到模型目录，
    /// 不需要联网下载。缺省为按需下载。
    /// </summary>
    public bool Bundled { get; init; }

    /// <summary>模型许可名称（清单 <c>license</c>，如 <c>Apache-2.0</c>）；「关于」页与导出清单据此提示使用限制。</summary>
    public string? License { get; init; }

    /// <summary>许可或模型主页地址（清单 <c>licenseUrl</c>），供用户查看完整条款。</summary>
    public string? LicenseUrl { get; init; }
}

/// <summary>按 RID 分发的模型包；<c>urls</c> 为主地址与备用地址（按顺序回退）。</summary>
public sealed record PackageArtifact(
    string Rid,
    IReadOnlyList<string> Urls,
    long Size,
    string Sha256,
    string Format,
    string Runtime);
