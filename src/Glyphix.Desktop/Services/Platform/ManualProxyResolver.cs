using Glyphix.Core.Configuration;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services.Platform;

/// <summary>
/// 手动 HTTP 代理：开关关闭即直连，打开后用「主机 + 端口」构造代理地址。
/// 不再读取系统代理（WinINET / 环境变量）——系统全局代理会把下载链路带偏，
/// 且与「只支持手动代理」的设置模型不一致。
/// </summary>
public sealed class ManualProxyResolver : IProxyResolver
{
    private readonly ILogger<ManualProxyResolver> _logger;

    public ManualProxyResolver(ILogger<ManualProxyResolver> logger) => _logger = logger;

    public Task<ProxyResolution> ResolveAsync(ProxySettings settings, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(settings);
        token.ThrowIfCancellationRequested();

        var bypass = SplitBypass(settings.NoProxy);

        if (!settings.Enabled)
        {
            return Task.FromResult(new ProxyResolution(false, null, null, bypass, "direct"));
        }

        // 开关打开但地址没填全：本次直连，设置页的校验提示负责告诉用户缺什么。
        if (string.IsNullOrWhiteSpace(settings.Host) || settings.Port is not { } port || port is < 1 or > 65535)
        {
            return Task.FromResult(new ProxyResolution(false, null, null, bypass, "manual:invalid"));
        }

        if (BuildUri(settings.Host, port) is not { } uri)
        {
            _logger.LogWarning("代理地址无法解析：{Host}:{Port}，本次请求直连", settings.Host, port);
            return Task.FromResult(new ProxyResolution(false, null, null, bypass, "manual:invalid"));
        }

        return Task.FromResult(new ProxyResolution(true, uri, uri, bypass, "manual"));
    }

    /// <summary>
    /// 允许用户直接粘贴 <c>http://127.0.0.1:7890</c>、<c>127.0.0.1:7890</c> 或 <c>127.0.0.1</c>：
    /// 统一取出主机名，端口始终以「端口」字段为准。
    /// </summary>
    private static Uri? BuildUri(string rawHost, int port)
    {
        var host = rawHost.Trim();
        if (host.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(host, UriKind.Absolute, out var parsed) || string.IsNullOrWhiteSpace(parsed.Host))
            {
                return null;
            }

            host = parsed.Host;
        }
        else
        {
            host = host.TrimEnd('/');

            // 只处理 IPv4/域名形式的「主机:端口」；IPv6 字面量含多个冒号，交给 Uri 自己解析。
            var colon = host.LastIndexOf(':');
            if (colon > 0 && host.IndexOf(':') == colon && int.TryParse(host[(colon + 1)..], out _))
            {
                host = host[..colon];
            }
        }

        return Uri.TryCreate($"http://{host}:{port}", UriKind.Absolute, out var uri) ? uri : null;
    }

    private static IReadOnlyList<string> SplitBypass(string? value) =>
        (value ?? string.Empty)
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();
}
