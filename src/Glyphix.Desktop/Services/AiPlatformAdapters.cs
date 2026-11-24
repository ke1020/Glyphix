using Glyphix.Ai;
using Glyphix.Core.Configuration;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 把 Platform 的 IProxyResolver + 设置适配为 Ai 层需要的端点（保持 Ai 不依赖 Platform）。
/// 每次请求都重新解析：手动代理的开关/地址变化对后续下载立即生效。
/// </summary>
public sealed class PlatformProxyEndpointProvider : IProxyEndpointProvider
{
    private readonly IProxyResolver _resolver;
    private readonly ISettingsStore _settings;
    private readonly ILogger<PlatformProxyEndpointProvider> _logger;

    public PlatformProxyEndpointProvider(
        IProxyResolver resolver,
        ISettingsStore settings,
        ILogger<PlatformProxyEndpointProvider> logger)
    {
        _resolver = resolver;
        _settings = settings;
        _logger = logger;
    }

    public async Task<ProxyEndpoint?> ResolveAsync(CancellationToken token)
    {
        try
        {
            var proxy = _settings.Current.Proxy ?? new ProxySettings();
            var resolution = await _resolver.ResolveAsync(proxy, token).ConfigureAwait(false);
            return new ProxyEndpoint(
                resolution.Enabled,
                resolution.HttpProxy,
                resolution.HttpsProxy,
                resolution.BypassList,
                resolution.SourceDescription);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UriFormatException)
        {
            _logger.LogWarning(ex, "解析代理失败，本次请求直连");
            return null;
        }
    }
}
