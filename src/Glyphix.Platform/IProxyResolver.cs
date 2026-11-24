using Glyphix.Core.Configuration;

namespace Glyphix.Platform;

/// <summary>代理解析结果；凭证不进入此对象（设计文档 §6.4）。</summary>
public sealed record ProxyResolution(
    bool Enabled,
    Uri? HttpProxy,
    Uri? HttpsProxy,
    IReadOnlyList<string> BypassList,
    string SourceDescription);

/// <summary>
/// 代理解析：只支持手动 HTTP 代理（开关关闭即直连）。
/// 每次新建下载客户端前调用一次，代理变更对后续下载立即生效。
/// </summary>
public interface IProxyResolver
{
    Task<ProxyResolution> ResolveAsync(ProxySettings settings, CancellationToken token);
}
