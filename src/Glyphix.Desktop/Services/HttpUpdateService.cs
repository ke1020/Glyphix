using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Glyphix.Ai;
using Glyphix.Core.Configuration;
using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Glyphix.Core.Update;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 更新检查（设计文档 §6.11）：GET 版本清单 <c>update.json</c>，比较版本后返回结果。
/// 清单地址来自构建期 appconfig（<c>links.updateManifest</c>），请求走与下载相同的手动代理。
/// </summary>
/// <remarks>
/// 缓存策略：清单是可变的短文件，浏览器/中间代理缓存旧值会造成「漏报新版本」，
/// 因此请求同时带 <c>Cache-Control: no-cache</c> 与一次性查询参数，每次检查都拿到最新内容；
/// 静默检查（启动）10 分钟内复用结果，手动检查（force）不受节流影响。
/// </remarks>
public sealed class HttpUpdateService : IUpdateService
{
    /// <summary>静默检查的最小间隔：一次启动只查一次，页面重入时不重复打清单。</summary>
    public static readonly TimeSpan AutoCheckInterval = TimeSpan.FromMinutes(10);

    /// <summary>清单请求超时：失败只影响提示文案，不阻塞任何界面操作。</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);

    private const string NotConfiguredKey = "Settings.Update.NotConfigured";
    private const string FailedKey = "Settings.Update.Failed";

    private readonly IAppConfigStore _config;
    private readonly IProxyEndpointProvider _proxy;
    private readonly ILogger<HttpUpdateService> _logger;
    private readonly Func<ProxyEndpoint?, TimeSpan, HttpClient> _httpFactory;

    private DateTimeOffset _lastCheckUtc;
    private UpdateCheckResult? _lastResult;

    public HttpUpdateService(
        IAppConfigStore config,
        IProxyEndpointProvider proxy,
        ILogger<HttpUpdateService> logger)
        : this(config, proxy, logger, static (endpoint, timeout) => CreateHttpClient(endpoint, timeout))
    {
    }

    /// <summary>测试注入点：默认按代理现建 <see cref="HttpClient"/>（检查频率低，无需连接池）。</summary>
    internal HttpUpdateService(
        IAppConfigStore config,
        IProxyEndpointProvider proxy,
        ILogger<HttpUpdateService> logger,
        Func<ProxyEndpoint?, TimeSpan, HttpClient> httpFactory)
    {
        _config = config;
        _proxy = proxy;
        _logger = logger;
        _httpFactory = httpFactory;
    }

    public async Task<UpdateCheckResult> CheckAsync(bool force, CancellationToken token)
    {
        if (AppLinks.ParseUrl(_config.Current.Links.UpdateManifest) is not { } manifestUri)
        {
            _logger.LogDebug("未配置更新清单地址，跳过检查");
            return new UpdateCheckResult(false, null, false, null, NotConfiguredKey);
        }

        if (!force && _lastResult is { } cached && DateTimeOffset.UtcNow - _lastCheckUtc < AutoCheckInterval)
        {
            return cached;
        }

        var result = await QueryAsync(manifestUri, token).ConfigureAwait(false);
        _lastCheckUtc = DateTimeOffset.UtcNow;
        _lastResult = result;
        return result;
    }

    private async Task<UpdateCheckResult> QueryAsync(Uri manifestUri, CancellationToken token)
    {
        var endpoint = await ResolveProxyAsync(token).ConfigureAwait(false);
        var requestUri = WithCacheBuster(manifestUri);

        try
        {
            using var http = _httpFactory(endpoint, RequestTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            request.Headers.TryAddWithoutValidation("User-Agent", $"Glyphix/{AppInfo.Version}");

            using var response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "更新清单返回 {Status}：{Uri}",
                    (int)response.StatusCode,
                    manifestUri);
                return new UpdateCheckResult(true, null, false, null, FailedKey);
            }

            var body = await ReadLimitedAsync(response, token).ConfigureAwait(false);
            if (UpdateManifestParser.Parse(body) is not { } manifest)
            {
                _logger.LogWarning("更新清单无法解析：{Uri}", manifestUri);
                return new UpdateCheckResult(true, null, false, null, FailedKey);
            }

            var isNewer = VersionComparer.IsNewer(manifest.Version, AppInfo.Version);
            _logger.LogInformation(
                "更新清单：最新 {Latest}，当前 {Current}，{State}{Published}",
                manifest.Version,
                AppInfo.Version,
                isNewer ? "有更新" : "已是最新",
                manifest.PublishedAt is { Length: > 0 } published ? $"，发布于 {published}" : string.Empty);

            return new UpdateCheckResult(true, manifest.Version, isNewer, manifest.DownloadUrl, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            // 超时在 HttpClient 里表现为 TaskCanceledException（属于 OperationCanceledException）。
            _logger.LogWarning(ex, "检查更新失败：{Uri}", manifestUri);
            return new UpdateCheckResult(true, null, false, null, FailedKey);
        }
    }

    private async Task<ProxyEndpoint?> ResolveProxyAsync(CancellationToken token)
    {
        try
        {
            return await _proxy.ResolveAsync(token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UriFormatException)
        {
            _logger.LogWarning(ex, "解析代理失败，更新检查直连");
            return null;
        }
    }

    /// <summary>追加一次性查询参数：绕开 CDN / 代理对同名 JSON 的陈旧缓存。</summary>
    private static Uri WithCacheBuster(Uri uri)
    {
        var builder = new UriBuilder(uri);
        var query = builder.Query.TrimStart('?');
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        builder.Query = string.IsNullOrEmpty(query) ? $"t={stamp}" : $"{query}&t={stamp}";
        return builder.Uri;
    }

    /// <summary>按上限读取响应体，避免错误页/超大响应被整段读进内存。</summary>
    private static async Task<string?> ReadLimitedAsync(HttpResponseMessage response, CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var buffer = new char[UpdateManifestParser.MaxLength + 1];
        var read = await reader.ReadBlockAsync(buffer.AsMemory(), token).ConfigureAwait(false);
        return read > UpdateManifestParser.MaxLength ? null : new string(buffer, 0, read);
    }

    private static HttpClient CreateHttpClient(ProxyEndpoint? proxy, TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10)
        };

        if (proxy is { Enabled: true } && proxy.HttpProxy is { } httpProxy)
        {
            handler.Proxy = new WebProxy(httpProxy) { BypassList = [.. proxy.BypassList] };
            handler.UseProxy = true;
        }
        else
        {
            handler.UseProxy = false;
        }

        return new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
    }
}