using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Glyphix.Core.Domain;

namespace Glyphix.Core.Manifests;

/// <summary>
/// JSON 清单解析（设计文档 §7.2、§9.1）。纯函数，不读写文件；文件/网络由 Glyphix.Ai 负责。
/// DTO 与领域模型分离，DTO 不泄漏到 ViewModel。
/// </summary>
public static partial class ManifestParser
{
    /// <summary>当前应用支持的清单 Schema 版本；更高版本拒绝加载（设计文档 §13.3）。</summary>
    public const int SupportedSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[a-fA-F0-9]{64}$")]
    private static partial Regex Sha256Pattern();

    /// <summary>运行时后端标识：小写字母数字开头，允许 <c>. + _ -</c>（如 <c>cuda-12.4</c>、<c>rocm-10.0</c>）。</summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9.+_-]*$")]
    private static partial Regex BackendPattern();

    public static ManifestResult<CatalogDocument> ParseCatalog(string json)
    {
        var dto = Deserialize<CatalogDto>(json, out var error);
        if (dto is null)
        {
            return ManifestResult<CatalogDocument>.Fail(error!);
        }

        var errors = new List<ManifestError>();
        CheckSchemaVersion(dto.SchemaVersion, errors);

        if (string.IsNullOrWhiteSpace(dto.Engines))
        {
            errors.Add(Missing("engines"));
        }

        if (string.IsNullOrWhiteSpace(dto.Models))
        {
            errors.Add(Missing("models"));
        }

        if (errors.Count > 0)
        {
            return ManifestResult<CatalogDocument>.Fail([.. errors]);
        }

        return ManifestResult<CatalogDocument>.Ok(new CatalogDocument(
            dto.SchemaVersion!.Value,
            dto.GeneratedAt ?? DateTimeOffset.UnixEpoch,
            dto.Engines!,
            dto.Models!,
            string.IsNullOrWhiteSpace(dto.Runtimes) ? null : dto.Runtimes.Trim()));
    }

    /// <summary>解析合并后的引擎清单文件（<c>engines.json</c>）；非法条目跳过，全部非法时失败。</summary>
    public static ManifestResult<IReadOnlyList<EngineManifest>> ParseEngines(string json)
    {
        var dto = Deserialize<EnginesFileDto>(json, out var error);
        if (dto is null)
        {
            return ManifestResult<IReadOnlyList<EngineManifest>>.Fail(error!);
        }

        var errors = new List<ManifestError>();
        CheckSchemaVersion(dto.SchemaVersion, errors);
        if (dto.Engines is not { Count: > 0 })
        {
            errors.Add(Missing("engines"));
        }

        if (errors.Count > 0)
        {
            return ManifestResult<IReadOnlyList<EngineManifest>>.Fail([.. errors]);
        }

        var engines = new List<EngineManifest>(dto.Engines!.Count);
        var itemErrors = new List<ManifestError>();
        foreach (var item in dto.Engines)
        {
            if (item is null)
            {
                continue;
            }

            var result = ParseEngineDto(item);
            if (result.IsSuccess)
            {
                engines.Add(result.Value!);
            }
            else
            {
                itemErrors.AddRange(result.Errors);
            }
        }

        if (engines.Count > 0)
        {
            return ManifestResult<IReadOnlyList<EngineManifest>>.Ok(engines);
        }

        return ManifestResult<IReadOnlyList<EngineManifest>>.Fail(
            itemErrors.Count > 0 ? [.. itemErrors] : [Missing("engines")]);
    }

