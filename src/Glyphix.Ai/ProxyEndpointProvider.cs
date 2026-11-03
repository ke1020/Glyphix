namespace Glyphix.Ai;

/// <summary>代理解析后的下载用端点（凭证不入此对象）。</summary>
public sealed record ProxyEndpoint(
    bool Enabled,
    Uri? HttpProxy,
    Uri? HttpsProxy,
    IReadOnlyList<string> BypassList,
    string SourceDescription);

/// <summary>
/// 代理端点来源。Ai 不引用 Glyphix.Platform（依赖方向约束），
/// 由组合根用 IProxyResolver 的适配器实现本接口（设计文档 §10.2）。
/// </summary>
public interface IProxyEndpointProvider
{
    Task<ProxyEndpoint?> ResolveAsync(CancellationToken token);
}
