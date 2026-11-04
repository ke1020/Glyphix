using System.Text.Json;
using Glyphix.Core.Configuration;
using Xunit;

namespace Glyphix.Tests;

/// <summary>调试模式是新增配置项：旧配置缺字段必须回退关闭，写入后能原样读回。</summary>
public sealed class DebugModeSettingsTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    [Fact]
    public void DefaultSettings_HasDebugModeOff()
    {
        Assert.False(new AppSettings().DebugMode);
    }

    [Fact]
    public void LegacySettingsWithoutField_FallsBackToOff()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("""{ "language": "zh-CN", "closeToTray": true }""", Options);

        Assert.NotNull(settings);
        Assert.False(settings!.DebugMode);
    }

    [Fact]
    public void DebugMode_RoundTripsThroughJson()
    {
        var settings = new AppSettings { DebugMode = true };

        var json = JsonSerializer.Serialize(settings, Options);
        var restored = JsonSerializer.Deserialize<AppSettings>(json, Options);

        using var document = JsonDocument.Parse(json);
        Assert.True(document.RootElement.GetProperty("debugMode").GetBoolean());
        Assert.True(restored!.DebugMode);
    }

    [Fact]
    public void Migrate_DoesNotResetDebugMode()
    {
        var settings = new AppSettings { DebugMode = true, SettingsVersion = null };

        settings.Migrate();

        Assert.True(settings.DebugMode);
    }
}
