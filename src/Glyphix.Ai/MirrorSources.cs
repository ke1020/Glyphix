using Glyphix.Core.Domain;

namespace Glyphix.Ai;

/// <summary>
/// 下载源过滤：国际版构建去掉国内镜像（<c>hf-mirror.com</c>），只留官方地址。
/// 只改内存里的描述对象，不改写清单文件，也不动嵌入资源。
/// </summary>
internal static class MirrorSources
{
    private const string MirrorHost = "hf-mirror.com";

    /// <summary>判断单个地址是否指向镜像站点（含其子域名）。</summary>
    internal static bool IsMirror(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.Host.Equals(MirrorHost, StringComparison.OrdinalIgnoreCase)
               || uri.Host.EndsWith("." + MirrorHost, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 去掉镜像地址，保持其余地址的相对顺序。
    /// 全部都是镜像时原样返回：宁可留着镜像，也不让条目变成不可下载。
    /// </summary>
    internal static IReadOnlyList<string> Strip(IReadOnlyList<string> urls)
    {
        if (urls.Count == 0)
        {
            return urls;
        }

        var kept = new List<string>(urls.Count);
        foreach (var url in urls)
        {
            if (!IsMirror(url))
            {
                kept.Add(url);
            }
        }

        return kept.Count == 0 ? urls : kept;
    }

    /// <summary>过滤引擎描述里的全部下载地址：包地址、附属文件与共享运行时。</summary>
    internal static EngineDescriptor Strip(EngineDescriptor engine) => engine with
    {
        Models =
        [
            .. engine.Models.Select(static model => model with
            {
                DownloadUrls = Strip(model.DownloadUrls),
                Files = [.. model.Files.Select(static file => file with { Urls = Strip(file.Urls) })]
            })
        ],
        Runtime = engine.Runtime is { } runtime
            ? runtime with
            {
                Packages = [.. runtime.Packages.Select(static package => package with { Urls = Strip(package.Urls) })]
            }
            : null
    };
}
