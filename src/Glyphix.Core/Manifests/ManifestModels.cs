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
    string DownloadBaseUrl,
    IReadOnlyList<string> Mirrors,
    string EnginesManifest,
    string ModelsManifest,
    IReadOnlyList<MirrorRule> MirrorRules,
    string? RuntimesManifest = null);

/// <summary>
/// 全局镜像规则：把以 <see cref="From"/> 开头的下载地址改写到 <see cref="To"/>，
/// 使 <c>downloadBaseUrl</c> / <c>mirrors</c> 之外的第三方源（如 HuggingFace）也能走镜像。
/// </summary>
public sealed record MirrorRule(string From, string To);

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
}

/// <summary>runtimes.json 中的共享运行时：多个引擎可引用同一 id。</summary>
public sealed record RuntimeComponentManifest(
    string Id,
    string Kind,
    string Version,
    string? DisplayNameKey,
    IReadOnlyList<RuntimePackageManifest> Packages);

/// <summary>运行时包清单项：<c>format</c> 支持 <c>zip</c> / <c>tar.gz</c>。</summary>
public sealed record RuntimePackageManifest(string Rid, string Url, long Size, string Sha256, string Format);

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
}

public sealed record PackageArtifact(
    string Rid,
    string Url,
    long Size,
    string Sha256,
    string Format,
    string Runtime,
    IReadOnlyList<string> Mirrors);
