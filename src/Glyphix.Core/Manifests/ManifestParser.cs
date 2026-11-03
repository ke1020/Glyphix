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

    public static ManifestResult<CatalogDocument> ParseCatalog(string json)
    {
        var dto = Deserialize<CatalogDto>(json, out var error);
        if (dto is null)
        {
            return ManifestResult<CatalogDocument>.Fail(error!);
        }

        var errors = new List<ManifestError>();
        CheckSchemaVersion(dto.SchemaVersion, errors);

        if (string.IsNullOrWhiteSpace(dto.DownloadBaseUrl))
        {
            errors.Add(Missing("downloadBaseUrl"));
        }

        if (string.IsNullOrWhiteSpace(dto.Engines))
        {
            errors.Add(Missing("engines"));
        }

        if (string.IsNullOrWhiteSpace(dto.Models))
        {
            errors.Add(Missing("models"));
        }

        var mirrorRules = new List<MirrorRule>();
        foreach (var rule in dto.MirrorRules ?? [])
        {
            if (rule is null || string.IsNullOrWhiteSpace(rule.From) || string.IsNullOrWhiteSpace(rule.To))
            {
                errors.Add(Missing("mirrorRules[].from/to"));
                continue;
            }

            if (!Uri.TryCreate(rule.From, UriKind.Absolute, out _) || !Uri.TryCreate(rule.To, UriKind.Absolute, out _))
            {
                errors.Add(new ManifestError(ManifestErrorCodes.InvalidUrl, "Catalog.Error.InvalidUrl", rule.From));
                continue;
            }

            mirrorRules.Add(new MirrorRule(EnsureTrailingSlash(rule.From), EnsureTrailingSlash(rule.To)));
        }

        if (errors.Count > 0)
        {
            return ManifestResult<CatalogDocument>.Fail([.. errors]);
        }

        return ManifestResult<CatalogDocument>.Ok(new CatalogDocument(
            dto.SchemaVersion!.Value,
            dto.GeneratedAt ?? DateTimeOffset.UnixEpoch,
            dto.DownloadBaseUrl!,
            dto.Mirrors?.Where(m => !string.IsNullOrWhiteSpace(m)).ToArray() ?? [],
            dto.Engines!,
            dto.Models!,
            mirrorRules,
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

    /// <summary>
    /// 解析合并后的模型清单文件（<c>models.json</c>）；非法条目跳过，全部非法时失败。
    /// 传入全局 <paramref name="mirrors"/> 与 <paramref name="mirrorRules"/> 时，为每个包/文件预生成镜像地址。
    /// </summary>
    public static ManifestResult<IReadOnlyList<ModelManifest>> ParseModels(
        string json,
        string? downloadBaseUrl = null,
        IReadOnlyList<string>? mirrors = null,
        IReadOnlyList<MirrorRule>? mirrorRules = null)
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

            var result = ParseModelDto(item, downloadBaseUrl, mirrors, mirrorRules);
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
            RuntimeId = string.IsNullOrWhiteSpace(dto.RuntimeId) ? null : dto.RuntimeId.Trim()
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
        foreach (var item in items ?? [])
        {
            if (item is null
                || string.IsNullOrWhiteSpace(item.Rid)
                || string.IsNullOrWhiteSpace(item.Url)
                || !Uri.TryCreate(item.Url.Trim(), UriKind.Absolute, out _)
                || !Sha256Pattern().IsMatch(item.Sha256 ?? string.Empty)
                || item.Size is < 0)
            {
                continue;
            }

            packages.Add(new RuntimePackageManifest(
                item.Rid.Trim(),
                item.Url.Trim(),
                item.Size ?? 0,
                item.Sha256!.ToLowerInvariant(),
                NormalizeRuntimeFormat(item.Format)));
        }

        return packages;
    }

    private static string NormalizeRuntimeFormat(string? format) =>
        format?.Trim().ToLowerInvariant() switch
        {
            "tar.gz" or "tgz" => "tar.gz",
            _ => "zip"
        };

    public static ManifestResult<ModelManifest> ParseModel(
        string json,
        string? downloadBaseUrl = null,
        IReadOnlyList<string>? mirrors = null,
        IReadOnlyList<MirrorRule>? mirrorRules = null)
    {
        var dto = Deserialize<ModelDto>(json, out var error);
        return dto is null
            ? ManifestResult<ModelManifest>.Fail(error!)
            : ParseModelDto(dto, downloadBaseUrl, mirrors, mirrorRules);
    }

    private static ManifestResult<ModelManifest> ParseModelDto(
        ModelDto dto,
        string? downloadBaseUrl,
        IReadOnlyList<string>? mirrors,
        IReadOnlyList<MirrorRule>? mirrorRules)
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
            if (package is null || string.IsNullOrWhiteSpace(package.Rid) || string.IsNullOrWhiteSpace(package.Url))
            {
                errors.Add(Missing("packages[].rid/url"));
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

            var resolved = ResolveUrl(downloadBaseUrl, package.Url);
            if (resolved is null)
            {
                errors.Add(new ManifestError(ManifestErrorCodes.InvalidUrl, "Catalog.Error.InvalidUrl", package.Url));
                continue;
            }

            packages.Add(new PackageArtifact(
                package.Rid,
                resolved,
                package.Size ?? 0,
                package.Sha256!.ToLowerInvariant(),
                package.Format ?? "zip",
                package.Runtime ?? "unknown",
                MergeMirrors(resolved, downloadBaseUrl, null, mirrors, mirrorRules)));
        }

        var files = new List<ModelFile>();
        foreach (var file in dto.Files ?? [])
        {
            if (file is null || string.IsNullOrWhiteSpace(file.Path) || string.IsNullOrWhiteSpace(file.Url))
            {
                errors.Add(Missing("files[].path/url"));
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

            var url = ResolveUrl(downloadBaseUrl, file.Url);
            if (url is null)
            {
                errors.Add(new ManifestError(ManifestErrorCodes.InvalidUrl, "Catalog.Error.InvalidUrl", file.Url));
                continue;
            }

            files.Add(new ModelFile(
                path,
                url,
                file.Size ?? 0,
                string.IsNullOrWhiteSpace(file.Sha256) ? null : file.Sha256.ToLowerInvariant(),
                string.IsNullOrWhiteSpace(file.Transform) ? null : file.Transform.Trim(),
                MergeMirrors(url, downloadBaseUrl, file.Mirrors, mirrors, mirrorRules)));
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
            Files = files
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
                package?.Url ?? string.Empty,
                manifest.Languages,
                manifest.Requirements,
                [.. manifest.Packages.Select(p => p.Rid).Distinct(StringComparer.OrdinalIgnoreCase)])
            {
                DescriptionKey = manifest.DescriptionKey,
                DisplayNameKey = manifest.DisplayNameKey,
                Files = manifest.Files,
                DownloadMirrors = package?.Mirrors ?? []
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
            Runtime = engine.RuntimeId is { } runtimeId
                      && runtimes is not null
                      && runtimes.TryGetValue(runtimeId, out var runtimeManifest)
                ? new RuntimeComponentDescriptor(
                    runtimeManifest.Id,
                    runtimeManifest.Kind,
                    runtimeManifest.Version,
                    runtimeManifest.DisplayNameKey,
                    [.. runtimeManifest.Packages.Select(static p =>
                        new EngineRuntimePackage(p.Rid, p.Url, p.Size, p.Sha256, p.Format))])
                : null
        };
    }

    /// <summary>
    /// 全局镜像推导：对任意下载地址（含 HuggingFace 等第三方绝对地址）生成备用地址列表。
    /// 规则按 <c>mirrorRules</c> 前缀替换；<c>downloadBaseUrl</c> 同源地址再按 <c>mirrors</c> 替换前缀。
    /// </summary>
    public static IReadOnlyList<string> BuildMirrors(
        string url,
        string? downloadBaseUrl,
        IReadOnlyList<string>? mirrors,
        IReadOnlyList<MirrorRule>? mirrorRules)
    {
        var candidates = new List<string>();
        if (string.IsNullOrWhiteSpace(url))
        {
            return candidates;
        }

        foreach (var rule in mirrorRules ?? [])
        {
            var from = EnsureTrailingSlash(rule.From);
            if (!url.StartsWith(from, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Add(ResolveUrl(EnsureTrailingSlash(rule.To), url[from.Length..]));
        }

        if (!string.IsNullOrWhiteSpace(downloadBaseUrl))
        {
            var primary = EnsureTrailingSlash(downloadBaseUrl);
            if (url.StartsWith(primary, StringComparison.OrdinalIgnoreCase))
            {
                var relative = url[primary.Length..];
                foreach (var mirror in mirrors ?? [])
                {
                    Add(ResolveUrl(mirror, relative));
                }
            }
        }

        return candidates;

        void Add(string? candidate)
        {
            if (candidate is not null &&
                !string.Equals(candidate, url, StringComparison.Ordinal) &&
                !candidates.Contains(candidate, StringComparer.Ordinal))
            {
                candidates.Add(candidate);
            }
        }
    }

    /// <summary>合并清单内声明的镜像与全局镜像，并按出现顺序去重。</summary>
    private static IReadOnlyList<string> MergeMirrors(
        string url,
        string? downloadBaseUrl,
        IReadOnlyList<string>? declared,
        IReadOnlyList<string>? mirrors,
        IReadOnlyList<MirrorRule>? mirrorRules)
    {
        var result = new List<string>();

        foreach (var mirror in declared ?? [])
        {
            Add(ResolveUrl(downloadBaseUrl, mirror));
        }

        foreach (var mirror in BuildMirrors(url, downloadBaseUrl, mirrors, mirrorRules))
        {
            Add(mirror);
        }

        return result;

        void Add(string? candidate)
        {
            if (candidate is not null &&
                !string.Equals(candidate, url, StringComparison.Ordinal) &&
                !result.Contains(candidate, StringComparer.Ordinal))
            {
                result.Add(candidate);
            }
        }
    }

    private static string EnsureTrailingSlash(string value)
    {
        var trimmed = value.Trim();
        return trimmed.EndsWith('/') ? trimmed : trimmed + "/";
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

    /// <summary>相对地址基于 downloadBaseUrl 解析；绝对地址直接使用。</summary>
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

    /// <summary>镜像回退：把主源基地址替换为镜像基地址（设计文档 §7.2）。</summary>
    public static string? ApplyMirror(string? primaryUrl, string? primaryBaseUrl, string mirrorBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(primaryUrl) || string.IsNullOrWhiteSpace(primaryBaseUrl))
        {
            return null;
        }

        var normalizedPrimary = primaryBaseUrl.EndsWith('/') ? primaryBaseUrl : primaryBaseUrl + "/";
        if (!primaryUrl.StartsWith(normalizedPrimary, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var relative = primaryUrl[normalizedPrimary.Length..];
        return ResolveUrl(mirrorBaseUrl, relative);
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
        public string? DownloadBaseUrl { get; set; }
        public List<string>? Mirrors { get; set; }
        public string? Engines { get; set; }
        public string? Models { get; set; }
        public string? Runtimes { get; set; }
        public List<MirrorRuleDto?>? MirrorRules { get; set; }
    }

    private sealed class MirrorRuleDto
    {
        public string? From { get; set; }
        public string? To { get; set; }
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
    }

    private sealed class RuntimePackageDto
    {
        public string? Rid { get; set; }
        public string? Url { get; set; }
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
        public List<string>? Languages { get; set; }
        public RequirementsDto? Requirements { get; set; }
        public List<PackageDto>? Packages { get; set; }
        public List<ModelFileDto?>? Files { get; set; }
    }

    private sealed class ModelFileDto
    {
        public string? Path { get; set; }
        public string? Url { get; set; }
        public long? Size { get; set; }
        public string? Sha256 { get; set; }
        public string? Transform { get; set; }
        public List<string>? Mirrors { get; set; }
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
        public string? Url { get; set; }
        public long? Size { get; set; }
        public string? Sha256 { get; set; }
        public string? Format { get; set; }
        public string? Runtime { get; set; }
    }
}