    /// <summary>解析合并后的模型清单文件（<c>models.json</c>）；非法条目跳过，全部非法时失败。</summary>
    public static ManifestResult<IReadOnlyList<ModelManifest>> ParseModels(string json)
    {
        var dto = Deserialize<ModelsFileDto>(json, out var error);
        if (dto is null)
        {
            return ManifestResult<IReadOnlyList<ModelManifest>>.Fail(error!);
        }

        var errors = new List<ManifestError>();
        CheckSchemaVersion(dto.SchemaVersion, errors);
        if (dto.Models is not { Count: > 0 })
        {
            errors.Add(Missing("models"));
        }

        if (errors.Count > 0)
        {
            return ManifestResult<IReadOnlyList<ModelManifest>>.Fail([.. errors]);
        }

        var models = new List<ModelManifest>(dto.Models!.Count);
        var itemErrors = new List<ManifestError>();
        foreach (var item in dto.Models)
        {
            if (item is null)
            {
                continue;
            }

            var result = ParseModelDto(item);
            if (result.IsSuccess)
            {
                models.Add(result.Value!);
            }
            else
            {
                itemErrors.AddRange(result.Errors);
            }
        }

        if (models.Count > 0)
        {
            return ManifestResult<IReadOnlyList<ModelManifest>>.Ok(models);
        }

        return ManifestResult<IReadOnlyList<ModelManifest>>.Fail(
            itemErrors.Count > 0 ? [.. itemErrors] : [Missing("models")]);
    }

    public static ManifestResult<EngineManifest> ParseEngine(string json)
    {
        var dto = Deserialize<EngineDto>(json, out var error);
        return dto is null ? ManifestResult<EngineManifest>.Fail(error!) : ParseEngineDto(dto);
    }

    private static ManifestResult<EngineManifest> ParseEngineDto(EngineDto dto)
    {
        var errors = new List<ManifestError>();
        CheckSchemaVersion(dto.SchemaVersion, errors);

        if (string.IsNullOrWhiteSpace(dto.Id) || !IdPattern().IsMatch(dto.Id))
        {
            errors.Add(new ManifestError(ManifestErrorCodes.InvalidId, "Catalog.Error.InvalidId", dto.Id ?? "null"));
        }

        if (string.IsNullOrWhiteSpace(dto.DisplayNameKey))
        {
            errors.Add(Missing("displayNameKey"));
        }

        if (string.IsNullOrWhiteSpace(dto.Version))
        {
            errors.Add(Missing("version"));
        }

        if (dto.SupportedRids is not { Count: > 0 })
        {
            errors.Add(Missing("supportedRids"));
        }

        if (dto.Models is not { Count: > 0 })
        {
            errors.Add(Missing("models"));
        }

        // runtimeId 可选：只允许声明小写 id，指向 runtimes.json 中的共享运行时。
        if (!string.IsNullOrWhiteSpace(dto.RuntimeId) && !IdPattern().IsMatch(dto.RuntimeId.Trim()))
        {
            errors.Add(new ManifestError(ManifestErrorCodes.InvalidId, "Catalog.Error.InvalidId", dto.RuntimeId));
        }

        if (errors.Count > 0)
        {
            return ManifestResult<EngineManifest>.Fail([.. errors]);
        }

        var capabilities = new List<EngineCapability>();
        foreach (var name in dto.Capabilities ?? [])
        {
            if (Enum.TryParse<EngineCapability>(name, ignoreCase: true, out var capability) &&
                !capabilities.Contains(capability))
            {
                capabilities.Add(capability);
            }
        }

        var runtimeKind = Enum.TryParse<EngineRuntimeKind>(dto.RuntimeKind, ignoreCase: true, out var parsedRuntime)
            ? parsedRuntime
            : EngineRuntimeKind.NativeCpu;

        var distribution = Enum.TryParse<EngineDistribution>(dto.Distribution, ignoreCase: true, out var parsedDistribution)
            ? parsedDistribution
            : EngineDistribution.OnDemand;

        var manifest = new EngineManifest(
            dto.SchemaVersion!.Value,
            dto.Id!,
            dto.DisplayNameKey!,
            dto.Version!,
            runtimeKind,
            capabilities,
            [.. dto.SupportedRids!],
            [.. dto.Models!],
            new EngineParameterDefaults(dto.Defaults?.Language, dto.Defaults?.PreserveLayout))
        {
            ParameterSize = dto.ParameterSize,
            Distribution = distribution,
            Adapter = string.IsNullOrWhiteSpace(dto.Adapter) ? null : dto.Adapter.Trim(),
            RuntimeId = string.IsNullOrWhiteSpace(dto.RuntimeId) ? null : dto.RuntimeId.Trim(),
            Auxiliary = dto.Auxiliary ?? false
        };

        return ManifestResult<EngineManifest>.Ok(manifest);
    }

