using System.Collections.Concurrent;
using System.Net;

namespace Glyphix.Ai;

/// <summary>
/// HttpClient 工厂：代理变更即时生效（规范 §11），同时复用底层连接池。
/// 旧实现每次下载都新建 <see cref="HttpClientHandler"/>，每个文件都要重新 TCP + TLS 握手，
/// 大文件断点续传/重试时会反复付这份开销；现在按「代理 + 是否自动解压」缓存 handler。
/// </summary>
internal static class HttpClientFactory
{
    private static readonly ConcurrentDictionary<string, SocketsHttpHandler> Handlers = new(StringComparer.Ordinal);

    /// <param name="decompress">
    /// 清单请求开启（服务端常返回 br/gzip）；大文件下载关闭，避免 CDN 对二进制做传输压缩，
    /// 同时保证 <c>Content-Length</c> 是真实字节数（分段下载依赖它）。
    /// </param>
    public static HttpClient Create(ProxyEndpoint? proxy, TimeSpan timeout, bool decompress = true)
    {
        var key = BuildKey(proxy, decompress);
        var handler = Handlers.GetOrAdd(key, _ => Build(proxy, decompress));

        return new HttpClient(handler, disposeHandler: false)
        {
            Timeout = timeout
        };
    }

    private static string BuildKey(ProxyEndpoint? proxy, bool decompress)
    {
        var enabled = proxy is { Enabled: true } && proxy.HttpProxy is not null;
        return string.Join(
            '|',
            enabled ? "proxy" : "direct",
            enabled ? proxy!.HttpProxy!.ToString() : string.Empty,
            enabled ? string.Join(',', proxy!.BypassList) : string.Empty,
            decompress ? "decompress" : "raw");
    }

    private static SocketsHttpHandler Build(ProxyEndpoint? proxy, bool decompress)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = decompress ? DecompressionMethods.All : DecompressionMethods.None,

            // 经本地代理连境外站点时，DNS + TLS 握手常常要十几秒（实测 15–20 秒）；
            // 这里的 10 秒旧值会让每一次冷启动连接都在握手中途被掐断，表现为「下载总是网络中断」。
            // 单次请求的等待上限由调用方按「是否走代理」收紧（见 DownloadService.HeadersTimeoutFor）。
            ConnectTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            MaxConnectionsPerServer = 32
        };

        if (proxy is { Enabled: true } && proxy.HttpProxy is { } httpProxy)
        {
            handler.Proxy = new WebProxy(httpProxy)
            {
                BypassList = [.. proxy.BypassList]
            };
            handler.UseProxy = true;
        }
        else
        {
            handler.UseProxy = false;
        }

        return handler;
    }
}
