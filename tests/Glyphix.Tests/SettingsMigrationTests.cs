using Glyphix.Core.Configuration;
using Xunit;

namespace Glyphix.Tests;

/// <summary>代理默认值与旧配置迁移（默认下载直连）。</summary>
public sealed class SettingsMigrationTests
{
    [Fact]
    public void DefaultProxyMode_IsDirect()
    {
        Assert.Equal(ProxyMode.None, new ProxySettings().Mode);
        Assert.Equal(ProxyMode.None, new AppSettings().Proxy.Mode);
    }

    [Fact]
    public void Migrate_TurnsLegacySystemProxyIntoDirect()
    {
        var settings = new AppSettings
        {
            Proxy = new ProxySettings { Mode = ProxyMode.System }
        };

        settings.Migrate();

        Assert.Equal(ProxyMode.None, settings.Proxy.Mode);
        Assert.Equal(AppSettings.CurrentSettingsVersion, settings.SettingsVersion);
    }

    [Fact]
    public void Migrate_KeepsExplicitChoiceAfterFirstMigration()
    {
        var settings = new AppSettings
        {
            Proxy = new ProxySettings { Mode = ProxyMode.System },
            SettingsVersion = AppSettings.CurrentSettingsVersion
        };

        settings.Migrate();

        Assert.Equal(ProxyMode.System, settings.Proxy.Mode);
    }

    [Fact]
    public void Migrate_KeepsManualProxy()
    {
        var settings = new AppSettings
        {
            Proxy = new ProxySettings { Mode = ProxyMode.Manual, Host = "127.0.0.1", Port = 7890 }
        };

        settings.Migrate();

        Assert.Equal(ProxyMode.Manual, settings.Proxy.Mode);
        Assert.Equal("127.0.0.1", settings.Proxy.Host);
        Assert.Equal(7890, settings.Proxy.Port);
    }
}
