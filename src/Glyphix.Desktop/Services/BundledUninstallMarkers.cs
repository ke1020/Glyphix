using System.Text;
using System.Text.Json;
using Glyphix.Core.Services;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 随包模型的“用户已卸载”标记：卸载后写一条 <c>{modelId: version}</c>，
/// 启动时的自动复制跳过这些模型；用户重新安装后清掉标记。
/// <para>
/// 记录版本而不是只有模型 id：随安装包升级后随包权重版本更新，
/// 标记不再匹配（<see cref="VersionComparer.IsNewer"/>），新版本仍会自动就位。
/// </para>
/// </summary>
internal sealed class BundledUninstallMarkers
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _path;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<string, string>? _cache;

    public BundledUninstallMarkers(string path, ILogger logger)
    {
        _path = path;
        _logger = logger;
    }

    /// <summary>清单里的随包版本是否已被用户卸载过（同版本或更旧版本）。</summary>
    public async Task<bool> IsMarkedAsync(string modelId, string bundledVersion, CancellationToken token)
    {
        var markers = await LoadAsync(token).ConfigureAwait(false);
        return markers.TryGetValue(modelId, out var uninstalledVersion)
               && !VersionComparer.IsNewer(bundledVersion, uninstalledVersion);
    }

    public Task MarkAsync(string modelId, string version, CancellationToken token) =>
        UpdateAsync(markers => markers[modelId] = version, token);

    public Task ClearAsync(string modelId, CancellationToken token) =>
        UpdateAsync(markers => markers.Remove(modelId), token);

    private async Task<Dictionary<string, string>> LoadAsync(CancellationToken token)
    {
        if (_cache is { } cached)
        {
            return cached;
        }

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_cache is { } inside)
            {
                return inside;
            }

            var markers = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                if (File.Exists(_path))
                {
                    var text = await File.ReadAllTextAsync(_path, Encoding.UTF8, token).ConfigureAwait(false);
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(text, JsonOptions);
                    foreach (var pair in loaded ?? [])
                    {
                        markers[pair.Key] = pair.Value;
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // 标记不可读只影响“是否自动恢复”，按未卸载处理即可（规范 §14）。
                _logger.LogWarning(ex, "读取随包模型卸载标记失败：{Path}", _path);
            }

            _cache = markers;
            return markers;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task UpdateAsync(Action<Dictionary<string, string>> change, CancellationToken token)
    {
        var markers = await LoadAsync(token).ConfigureAwait(false);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            change(markers);

            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(
                _path,
                JsonSerializer.Serialize(markers, JsonOptions),
                Utf8NoBom,
                token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 写标记失败不影响卸载本身：只是下次启动还会复制回来。
            _logger.LogWarning(ex, "写入随包模型卸载标记失败：{Path}", _path);
        }
        finally
        {
            _gate.Release();
        }
    }
}
