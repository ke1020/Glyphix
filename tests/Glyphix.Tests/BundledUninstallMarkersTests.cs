using Glyphix.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Glyphix.Tests;

/// <summary>随包模型的“用户已卸载”标记：同版本不再自动复制，随包升级后重新生效。</summary>
public sealed class BundledUninstallMarkersTests
{
    [Fact]
    public async Task Marked_SkipsSameOrOlderBundledVersion()
    {
        var (markers, directory) = Create();
        try
        {
            Assert.False(await markers.IsMarkedAsync("ppocr-v6-tiny", "6.0.0", CancellationToken.None));

            await markers.MarkAsync("ppocr-v6-tiny", "6.0.0", CancellationToken.None);

            Assert.True(await markers.IsMarkedAsync("ppocr-v6-tiny", "6.0.0", CancellationToken.None));
            Assert.True(await markers.IsMarkedAsync("ppocr-v6-tiny", "5.9.0", CancellationToken.None));
            Assert.False(await markers.IsMarkedAsync("ppocr-v6-tiny", "6.1.0", CancellationToken.None));
            Assert.False(await markers.IsMarkedAsync("other-model", "6.0.0", CancellationToken.None));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Clear_RemovesMarker()
    {
        var (markers, directory) = Create();
        try
        {
            await markers.MarkAsync("ppocr-v6-tiny", "6.0.0", CancellationToken.None);
            await markers.ClearAsync("ppocr-v6-tiny", CancellationToken.None);

            Assert.False(await markers.IsMarkedAsync("ppocr-v6-tiny", "6.0.0", CancellationToken.None));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Marker_SurvivesRestart()
    {
        var (markers, directory) = Create();
        try
        {
            await markers.MarkAsync("ppocr-v6-tiny", "6.0.0", CancellationToken.None);

            // 新实例模拟下次启动：标记从磁盘读回。
            var restarted = new BundledUninstallMarkers(
                Path.Combine(directory, ".state", "uninstalled-bundled.json"),
                NullLogger.Instance);

            Assert.True(await restarted.IsMarkedAsync("ppocr-v6-tiny", "6.0.0", CancellationToken.None));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (BundledUninstallMarkers Markers, string Directory) Create()
    {
        var directory = Path.Combine(Path.GetTempPath(), "glyphix-uninstalled-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var markers = new BundledUninstallMarkers(
            Path.Combine(directory, ".state", "uninstalled-bundled.json"),
            NullLogger.Instance);
        return (markers, directory);
    }
}
