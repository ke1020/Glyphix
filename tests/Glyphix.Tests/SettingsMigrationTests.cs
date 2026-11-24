using System.Text.Json;
using Glyphix.Core.Configuration;
using Glyphix.Core.Domain;
using Xunit;

namespace Glyphix.Tests;

/// <summary>代理默认值与旧配置迁移（只支持手动代理 + 启用开关）。</summary>
public sealed class SettingsMigrationTests
{
    [Fact]
    public void DefaultProxy_IsDirect()
    {
        Assert.False(new ProxySettings().Enabled);
        Assert.False(new AppSettings().Proxy.Enabled);
    }

    [Fact]
    public void Migrate_TurnsLegacySystemModeIntoDirect()
    {
        var settings = new AppSettings
        {
            Proxy = new ProxySettings { Mode = ProxyMode.System }
        };

        settings.Migrate();

        Assert.False(settings.Proxy.Enabled);
        Assert.Null(settings.Proxy.Mode);
        Assert.Equal(AppSettings.CurrentSettingsVersion, settings.SettingsVersion);
    }

    [Fact]
    public void Migrate_TurnsLegacyManualModeIntoEnabledProxy()
    {
        var settings = new AppSettings
        {
            Proxy = new ProxySettings { Mode = ProxyMode.Manual, Host = "127.0.0.1", Port = 7890 }
        };

        settings.Migrate();

        Assert.True(settings.Proxy.Enabled);
        Assert.Null(settings.Proxy.Mode);
        Assert.Equal("127.0.0.1", settings.Proxy.Host);
        Assert.Equal(7890, settings.Proxy.Port);
    }

    [Fact]
    public void Migrate_FromV4_MapsManualModeIntoSwitch()
    {
        var settings = new AppSettings
        {
            Proxy = new ProxySettings { Mode = ProxyMode.Manual, Host = "127.0.0.1", Port = 1001 },
            SettingsVersion = 4
        };

        settings.Migrate();

        Assert.True(settings.Proxy.Enabled);
        Assert.Null(settings.Proxy.Mode);
        Assert.Equal(1001, settings.Proxy.Port);
    }

    [Fact]
    public void Migrate_KeepsProxyChoiceAfterFirstMigration()
    {
        var settings = new AppSettings
        {
            Proxy = new ProxySettings { Enabled = true, Host = "127.0.0.1", Port = 7890 },
            SettingsVersion = AppSettings.CurrentSettingsVersion
        };

        settings.Migrate();

        Assert.True(settings.Proxy.Enabled);
        Assert.Equal(7890, settings.Proxy.Port);
    }

    [Fact]
    public void DisabledProxy_KeepsHostValuesForNextTime()
    {
        var settings = new AppSettings
        {
            Proxy = new ProxySettings { Enabled = false, Host = "127.0.0.1", Port = 7890 }
        };

        settings.Migrate();

        Assert.False(settings.Proxy.Enabled);
        Assert.Equal("127.0.0.1", settings.Proxy.Host);
        Assert.Equal(7890, settings.Proxy.Port);
    }

    [Fact]
    public void Migrate_FromV1_AddsDefaultAiProvider()
    {
        var settings = new AppSettings { SettingsVersion = 1 };

        settings.Migrate();

        Assert.Equal(AppSettings.CurrentSettingsVersion, settings.SettingsVersion);
        var ai = settings.AiPostProcess;
        Assert.Equal("https://api.openai.com/v1", ai.BaseUrl);
        Assert.Equal(1, ai.MaxConcurrency);

        // 至少一条接入：任务开关打开时才有可用的端点/模型可填
        var provider = Assert.Single(ai.Providers);
        Assert.Equal(provider.Id, ai.ActiveProviderId);
    }

    [Fact]
    public void Migrate_FromV1_KeepsUserAiSettingsAndClampsOutOfRange()
    {
        var settings = new AppSettings
        {
            SettingsVersion = 1,
            AiPostProcess = new AiPostProcessSettings { Model = " m ", TimeoutSeconds = 999 }
        };

        settings.Migrate();

        Assert.Equal("m", settings.AiPostProcess.Model);
        Assert.Equal(600, settings.AiPostProcess.TimeoutSeconds);
    }

    [Fact]
    public void Migrate_FromCurrentVersion_DoesNotRewriteAiSettings()
    {
        var settings = new AppSettings
        {
            SettingsVersion = AppSettings.CurrentSettingsVersion,
            AiPostProcess = new AiPostProcessSettings { TimeoutSeconds = 999 }
        };

        settings.Migrate();

        // 已升级用户主动改回的值不得在下次启动被覆盖（这里不夹取，交给使用前 Normalize）。
        Assert.Equal(999, settings.AiPostProcess.TimeoutSeconds);
    }

    [Fact]
    public void Migrate_FromV2_TurnsLegacySingleProviderIntoProviderList()
    {
        var settings = new AppSettings
        {
            SettingsVersion = 2,
            AiPostProcess = new AiPostProcessSettings
            {
                Model = "gpt-4o-mini",
                BaseUrl = "https://api.example.test/v1"
            }
        };

        settings.Migrate();

        var ai = settings.AiPostProcess;
        var provider = Assert.Single(ai.Providers);
        Assert.Equal(AiProviderSecretKey.LegacyProviderId, provider.Id);
        Assert.Equal("https://api.example.test/v1", provider.BaseUrl);
        Assert.Equal("gpt-4o-mini", provider.Model);

        // 迁移出来的接入沿用旧密钥键名：老用户升级后不必重填 API Key
        Assert.Equal(provider.Id, ai.ActiveProviderId);
        Assert.Equal(AiProviderSecretKey.Legacy, AiProviderSecretKey.For(provider.Id));
    }

    [Fact]
    public void ToOptions_UsesActiveProviderEndpointModelAndSecretKey()
    {
        var ai = new AiPostProcessSettings
        {
            Providers =
            [
                new AiProviderSettings { Id = "a", BaseUrl = "https://a.test/v1", Model = "model-a" },
                new AiProviderSettings { Id = "b", BaseUrl = "https://b.test/v1", Model = "model-b" }
            ],
            ActiveProviderId = "b"
        }.Normalize();

        var options = ai.ToOptions();

        Assert.Equal("https://b.test/v1", options.BaseUrl);
        Assert.Equal("model-b", options.Model);
        Assert.Equal(AiProviderSecretKey.For("b"), options.ApiKeySecretKey);
        Assert.NotEqual(AiProviderSecretKey.Legacy, options.ApiKeySecretKey);
    }

    [Fact]
    public void ToOptions_FallsBackToLegacyFieldsWhenNoProvider()
    {
        var options = new AiPostProcessSettings
        {
            BaseUrl = "https://fallback.test/v1",
            Model = "fallback-model"
        }.ToOptions();

        Assert.Equal("https://fallback.test/v1", options.BaseUrl);
        Assert.Equal("fallback-model", options.Model);
        Assert.Equal(AiProviderSecretKey.Legacy, options.ApiKeySecretKey);
    }

    [Fact]
    public void SerializedSettings_DoNotContainApiKey()
    {
        var settings = new AppSettings
        {
            AiPostProcess = new AiPostProcessSettings
            {
                Model = "test-model",
                BaseUrl = "https://example.test/v1"
            }
        };

        var json = JsonSerializer.Serialize(settings);

        // 密钥走 ISecretStore，配置里不应出现键名或任何 secret 字段。
        Assert.DoesNotContain("ai-postprocess.api-key", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("apikey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);
    }
}
