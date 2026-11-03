using Glyphix.Core.Configuration;

namespace Glyphix.Platform;

/// <summary>代理解析结果；认证凭证不进入此对象（设计文档 §6.4）。</summary>
public sealed record ProxyResolution(
    bool Enabled,
    Uri? HttpProxy,
    Uri? HttpsProxy,
    IReadOnlyList<string> BypassList,
    string SourceDescription);

public interface IProxyResolver
{
    /// <summary>每次新建下载客户端前调用，不缓存系统代理。</summary>
    Task<ProxyResolution> ResolveAsync(ProxyMode mode, ProxySettings manual, CancellationToken token);
}
