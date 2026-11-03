using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;

namespace Glyphix.Ai;

/// <summary>
/// 解析清单源：设置页覆盖值（远程 URL / 本地路径）优先，其次默认远程源，最后内置离线清单。
/// 内置清单用 <see cref="EmbeddedMarker"/> 作为 LocalPath 标记。
/// </summary>
public sealed class CatalogSourceProvider : ICatalogSourceProvider
{
    /// <summary>内置离线清单的标记值（不是真实路径）。</summary>
    public const string EmbeddedMarker = "embedded://catalog.json";

    private readonly AiOptions _options;

    public CatalogSourceProvider(AiOptions options) => _options = options;

    public Task<CatalogSource> ResolveAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var configured = _options.CatalogSourceOverride;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var value = configured.Trim();
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return Task.FromResult(new CatalogSource(uri, null, $"remote:{uri.Host}"));
            }

            return Task.FromResult(new CatalogSource(null, value, "local:file"));
        }

        if (_options.DefaultCatalogUri is { } remote)
        {
            return Task.FromResult(new CatalogSource(remote, null, $"remote:{remote.Host}"));
        }

        return Task.FromResult(new CatalogSource(null, EmbeddedMarker, "embedded"));
    }
}
