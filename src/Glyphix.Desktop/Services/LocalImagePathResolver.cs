using System.Collections.Concurrent;
using Markdown.Avalonia.Utils;
using Serilog;

namespace Glyphix.Desktop.Services;

/// <summary>
/// Markdown.Avalonia 的默认路径解析器未实现本地文件（12.0.2 会抛 <see cref="NotImplementedException"/>），
/// 这里按 <see cref="AssetPathRoot"/> 解析图片块裁图；找不到时返回 1×1 透明 PNG，
/// 避免整篇预览因一张缺图而加载失败。
/// </summary>
public sealed class LocalImagePathResolver : IPathResolver
{
    /// <summary>1×1 透明 PNG，作为缺失图片的占位，保证解码路径始终有有效数据。</summary>
    private static readonly byte[] EmptyPng = Convert.FromHexString(
        "89504E470D0A1A0A0000000D49484452000000010000000108060000001F15C489" +
        "0000000A49444154789C63000100000500010D0A2DB40000000049454E44AE426082");

    /// <summary>已告警过的路径，避免渲染重排时反复刷日志。</summary>
    private readonly ConcurrentDictionary<string, byte> _reported = new(StringComparer.OrdinalIgnoreCase);

    public string? AssetPathRoot { get; set; }

    public IEnumerable<string>? CallerAssemblyNames { get; set; }

    public Task<Stream?>? ResolveImageResource(string relativeOrAbsolutePath) =>
        Task.FromResult<Stream?>(OpenImage(relativeOrAbsolutePath));

    private Stream? OpenImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new MemoryStream(EmptyPng, writable: false);
        }

        // data URI 直接解码，省掉一次文件系统往返（HTML 内联图同款格式）。
        if (path.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return TryDecodeDataUri(path) ?? new MemoryStream(EmptyPng, writable: false);
        }

        var resolved = ResolveLocalPath(path);
        if (resolved is null)
        {
            ReportMissing(path);
            return new MemoryStream(EmptyPng, writable: false);
        }

        try
        {
            return File.Open(resolved, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            Log.Warning(ex, "Markdown 图片读取失败：{Path}", resolved);
            return new MemoryStream(EmptyPng, writable: false);
        }
    }

    private void ReportMissing(string path)
    {
        // 远程资源不归本解析器管，调用方会拿到占位图，这类不做告警。
        if (path.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (_reported.TryAdd(path, 0))
        {
            Log.Warning("Markdown 图片未找到：{Src}（AssetPathRoot={Root}）", path, AssetPathRoot ?? "(空)");
        }
    }

    private static Stream? TryDecodeDataUri(string path)
    {
        var comma = path.IndexOf(',');
        if (comma < 0 || !path.AsSpan(0, comma).Contains("base64", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            return new MemoryStream(Convert.FromBase64String(path[(comma + 1)..]), writable: false);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private string? ResolveLocalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        // 只处理本地文件；http(s)/avares 交给占位图，避免抛异常打断整篇渲染。
        if (path.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("avares://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var name = Uri.UnescapeDataString(path);
        var resolved = Path.IsPathRooted(name)
            ? name
            : string.IsNullOrWhiteSpace(AssetPathRoot)
                ? null
                : Path.Combine(AssetPathRoot, name);

        return resolved is not null && File.Exists(resolved) ? resolved : null;
    }
}