    /// <summary>
    /// 解析共享运行时清单（<c>runtimes.json</c>）：非法运行时与非法包逐项跳过。
    /// </summary>
    public static ManifestResult<IReadOnlyList<RuntimeComponentManifest>> ParseRuntimes(string json)
    {
        var dto = Deserialize<RuntimesDto>(json, out var error);
        if (dto is null)
        {
            return ManifestResult<IReadOnlyList<RuntimeComponentManifest>>.Fail(error!);
        }

        var errors = new List<ManifestError>();
        CheckSchemaVersion(dto.SchemaVersion, errors);

        if (dto.Runtimes is not { Count: > 0 })
        {
            errors.Add(Missing("runtimes"));
        }

        if (errors.Count > 0)
        {
            return ManifestResult<IReadOnlyList<RuntimeComponentManifest>>.Fail([.. errors]);
        }

        var runtimes = new List<RuntimeComponentManifest>();
        foreach (var item in dto.Runtimes!)
        {
            if (item is null
                || string.IsNullOrWhiteSpace(item.Id)
                || !IdPattern().IsMatch(item.Id)
                || string.IsNullOrWhiteSpace(item.Kind)
                || string.IsNullOrWhiteSpace(item.Version))
            {
                continue;
            }

            var packages = ParseRuntimePackages(item.Packages);
            if (packages.Count == 0)
            {
                continue;
            }

            runtimes.Add(new RuntimeComponentManifest(
                item.Id.Trim(),
                item.Kind.Trim(),
                item.Version.Trim(),
                string.IsNullOrWhiteSpace(item.DisplayNameKey) ? null : item.DisplayNameKey.Trim(),
                packages));
        }

        return runtimes.Count == 0
            ? ManifestResult<IReadOnlyList<RuntimeComponentManifest>>.Fail(Missing("runtimes"))
            : ManifestResult<IReadOnlyList<RuntimeComponentManifest>>.Ok(runtimes);
    }

    private static List<RuntimePackageManifest> ParseRuntimePackages(List<RuntimePackageDto?>? items)
    {
        var packages = new List<RuntimePackageManifest>();
        // 同一 RID 可以有多个后端变体，但同一个 (rid, backend) 只能出现一次：后到的忽略，避免静默覆盖。
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items ?? [])
        {
            if (item is null
                || string.IsNullOrWhiteSpace(item.Rid)
                || !TryNormalizeUrls(item.Urls, out var urls)
                || !Sha256Pattern().IsMatch(item.Sha256 ?? string.Empty)
                || item.Size is < 0)
            {
                continue;
            }

            var backend = string.IsNullOrWhiteSpace(item.Backend)
                ? "cpu"
                : item.Backend.Trim().ToLowerInvariant();
            if (!BackendPattern().IsMatch(backend))
            {
                continue;
            }

            if (!seen.Add($"{item.Rid.Trim()}/{backend}"))
            {
                continue;
            }

            packages.Add(new RuntimePackageManifest(
                item.Rid.Trim(),
                urls,
                item.Size ?? 0,
                item.Sha256!.ToLowerInvariant(),
                NormalizeRuntimeFormat(item.Format),
                backend)
            {
                Libraries = ParseRuntimeLibraries(item.Libraries)
            });
        }

