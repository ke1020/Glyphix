using System.Net;
using System.Text;
using Glyphix.Ai;
using Glyphix.Core.Configuration;
using Glyphix.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Glyphix.Tests;

/// <summary>更新检查：清单命中/未配置/网络失败、缓存绕行请求头、静默节流与代理透传。</summary>
public sealed class HttpUpdateServiceTests
{
    private const string ManifestUrl = "https://updates.example.com/update.json";

    [Fact]
    public async Task CheckAsync_NewerVersion_ReturnsDownloadUrlAndBustsCache()
    {
        var (service, handler) = Create(
            body: """
            { "version": "99.0.0", "downloadUrl": "https://example.com/app.zip", "publishedAt": "2026-12-01" }
            """);

        var result = await service.CheckAsync(force: true, CancellationToken.None);

        Assert.True(result.IsSupported);
        Assert.True(result.IsNewer);
        Assert.Equal("99.0.0", result.LatestVersion);
        Assert.Equal("https://example.com/app.zip", result.DownloadUrl);
        Assert.Null(result.MessageKey);

        // 每次检查都要拿到最新清单：一次性查询参数 + no-cache 请求头。
        Assert.NotNull(handler.LastUri);
        Assert.Contains("t=", handler.LastUri!.Query, StringComparison.Ordinal);
        Assert.Equal("no-cache", handler.CacheControl);
        Assert.StartsWith("Glyphix/", handler.UserAgent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckAsync_ExistingQuery_IsPreserved()
    {
        var (service, handler) = Create(
            manifestUrl: "https://updates.example.com/update.json?channel=cn",
            body: """{ "version": "99.0.0" }""");

        await service.CheckAsync(force: true, CancellationToken.None);

        Assert.Contains("channel=cn", handler.LastUri!.Query, StringComparison.Ordinal);
        Assert.Contains("t=", handler.LastUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckAsync_OlderVersion_ReportsUpToDate()
    {
        var (service, _) = Create(body: """{ "version": "0.0.1" }""");

        var result = await service.CheckAsync(force: true, CancellationToken.None);

        Assert.True(result.IsSupported);
        Assert.False(result.IsNewer);
        Assert.Null(result.MessageKey);
    }

    [Fact]
    public async Task CheckAsync_WithoutManifest_ReturnsNotConfiguredAndSkipsRequest()
    {
        var (service, handler) = Create(manifestUrl: "");

        var result = await service.CheckAsync(force: true, CancellationToken.None);

        Assert.False(result.IsSupported);
        Assert.Equal("Settings.Update.NotConfigured", result.MessageKey);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task CheckAsync_HttpError_ReturnsFailed()
    {
        var (service, _) = Create(status: HttpStatusCode.NotFound, body: "<html>404</html>");

        var result = await service.CheckAsync(force: true, CancellationToken.None);

        // 失败仍然算「已接入」，只是没有版本信息——绝不能当成“已是最新”。
        Assert.True(result.IsSupported);
        Assert.Null(result.LatestVersion);
        Assert.Equal("Settings.Update.Failed", result.MessageKey);
    }

    [Fact]
    public async Task CheckAsync_InvalidJson_ReturnsFailed()
    {
        var (service, _) = Create(body: "<html>cloudflare error</html>");

        var result = await service.CheckAsync(force: true, CancellationToken.None);

        Assert.Equal("Settings.Update.Failed", result.MessageKey);
    }

    [Fact]
    public async Task CheckAsync_RepeatedAutoCheck_IsThrottled_ForceBypasses()
    {
        var (service, handler) = Create(body: """{ "version": "99.0.0" }""");

        await service.CheckAsync(force: false, CancellationToken.None);
        await service.CheckAsync(force: false, CancellationToken.None);
        Assert.Equal(1, handler.Calls);

        await service.CheckAsync(force: true, CancellationToken.None);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task CheckAsync_PassesResolvedProxyToClient()
    {
        var proxy = new ProxyEndpoint(
            Enabled: true,
            HttpProxy: new Uri("http://127.0.0.1:7890"),
            HttpsProxy: new Uri("http://127.0.0.1:7890"),
            BypassList: [],
            SourceDescription: "手动代理");
        ProxyEndpoint? captured = null;

        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, """{ "version": "0.0.1" }"""));
        var service = new HttpUpdateService(
            new StubConfig(ManifestUrl),
            new StubProxy(proxy),
            NullLogger<HttpUpdateService>.Instance,
            (endpoint, timeout) =>
            {
                captured = endpoint;
                return new HttpClient(handler, disposeHandler: false);
            });

        await service.CheckAsync(force: true, CancellationToken.None);

        Assert.Same(proxy, captured);
    }

    private static (HttpUpdateService Service, StubHandler Handler) Create(
        string? manifestUrl = ManifestUrl,
        string body = """{ "version": "0.0.1" }""",
        HttpStatusCode status = HttpStatusCode.OK)
    {
        var handler = new StubHandler(_ => Json(status, body));
        var service = new HttpUpdateService(
            new StubConfig(manifestUrl),
            new StubProxy(null),
            NullLogger<HttpUpdateService>.Instance,
            (_, _) => new HttpClient(handler, disposeHandler: false));
        return (service, handler);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubConfig(string? manifestUrl) : IAppConfigStore
    {
        public AppConfig Current { get; } = new()
        {
            Links = new AppLinks { UpdateManifest = manifestUrl }
        };

        public string ConfigPath => "test";
    }

    private sealed class StubProxy(ProxyEndpoint? endpoint) : IProxyEndpointProvider
    {
        public Task<ProxyEndpoint?> ResolveAsync(CancellationToken token) => Task.FromResult(endpoint);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public Uri? LastUri { get; private set; }

        public string? CacheControl { get; private set; }

        public string? UserAgent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            LastUri = request.RequestUri;
            CacheControl = request.Headers.CacheControl?.ToString();
            UserAgent = request.Headers.UserAgent.ToString();
            return Task.FromResult(respond(request));
        }
    }
}