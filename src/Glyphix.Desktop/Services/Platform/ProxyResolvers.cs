using System.Runtime.Versioning;
using Glyphix.Core.Configuration;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services.Platform;

/// <summary>代理读取基类：Manual 模式直接在本地构造，System 模式由平台实现。</summary>
public abstract class ProxyResolverBase : IProxyResolver
{
    private readonly ILogger _logger;

    protected ProxyResolverBase(ILogger logger) => _logger = logger;

    public async Task<ProxyResolution> ResolveAsync(ProxyMode mode, ProxySettings manual, CancellationToken token)
    {
        switch (mode)
        {
            case ProxyMode.None:
                return new ProxyResolution(false, null, null, [], "none");

            case ProxyMode.Manual:
                return FromManual(manual);

            default:
                return await ReadSystemAsync(token).ConfigureAwait(false);
        }
    }

    protected static ProxyResolution FromManual(ProxySettings manual)
    {
        var bypass = (manual.NoProxy ?? string.Empty)
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (string.IsNullOrWhiteSpace(manual.Host) || manual.Port is not { } port)
        {
            return new ProxyResolution(false, null, null, bypass, "manual:invalid");
        }

        var uri = new Uri($"http://{manual.Host.Trim()}:{port}");
        return new ProxyResolution(true, uri, uri, bypass, "manual");
    }

    protected ProxyResolution FromEnvironment()
    {
        var http = ReadEnvironment("HTTP_PROXY", "http_proxy");
        var https = ReadEnvironment("HTTPS_PROXY", "https_proxy");
        var bypass = (ReadEnvironment("NO_PROXY", "no_proxy") ?? string.Empty)
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var httpUri = Parse(http);
        var httpsUri = Parse(https) ?? httpUri;
        if (httpUri is null && httpsUri is null)
        {
            return new ProxyResolution(false, null, null, bypass, "system:none");
        }

        return new ProxyResolution(true, httpUri ?? httpsUri, httpsUri, bypass, "system:env");
    }

    protected ProxyResolution FallbackDirect(string source, Exception? ex)
    {
        // 读取失败回退为直连并记录一次警告（设计文档 §6.4）。
        _logger.LogWarning(ex, "系统代理读取失败，回退直连（来源 {Source}）", source);
        return new ProxyResolution(false, null, null, [], "system:unavailable");
    }

    protected abstract Task<ProxyResolution> ReadSystemAsync(CancellationToken token);

    private static string? ReadEnvironment(params string[] names)
    {
        foreach (var name in names)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    private static Uri? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Contains("://", StringComparison.Ordinal) ? value : "http://" + value;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri : null;
    }
}

/// <summary>Windows：读取 WinINET 代理设置（注册表 Internet Settings）。</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsProxyResolver : ProxyResolverBase
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    public WindowsProxyResolver(ILogger<WindowsProxyResolver> logger) : base(logger)
    {
    }

    protected override Task<ProxyResolution> ReadSystemAsync(CancellationToken token)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(KeyPath);
            if (key is null)
            {
                return Task.FromResult(new ProxyResolution(false, null, null, [], "system:none"));
            }

            var enabled = key.GetValue("ProxyEnable") is int value && value != 0;
            var server = key.GetValue("ProxyServer") as string;
            var overrides = key.GetValue("ProxyOverride") as string;

            if (!enabled || string.IsNullOrWhiteSpace(server))
            {
                return Task.FromResult(new ProxyResolution(false, null, null, SplitBypass(overrides), "system:none"));
            }

            var (http, https) = ParseServer(server);
            return Task.FromResult(new ProxyResolution(
                true,
                http ?? https,
                https ?? http,
                SplitBypass(overrides),
                "system:wininet"));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return Task.FromResult(FallbackDirect("wininet", ex));
        }
    }

    private static (Uri? Http, Uri? Https) ParseServer(string server)
    {
        Uri? http = null;
        Uri? https = null;

        foreach (var part in server.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pieces = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pieces.Length == 1)
            {
                var uri = new Uri("http://" + pieces[0]);
                return (uri, uri);
            }

            var uriValue = new Uri("http://" + pieces[1]);
            if (pieces[0].Equals("https", StringComparison.OrdinalIgnoreCase))
            {
                https = uriValue;
            }
            else
            {
                http = uriValue;
            }
        }

        return (http, https);
    }

    private static IReadOnlyList<string> SplitBypass(string? value) =>
        (value ?? string.Empty)
            .Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(item => item != "<local>")
            .ToArray();
}

/// <summary>macOS：SystemConfiguration 未接入（见差异报告），读取环境变量。</summary>
public sealed class MacProxyResolver : ProxyResolverBase
{
    public MacProxyResolver(ILogger<MacProxyResolver> logger) : base(logger)
    {
    }

    protected override Task<ProxyResolution> ReadSystemAsync(CancellationToken token)
    {
        try
        {
            return Task.FromResult(FromEnvironment());
        }
        catch (Exception ex) when (ex is InvalidOperationException or UriFormatException)
        {
            return Task.FromResult(FallbackDirect("env", ex));
        }
    }
}

/// <summary>Linux：环境变量优先（GSettings 未接入，见 Q-06 与差异报告）。</summary>
public sealed class LinuxProxyResolver : ProxyResolverBase
{
    public LinuxProxyResolver(ILogger<LinuxProxyResolver> logger) : base(logger)
    {
    }

    protected override Task<ProxyResolution> ReadSystemAsync(CancellationToken token)
    {
        try
        {
            return Task.FromResult(FromEnvironment());
        }
        catch (Exception ex) when (ex is InvalidOperationException or UriFormatException)
        {
            return Task.FromResult(FallbackDirect("env", ex));
        }
    }
}
