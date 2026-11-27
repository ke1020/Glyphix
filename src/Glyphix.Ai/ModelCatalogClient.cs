using System.Diagnostics;
using System.Text;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Core.Manifests;
using Microsoft.Extensions.Logging;

namespace Glyphix.Ai;

/// <summary>
/// 模型目录客户端（设计文档 §10.2、§13.3）：
/// 读取 catalog → 逐个拉取引擎/模型清单 → 组装领域描述；支持本地文件、远程清单与离线缓存。
/// </summary>
public sealed class ModelCatalogClient : IModelCatalogClient, ICatalogStatus
{
    private const string CatalogFileName = "catalog.json";

    /// <summary>走代理时清单请求的超时：代理链路首包慢，8 秒会把每次刷新都判成失败。</summary>
    private static readonly TimeSpan ProxyHttpTimeout = TimeSpan.FromSeconds(30);

    private readonly ICatalogSourceProvider _sourceProvider;
    private readonly IProxyEndpointProvider _proxy;
    private readonly AiOptions _options;
    private readonly ILogger<ModelCatalogClient> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ModelCatalogClient(
        ICatalogSourceProvider sourceProvider,
        IProxyEndpointProvider proxy,
        AiOptions options,
        ILogger<ModelCatalogClient> logger)
    {
        _sourceProvider = sourceProvider;
        _proxy = proxy;
        _options = options;
        _logger = logger;
    }

    public string? SourceDescription { get; private set; }

    public bool UsingCache { get; private set; }

    public bool UsingEmbedded { get; private set; }

    public string? LastErrorMessageKey { get; private set; }

