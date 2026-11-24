using Glyphix.Core.Configuration;
using Glyphix.Core.Services;
using Glyphix.Desktop.Services.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Glyphix.Tests;

/// <summary>手动代理解析与校验：开关语义、主机粘贴容错、校验提示。</summary>
public sealed class ManualProxyResolverTests
{
    private static ManualProxyResolver CreateResolver() =>
        new(NullLogger<ManualProxyResolver>.Instance);

    [Fact]
    public async Task ResolveAsync_Disabled_ReturnsDirect()
    {
        var resolution = await CreateResolver().ResolveAsync(
            new ProxySettings { Host = "127.0.0.1", Port = 7890 }, CancellationToken.None);

        Assert.False(resolution.Enabled);
        Assert.Null(resolution.HttpProxy);
    }

    [Fact]
    public async Task ResolveAsync_Enabled_UsesHostAndPort()
    {
        var resolution = await CreateResolver().ResolveAsync(
            new ProxySettings { Enabled = true, Host = "127.0.0.1", Port = 7890 }, CancellationToken.None);

        Assert.True(resolution.Enabled);
        Assert.Equal(new Uri("http://127.0.0.1:7890"), resolution.HttpProxy);
        Assert.Equal(resolution.HttpProxy, resolution.HttpsProxy);
    }

    [Theory]
    [InlineData("http://127.0.0.1:7890")]
    [InlineData("127.0.0.1:7890")]
    [InlineData("127.0.0.1/")]
    public async Task ResolveAsync_Enabled_AcceptsPastedForms(string host)
    {
        var resolution = await CreateResolver().ResolveAsync(
            new ProxySettings { Enabled = true, Host = host, Port = 7890 }, CancellationToken.None);

        Assert.True(resolution.Enabled);
        Assert.Equal(new Uri("http://127.0.0.1:7890"), resolution.HttpProxy);
    }

    [Theory]
    [InlineData(null, 7890)]
    [InlineData("127.0.0.1", null)]
    [InlineData("127.0.0.1", 0)]
    [InlineData("127.0.0.1", 70000)]
    public async Task ResolveAsync_EnabledWithIncompleteAddress_FallsBackToDirect(string? host, int? port)
    {
        var resolution = await CreateResolver().ResolveAsync(
            new ProxySettings { Enabled = true, Host = host, Port = port }, CancellationToken.None);

        Assert.False(resolution.Enabled);
        Assert.Equal("manual:invalid", resolution.SourceDescription);
    }

    [Fact]
    public async Task ResolveAsync_SplitsBypassList()
    {
        var resolution = await CreateResolver().ResolveAsync(
            new ProxySettings
            {
                Enabled = true,
                Host = "127.0.0.1",
                Port = 7890,
                NoProxy = "localhost, *.local;127.0.0.1"
            },
            CancellationToken.None);

        Assert.Equal(["localhost", "*.local", "127.0.0.1"], resolution.BypassList);
    }

    [Fact]
    public void Validate_Disabled_IgnoresMissingAddress()
    {
        Assert.Empty(ProxySettingsValidator.Validate(new ProxySettings()));
    }

    [Fact]
    public void Validate_Enabled_ReportsMissingHostAndPort()
    {
        var errors = ProxySettingsValidator.Validate(new ProxySettings { Enabled = true });

        Assert.Contains(ProxySettingsValidator.HostRequired, errors);
        Assert.Contains(ProxySettingsValidator.PortRequired, errors);
    }

    [Fact]
    public void Validate_Enabled_ReportsOutOfRangePort()
    {
        var errors = ProxySettingsValidator.Validate(
            new ProxySettings { Enabled = true, Host = "127.0.0.1", Port = 70000 });

        Assert.Equal([ProxySettingsValidator.PortInvalid], errors);
    }
}