        return packages;
    }

    /// <summary>解析附属包（CUDA 运行库等）：与主包同一套校验，非法条目跳过。</summary>
    private static List<RuntimePackageLibraryManifest> ParseRuntimeLibraries(List<RuntimePackageLibraryDto?>? items)
    {
        var libraries = new List<RuntimePackageLibraryManifest>();
        foreach (var item in items ?? [])
        {
            if (item is null
                || !TryNormalizeUrls(item.Urls, out var urls)
                || !Sha256Pattern().IsMatch(item.Sha256 ?? string.Empty)
                || item.Size is < 0)
            {
                continue;
            }

            libraries.Add(new RuntimePackageLibraryManifest(
                urls,
                item.Size ?? 0,
                item.Sha256!.ToLowerInvariant(),
                NormalizeRuntimeFormat(item.Format)));
        }

        return libraries;
    }

    private static string NormalizeRuntimeFormat(string? format) =>
        format?.Trim().ToLowerInvariant() switch
        {
            "tar.gz" or "tgz" => "tar.gz",
            _ => "zip"
        };

    public static ManifestResult<ModelManifest> ParseModel(string json)
    {
        var dto = Deserialize<ModelDto>(json, out var error);
        return dto is null
            ? ManifestResult<ModelManifest>.Fail(error!)
            : ParseModelDto(dto);
    }

    private static ManifestResult<ModelManifest> ParseModelDto(ModelDto dto)
    {
        var errors = new List<ManifestError>();
        CheckSchemaVersion(dto.SchemaVersion, errors);

        if (string.IsNullOrWhiteSpace(dto.ModelId) || !IdPattern().IsMatch(dto.ModelId))
        {
            errors.Add(new ManifestError(ManifestErrorCodes.InvalidId, "Catalog.Error.InvalidId", dto.ModelId ?? "null"));
        }

        if (string.IsNullOrWhiteSpace(dto.EngineId) || !IdPattern().IsMatch(dto.EngineId))
        {
            errors.Add(new ManifestError(ManifestErrorCodes.InvalidId, "Catalog.Error.InvalidId", dto.EngineId ?? "null"));
        }

        if (string.IsNullOrWhiteSpace(dto.Version))
        {
            errors.Add(Missing("version"));
        }

        if (dto.Languages is not { Count: > 0 })
        {
            errors.Add(Missing("languages"));
        }

        if (dto.Packages is not { Count: > 0 } && dto.Files is not { Count: > 0 })
        {
            errors.Add(Missing("packages/files"));
        }

        var packages = new List<PackageArtifact>();
        foreach (var package in dto.Packages ?? [])
        {
            if (package is null || string.IsNullOrWhiteSpace(package.Rid))
            {
                errors.Add(Missing("packages[].rid/urls"));
                continue;
            }

            if (!Sha256Pattern().IsMatch(package.Sha256 ?? string.Empty))
            {
                errors.Add(new ManifestError(
                    ManifestErrorCodes.InvalidSha256,
                    "Catalog.Error.InvalidSha256",
                    $"{dto.ModelId}:{package.Rid}"));
                continue;
            }

            if (!TryNormalizeUrls(package.Urls, out var packageUrls))
            {
                errors.Add(new ManifestError(
                    ManifestErrorCodes.InvalidUrl,
                    "Catalog.Error.InvalidUrl",
                    $"{dto.ModelId}:{package.Rid}"));
                continue;
            }

            packages.Add(new PackageArtifact(
                package.Rid,
                packageUrls,
                package.Size ?? 0,
                package.Sha256!.ToLowerInvariant(),
                package.Format ?? "zip",
                package.Runtime ?? "unknown"));
        }

        var files = new List<ModelFile>();
        foreach (var file in dto.Files ?? [])
        {
            if (file is null || string.IsNullOrWhiteSpace(file.Path))
            {
                errors.Add(Missing("files[].path/urls"));
                continue;
            }

            var path = NormalizeRelativePath(file.Path);
            if (path is null)
            {
                errors.Add(Missing("files[].path"));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(file.Sha256) && !Sha256Pattern().IsMatch(file.Sha256))
            {
                errors.Add(new ManifestError(
                    ManifestErrorCodes.InvalidSha256,
                    "Catalog.Error.InvalidSha256",
                    $"{dto.ModelId}:{path}"));
                continue;
            }

            if (!TryNormalizeUrls(file.Urls, out var fileUrls))
            {
                errors.Add(new ManifestError(
                    ManifestErrorCodes.InvalidUrl,
                    "Catalog.Error.InvalidUrl",
                    $"{dto.ModelId}:{path}"));
                continue;
            }

            files.Add(new ModelFile(
                path,
                fileUrls,
                file.Size ?? 0,
                string.IsNullOrWhiteSpace(file.Sha256) ? null : file.Sha256.ToLowerInvariant(),
                string.IsNullOrWhiteSpace(file.Transform) ? null : file.Transform.Trim()));
        }

        if (errors.Count > 0)
        {
            return ManifestResult<ModelManifest>.Fail([.. errors]);
        }

        var requirements = new ModelRequirements(
            dto.Requirements?.MinimumRamBytes ?? 0,
            dto.Requirements?.RequiresAvx2 ?? false,
            dto.Requirements?.MinimumGpuVram,
            dto.Requirements?.MinimumMacOSVersion);

        return ManifestResult<ModelManifest>.Ok(new ModelManifest(
            dto.SchemaVersion!.Value,
            dto.ModelId!,
            dto.EngineId!,
            dto.Version!,
            [.. dto.Languages!],
            requirements,
            packages)
        {
            DescriptionKey = dto.DescriptionKey,
            DisplayNameKey = dto.DisplayNameKey,
            Files = files,
            Recommended = dto.Recommended ?? false,
            Bundled = dto.Bundled ?? false,
            License = dto.License,
            LicenseUrl = dto.LicenseUrl
        });
    }

    /// <summary>把引擎清单与模型清单组装为领域描述，只保留目标 RID 的包信息。</summary>
    public static EngineDescriptor ToDescriptor(
        EngineManifest engine,
        IReadOnlyList<ModelManifest> models,
        string rid,
        IReadOnlyDictionary<string, RuntimeComponentManifest>? runtimes = null)
    {
        var descriptors = new List<ModelDescriptor>();
        foreach (var modelId in engine.Models)
        {
            var manifest = models.FirstOrDefault(m => string.Equals(m.ModelId, modelId, StringComparison.Ordinal));
            if (manifest is null)
            {
                continue;
            }

            var package = manifest.Packages.FirstOrDefault(
                p => string.Equals(p.Rid, rid, StringComparison.OrdinalIgnoreCase));

            descriptors.Add(new ModelDescriptor(
                manifest.ModelId,
                manifest.EngineId,
                manifest.Version,
                package?.Size ?? manifest.Files.Sum(static file => file.Size),
                package?.Sha256 ?? string.Empty,
                package?.Urls ?? [],
                manifest.Languages,
                manifest.Requirements,
                [.. manifest.Packages.Select(p => p.Rid).Distinct(StringComparer.OrdinalIgnoreCase)])
            {
                DescriptionKey = manifest.DescriptionKey,
                DisplayNameKey = manifest.DisplayNameKey,
                Files = manifest.Files,
                Recommended = manifest.Recommended,
                Bundled = manifest.Bundled,
                License = manifest.License,
                LicenseUrl = manifest.LicenseUrl
            });
        }

        var flags = engine.Capabilities.Aggregate(EngineCapability.None, static (acc, item) => acc | item);

        return new EngineDescriptor(
            engine.Id,
            engine.DisplayNameKey,
            engine.Version,
            flags,
            descriptors,
            engine.RuntimeKind,
            engine.SupportedRids)
        {
            ParameterSize = engine.ParameterSize,
            Distribution = engine.Distribution,
            Defaults = engine.Defaults,
            Adapter = engine.Adapter,
            RuntimeId = engine.RuntimeId,
            Auxiliary = engine.Auxiliary,
            Runtime = engine.RuntimeId is { } runtimeId
                      && runtimes is not null
                      && runtimes.TryGetValue(runtimeId, out var runtimeManifest)
                ? new RuntimeComponentDescriptor(
                    runtimeManifest.Id,
                    runtimeManifest.Kind,
                    runtimeManifest.Version,
                    runtimeManifest.DisplayNameKey,
                    [.. runtimeManifest.Packages.Select(static p =>
                        new EngineRuntimePackage(p.Rid, p.Urls, p.Size, p.Sha256, p.Format, p.Backend)
                        {
                            Libraries = [.. p.Libraries.Select(static l =>
                                new EngineRuntimeLibrary(l.Urls, l.Size, l.Sha256, l.Format))]
                        })])
                : null
        };
    }

    /// <summary>清单内的下载地址必须是绝对 URL；相对地址视为非法条目。</summary>
    private static bool TryResolveAbsoluteUrl(string? url, out string resolved)
    {
        if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var absolute))
        {
            resolved = absolute.ToString();
            return true;
        }

        resolved = string.Empty;
        return false;
    }

    /// <summary>
    /// 规范化清单中的下载地址数组：逐个校验绝对地址，丢弃非法项并按出现顺序去重；
    /// 一个可用地址都没有时返回 false（该包/文件按非法条目处理）。
    /// </summary>
    private static bool TryNormalizeUrls(IReadOnlyList<string>? urls, out IReadOnlyList<string> normalized)
    {
        var result = new List<string>();
        foreach (var url in urls ?? [])
        {
            if (TryResolveAbsoluteUrl(url, out var resolved)
                && !result.Contains(resolved, StringComparer.Ordinal))
            {
                result.Add(resolved);
            }
        }

        normalized = result;
        return result.Count > 0;
    }

    /// <summary>规范化清单中的相对路径；拒绝绝对路径、盘符与目录穿越。</summary>
    private static string? NormalizeRelativePath(string path)
    {
        var normalized = path.Replace('\\', '/').Trim();
        if (normalized.Length == 0 || normalized.StartsWith('/') || normalized.Contains(':'))
        {
            return null;
        }

        var segments = normalized.Split('/');
        return segments.Any(static segment => segment.Length == 0 || segment is "." or "..")
            ? null
            : string.Join('/', segments);
    }

    /// <summary>相对地址基于 <paramref name="baseUrl"/> 解析；绝对地址直接使用。</summary>
    public static string? ResolveUrl(string? baseUrl, string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute))
        {
            return absolute.ToString();
        }

        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return null;
        }

        var normalized = baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/";
        return Uri.TryCreate(new Uri(normalized, UriKind.Absolute), url, out var combined)
            ? combined.ToString()
            : null;
    }

    private static void CheckSchemaVersion(int? schemaVersion, List<ManifestError> errors)
    {
        if (schemaVersion is null)
        {
            errors.Add(Missing("schemaVersion"));
            return;
        }

        if (schemaVersion > SupportedSchemaVersion)
        {
            errors.Add(new ManifestError(
                ManifestErrorCodes.SchemaTooNew,
                "Catalog.Error.SchemaTooNew",
                schemaVersion.Value.ToString()));
        }
    }

    private static ManifestError Missing(string field) =>
        new(ManifestErrorCodes.MissingField, "Catalog.Error.MissingField", field);

    private static T? Deserialize<T>(string json, out ManifestError? error)
        where T : class
    {
        try
        {
            var value = JsonSerializer.Deserialize<T>(json, JsonOptions);
            if (value is null)
            {
                error = new ManifestError(ManifestErrorCodes.InvalidJson, "Catalog.Error.InvalidJson", "empty");
                return null;
            }

            error = null;
            return value;
        }
        catch (JsonException ex)
        {
            error = new ManifestError(ManifestErrorCodes.InvalidJson, "Catalog.Error.InvalidJson", ex.Message);
            return null;
        }
    }

    // ===== JSON DTO：字段全部可空以支持缺字段容错 =====

    private sealed class CatalogDto
    {
        public int? SchemaVersion { get; set; }
        public DateTimeOffset? GeneratedAt { get; set; }
        public string? Engines { get; set; }
        public string? Models { get; set; }
        public string? Runtimes { get; set; }
    }

    private sealed class EnginesFileDto
    {
        public int? SchemaVersion { get; set; }
        public List<EngineDto?>? Engines { get; set; }
    }

    private sealed class ModelsFileDto
    {
        public int? SchemaVersion { get; set; }
        public List<ModelDto?>? Models { get; set; }
    }

    private sealed class RuntimesDto
    {
        public int? SchemaVersion { get; set; }
        public List<RuntimeItemDto?>? Runtimes { get; set; }
    }

    private sealed class RuntimeItemDto
    {
        public string? Id { get; set; }
        public string? Kind { get; set; }
        public string? Version { get; set; }
        public string? DisplayNameKey { get; set; }
        public List<RuntimePackageDto?>? Packages { get; set; }
    }

    private sealed class EngineDto
    {
        public int? SchemaVersion { get; set; }
        public string? Id { get; set; }
        public string? DisplayNameKey { get; set; }
        public string? Version { get; set; }
        public string? RuntimeKind { get; set; }
        public List<string>? Capabilities { get; set; }
        public List<string>? SupportedRids { get; set; }
        public List<string>? Models { get; set; }
        public EngineDefaultsDto? Defaults { get; set; }
        public string? ParameterSize { get; set; }
        public string? Distribution { get; set; }
        public string? Adapter { get; set; }
        public string? RuntimeId { get; set; }
        public bool? Auxiliary { get; set; }
    }

    private sealed class RuntimePackageDto
    {
        public string? Rid { get; set; }
        public string? Backend { get; set; }
        public List<string>? Urls { get; set; }
        public long? Size { get; set; }
        public string? Sha256 { get; set; }
        public string? Format { get; set; }
        public List<RuntimePackageLibraryDto?>? Libraries { get; set; }
    }

    private sealed class RuntimePackageLibraryDto
    {
        public List<string>? Urls { get; set; }
        public long? Size { get; set; }
        public string? Sha256 { get; set; }
        public string? Format { get; set; }
    }

    private sealed class EngineDefaultsDto
    {
        public string? Language { get; set; }
        public bool? PreserveLayout { get; set; }
    }

    private sealed class ModelDto
    {
        public int? SchemaVersion { get; set; }
        public string? ModelId { get; set; }
        public string? EngineId { get; set; }
        public string? Version { get; set; }
        public string? DescriptionKey { get; set; }
        public string? DisplayNameKey { get; set; }

        /// <summary>清单可选字段 <c>recommended</c>：标记系列内的推荐档位。</summary>
        public bool? Recommended { get; set; }

        /// <summary>清单可选字段 <c>bundled</c>：权重随安装包分发。</summary>
        public bool? Bundled { get; set; }

        /// <summary>清单可选字段 <c>license</c>：模型许可名称（如 Apache-2.0）。</summary>
        public string? License { get; set; }

        /// <summary>清单可选字段 <c>licenseUrl</c>：许可或模型主页地址。</summary>
        public string? LicenseUrl { get; set; }

        public List<string>? Languages { get; set; }
        public RequirementsDto? Requirements { get; set; }
        public List<PackageDto>? Packages { get; set; }
        public List<ModelFileDto?>? Files { get; set; }
    }

    private sealed class ModelFileDto
    {
        public string? Path { get; set; }
        public List<string>? Urls { get; set; }
        public long? Size { get; set; }
        public string? Sha256 { get; set; }
        public string? Transform { get; set; }
    }

    private sealed class RequirementsDto
    {
        public long? MinimumRamBytes { get; set; }
        public bool? RequiresAvx2 { get; set; }
        public string? MinimumGpuVram { get; set; }
        public string? MinimumMacOSVersion { get; set; }
    }

    private sealed class PackageDto
    {
        public string? Rid { get; set; }
        public List<string>? Urls { get; set; }
        public long? Size { get; set; }
        public string? Sha256 { get; set; }
        public string? Format { get; set; }
        public string? Runtime { get; set; }
    }
}