    public async Task<IReadOnlyList<EngineDescriptor>> FetchCatalogAsync(CatalogQuery query, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await FetchCoreAsync(query, token).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyList<EngineDescriptor>> FetchCoreAsync(CatalogQuery query, CancellationToken token)
    {
        var fetchWatch = Stopwatch.StartNew();
        var source = await _sourceProvider.ResolveAsync(token).ConfigureAwait(false);
        var isEmbeddedSource = source.LocalPath is { } local && local == CatalogSourceProvider.EmbeddedMarker;

        _logger.LogDebug(
            "清单加载开始：源 {Source}（{Kind}），RID {Rid}，强制刷新 {ForceRefresh}",
            source.Description,
            isEmbeddedSource ? "内置" : source.LocalPath is null ? "远程" : "本地文件",
            query.Rid,
            query.ForceRefresh);

        SourceDescription = isEmbeddedSource ? "embedded" : source.Description;
        UsingCache = false;
        UsingEmbedded = isEmbeddedSource;
        LastErrorMessageKey = null;

        var catalogText = await ReadCatalogAsync(source, query.ForceRefresh, token).ConfigureAwait(false);
        var catalogResult = ManifestParser.ParseCatalog(catalogText);
        if (!catalogResult.IsSuccess)
        {
            LastErrorMessageKey = catalogResult.Errors[0].MessageKey;
            throw new CatalogException(catalogResult.Errors[0].MessageKey, catalogResult.Errors[0].Detail);
        }

        var catalog = catalogResult.Value!;
        var baseDirectory = source.LocalPath is { } path && path != CatalogSourceProvider.EmbeddedMarker
            ? Path.GetDirectoryName(Path.GetFullPath(path))
            : null;

        var enginesText = await ReadRelativeAsync(
            catalog.EnginesManifest, source, baseDirectory, token).ConfigureAwait(false);
        if (enginesText is null)
        {
            LastErrorMessageKey = "Catalog.Error.Unavailable";
            throw new CatalogException("Catalog.Error.Unavailable", catalog.EnginesManifest);
        }

        var enginesResult = ManifestParser.ParseEngines(enginesText);
        if (!enginesResult.IsSuccess)
        {
            LastErrorMessageKey = enginesResult.Errors[0].MessageKey;
            throw new CatalogException(enginesResult.Errors[0].MessageKey, enginesResult.Errors[0].Detail);
        }

        var modelsText = await ReadRelativeAsync(
            catalog.ModelsManifest, source, baseDirectory, token).ConfigureAwait(false);
        if (modelsText is null)
        {
            LastErrorMessageKey = "Catalog.Error.Unavailable";
            throw new CatalogException("Catalog.Error.Unavailable", catalog.ModelsManifest);
        }

        var modelsResult = ManifestParser.ParseModels(modelsText);
        if (!modelsResult.IsSuccess)
        {
            LastErrorMessageKey = modelsResult.Errors[0].MessageKey;
            throw new CatalogException(modelsResult.Errors[0].MessageKey, modelsResult.Errors[0].Detail);
        }

        // 共享运行时（llama.cpp 等）：多个引擎按 runtimeId 复用同一份安装，
        // 旧版 catalog 没有该字段时跳过，仅表现为引擎无运行时。
        var runtimes = new Dictionary<string, RuntimeComponentManifest>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(catalog.RuntimesManifest))
        {
            var runtimesText = await ReadRelativeAsync(
                catalog.RuntimesManifest, source, baseDirectory, token).ConfigureAwait(false);
            if (runtimesText is null)
            {
                LastErrorMessageKey = "Catalog.Error.Unavailable";
                throw new CatalogException("Catalog.Error.Unavailable", catalog.RuntimesManifest);
            }

            var runtimesResult = ManifestParser.ParseRuntimes(runtimesText);
            if (!runtimesResult.IsSuccess)
            {
                LastErrorMessageKey = runtimesResult.Errors[0].MessageKey;
                throw new CatalogException(runtimesResult.Errors[0].MessageKey, runtimesResult.Errors[0].Detail);
            }

            foreach (var runtime in runtimesResult.Value!)
            {
                runtimes[runtime.Id] = runtime;
            }
        }

        var catalogModels = modelsResult.Value!;
        var engines = new List<EngineDescriptor>();
        foreach (var engine in enginesResult.Value!)
        {
            token.ThrowIfCancellationRequested();

            var models = new List<ModelManifest>(engine.Models.Count);
            foreach (var modelId in engine.Models)
            {
                var manifest = catalogModels.FirstOrDefault(
                    m => string.Equals(m.ModelId, modelId, StringComparison.Ordinal));

                if (manifest is null)
                {
                    _logger.LogWarning("模型清单缺失：{ModelId}", modelId);
                    continue;
                }

                models.Add(manifest);
            }

            var descriptor = ManifestParser.ToDescriptor(engine, models, query.Rid, runtimes);
            if (descriptor.RuntimeId is { } runtimeId && descriptor.Runtime is null)
            {
                _logger.LogWarning("共享运行时清单缺失：{RuntimeId}（引擎 {EngineId}）", runtimeId, engine.Id);
            }

            engines.Add(descriptor);
        }

        if (engines.Count == 0)
        {
            LastErrorMessageKey = "Catalog.Error.Empty";
            throw new CatalogException("Catalog.Error.Empty");
        }

        // 国际版构建：清单里同时写着国内镜像与官方地址，这里只保留官方地址。
        if (_options.StripMirrorSources)
        {
            for (var i = 0; i < engines.Count; i++)
            {
                engines[i] = MirrorSources.Strip(engines[i]);
            }

            _logger.LogDebug("国际版构建：已移除 {Count} 个引擎描述中的镜像下载地址", engines.Count);
        }

        // 国内版：GitHub 资源走加速前缀（appconfig downloads.enableGithubProxy）。
        // 放在镜像过滤之后：先剔除 hf-mirror，再决定哪些官方地址需要加速。
        if (_options.GithubProxyPrefix is { Length: > 0 } prefix)
        {
            for (var i = 0; i < engines.Count; i++)
            {
                engines[i] = GithubProxy.Apply(engines[i], prefix);
            }

            _logger.LogDebug("GitHub 下载地址已加加速前缀：{Prefix}（{Count} 个引擎描述）", prefix, engines.Count);
        }

        _logger.LogDebug(
            "清单加载完成：{Engines} 个引擎、{Models} 个模型、{Runtimes} 个共享运行时，耗时 {Elapsed} ms（缓存 {Cache}）",
            engines.Count,
            catalogModels.Count,
            runtimes.Count,
            fetchWatch.ElapsedMilliseconds,
            UsingCache);

        return engines;
    }

