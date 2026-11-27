using Glyphix.Core.Domain;

namespace Glyphix.Ai;

/// <summary>
/// GitHub 资源加速：国内版构建可按部署方配置（<c>appconfig.json</c> → <c>downloads.githubProxy</c>）
/// 在 GitHub 下载地址前拼接加速前缀，如 <c>https://gh-proxy.org/</c>。
/// 只改内存里的描述对象，不改写清单文件，也不动嵌入资源；前缀为空时原样返回。
/// </summary>
internal static class GithubProxy
{
    /// <summary>加速前缀只作用于 GitHub 自家的下载域名（含 release 资产跳转、raw 与源码打包域名）。</summary>
    private static readonly string[] GithubHosts =
    [
        "github.com",
        "raw.githubusercontent.com",
        "objects.githubusercontent.com",
        "codeload.github.com"
    ];

    /// <summary>判断单个地址是否指向 GitHub 资源。</summary>
    internal static bool IsGithub(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        GithubHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 给单个地址拼接前缀：非 GitHub 地址、非法地址、已经带同一前缀的地址原样返回，
    /// 保证重复调用不会叠出两层前缀。
    /// </summary>
    internal static string Apply(string url, string? prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix) || !IsGithub(url))
        {
            return url;
        }

        var normalized = prefix.Trim();
        if (!normalized.EndsWith('/'))
        {
            normalized += "/";
        }

        return url.StartsWith(normalized, StringComparison.OrdinalIgnoreCase) ? url : normalized + url;
    }

    /// <summary>按原顺序给一组地址拼接前缀。</summary>
    internal static IReadOnlyList<string> Apply(IReadOnlyList<string> urls, string? prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix) || urls.Count == 0)
        {
            return urls;
        }

        var rewritten = new List<string>(urls.Count);
        foreach (var url in urls)
        {
            rewritten.Add(Apply(url, prefix));
        }

        return rewritten;
    }

    /// <summary>
    /// 改写引擎描述里的全部下载地址：整包地址、模型附属文件、共享运行时包与运行库。
    /// 前缀为空时原样返回同一个对象。
    /// </summary>
    internal static EngineDescriptor Apply(EngineDescriptor engine, string? prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix))
        {
            return engine;
        }

        return engine with
        {
            Models =
            [
                .. engine.Models.Select(model => model with
                {
                    DownloadUrls = Apply(model.DownloadUrls, prefix),
                    Files = [.. model.Files.Select(file => file with { Urls = Apply(file.Urls, prefix) })]
                })
            ],
            Runtime = engine.Runtime is { } runtime
                ? runtime with
                {
                    Packages = [.. runtime.Packages.Select(package => package with
                    {
                        Urls = Apply(package.Urls, prefix),
                        Libraries = [.. package.Libraries.Select(library => library with
                        {
                            Urls = Apply(library.Urls, prefix)
                        })]
                    })]
                }
                : null
        };
    }
}