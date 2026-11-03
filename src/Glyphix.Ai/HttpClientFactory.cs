using System.Net;

namespace Glyphix.Ai;

/// <summary>
/// 短生命周期 HttpClient：每次创建前解析代理，保证代理变更即时生效（规范 §11）。
/// </summary>
internal static class HttpClientFactory
{
    public static HttpClient Create(ProxyEndpoint? proxy, TimeSpan timeout)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All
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

        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = timeout
        };
    }
}