    private async Task<string> ReadCatalogAsync(CatalogSource source, bool forceRefresh, CancellationToken token)
    {
        if (source.LocalPath is { } local)
        {
            if (local == CatalogSourceProvider.EmbeddedMarker)
            {
                return EmbeddedCatalog.TryRead(CatalogFileName)
                       ?? throw new CatalogException("Catalog.Error.Unavailable", "embedded catalog missing");
            }

            if (!File.Exists(local))
            {
                throw new CatalogException("Catalog.Error.NotFound", local);
            }

            return await File.ReadAllTextAsync(local, Encoding.UTF8, token).ConfigureAwait(false);
        }

        var cachePath = Path.Combine(_options.CacheDirectory, CatalogFileName);
        if (!forceRefresh && TryReadCache(cachePath, out var cached) && IsUsableCatalog(cached))
        {
            UsingCache = true;
            LastErrorMessageKey = "Catalog.Status.UsingCache";
            return cached;
        }

        if (source.RemoteUri is { } remote)
        {
            var text = await TryFetchAsync(remote, token).ConfigureAwait(false);
            if (text is not null)
            {
                WriteCache(cachePath, text);
                return text;
            }

            _logger.LogWarning("清单拉取失败，尝试缓存/内置清单：{Uri}", remote);

            if (TryReadCache(cachePath, out cached, ignoreAge: true) && IsUsableCatalog(cached))
            {
                UsingCache = true;
                LastErrorMessageKey = "Catalog.Status.UsingCache";
                return cached;
            }

            if (EmbeddedCatalog.TryRead(CatalogFileName) is { } embedded)
            {
                UsingEmbedded = true;
                SourceDescription = "embedded";
                LastErrorMessageKey = "Catalog.Status.UsingEmbedded";
                return embedded;
            }
        }

        throw new CatalogException("Catalog.Error.Unavailable");
    }

    /// <summary>
    /// 旧版本缓存可能是合并前的清单格式（engines[] 索引 + 分文件），解析失败即视为无效缓存，
    /// 避免升级后启动直接报错；无效缓存会继续走远端/内置清单。
    /// </summary>
    private static bool IsUsableCatalog(string json) => ManifestParser.ParseCatalog(json).IsSuccess;

    private async Task<string?> ReadRelativeAsync(
        string relativePath,
        CatalogSource source,
        string? baseDirectory,
        CancellationToken token)
    {
        var embedded = EmbeddedCatalog.TryRead(relativePath);
        if (embedded is not null && source.LocalPath == CatalogSourceProvider.EmbeddedMarker)
        {
            UsingEmbedded = true;
            return embedded;
        }

        if (baseDirectory is not null)
        {
            var localFile = Path.Combine(baseDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(localFile))
            {
                return await File.ReadAllTextAsync(localFile, Encoding.UTF8, token).ConfigureAwait(false);
            }

            return embedded;
        }

        var cachePath = Path.Combine(_options.CacheDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        var url = ManifestParser.ResolveUrl(source.RemoteUri?.ToString(), relativePath);
        if (url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var text = await TryFetchAsync(uri, token).ConfigureAwait(false);
            if (text is not null)
            {
                WriteCache(cachePath, text);
                return text;
            }
        }

        if (TryReadCache(cachePath, out var cached, ignoreAge: true))
        {
            UsingCache = true;
            return cached;
        }

        return embedded;
    }

    private async Task<string?> TryFetchAsync(Uri uri, CancellationToken token)
    {
        try
        {
            var proxy = await _proxy.ResolveAsync(token).ConfigureAwait(false);

            // 清单只有几百 KB，但经代理的首次 DNS + TLS 握手可能十几秒：直连仍用短超时。
            var timeout = proxy is { Enabled: true, HttpProxy: not null } ? ProxyHttpTimeout : _options.HttpTimeout;
            using var client = HttpClientFactory.Create(proxy, timeout);
            return await client.GetStringAsync(uri, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            _logger.LogWarning(ex, "清单 HTTP 请求失败：{Uri}", uri);
            return null;
        }
    }

    private bool TryReadCache(string path, out string text, bool ignoreAge = false)
    {
        text = string.Empty;
        if (!File.Exists(path))
        {
            return false;
        }

        if (!ignoreAge && DateTimeOffset.UtcNow - File.GetLastWriteTimeUtc(path) > _options.CacheMaxAge)
        {
            return false;
        }

        try
        {
            text = File.ReadAllText(path, Encoding.UTF8);
            return true;
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "读取清单缓存失败：{Path}", path);
            return false;
        }
    }

    private void WriteCache(string path, string text)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (IOException ex)
        {
            // 缓存写盘失败只影响下次启动速度，可回退（规范 §14）。
            _logger.LogWarning(ex, "写入清单缓存失败：{Path}", path);
        }
    }
}
