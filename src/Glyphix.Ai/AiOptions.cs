namespace Glyphix.Ai;

/// <summary>
/// Ai 层运行参数（由组合根按 IAppPaths / IPlatformService 填充）。
/// 不使用选项对象承载凭证：代理凭证只走 ISecretStore（规范 §3、§11）。
/// </summary>
public sealed class AiOptions
{
    /// <summary>清单缓存目录（通常为 {Cache}/catalog）。</summary>
    public required string CacheDirectory { get; init; }

    /// <summary>当前平台 RID，用于包过滤（win-x64 / osx-arm64 / linux-x64）。</summary>
    public required string RuntimeIdentifier { get; init; }

    /// <summary>默认远程清单地址；未提供时使用内置离线清单。</summary>
    public Uri? DefaultCatalogUri { get; init; }

    /// <summary>设置页覆盖值（远程 URL 或本地路径）；null 表示使用默认源。</summary>
    public string? CatalogSourceOverride { get; set; }

    /// <summary>清单 HTTP 超时；离线环境下不宜过长。</summary>
    public TimeSpan HttpTimeout { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>清单缓存有效期；过期后后台刷新（设计文档 §13.3）。</summary>
    public TimeSpan CacheMaxAge { get; init; } = TimeSpan.FromHours(24);

    /// <summary>覆盖值对应的清单基地址（用于显示“当前源”）。</summary>
    public string? SourceDescriptionOverride { get; set; }

    /// <summary>
    /// 国际版构建：移除清单里的国内镜像地址（<c>hf-mirror.com</c>），只保留官方源。
    /// 过滤发生在清单解析之后，因此远程清单与本地缓存同样生效。
    /// </summary>
    public bool StripMirrorSources { get; init; }

    /// <summary>
    /// GitHub 资源加速前缀（如 <c>https://gh-proxy.org/</c>，以 <c>/</c> 结尾）；
    /// 非空时清单里的 GitHub 下载地址会拼在该前缀之后。来自 <c>appconfig.json</c>
    /// 的 <c>downloads.enableGithubProxy</c>，空值表示直连。
    /// </summary>
    public string? GithubProxyPrefix { get; init; }
}
