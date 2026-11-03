using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Glyphix.Core.Domain;
using Glyphix.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services.Platform;

/// <summary>平台标识与能力（设计文档 §6.2）。</summary>
public sealed class PlatformService : IPlatformService
{
    public PlatformKind Kind => PlatformRuntime.Kind;

    public System.Runtime.InteropServices.Architecture Architecture => PlatformRuntime.Architecture;

    public string RuntimeIdentifier => PlatformRuntime.RuntimeIdentifier;

    public PlatformCapabilities Capabilities
    {
        get
        {
            var capabilities = PlatformCapabilities.SystemProxy | PlatformCapabilities.SecretStore;

            if (PlatformRuntime.Kind is PlatformKind.Windows or PlatformKind.MacOS)
            {
                capabilities |= PlatformCapabilities.Tray | PlatformCapabilities.NativeTitleBar;
            }

            if (PlatformRuntime.Kind == PlatformKind.Linux)
            {
                capabilities |= PlatformCapabilities.Tray;
                if (PlatformRuntime.IsWaylandSession)
                {
                    capabilities |= PlatformCapabilities.Wayland;
                }
            }

            return capabilities;
        }
    }
}

/// <summary>系统主题读取：Windows 注册表 / macOS defaults / Linux gsettings；失败回退深色。</summary>
public sealed class ThemeService : IThemeService
{
    private readonly ILogger<ThemeService> _logger;

    public ThemeService(ILogger<ThemeService> logger) => _logger = logger;

    public event EventHandler<AppTheme>? SystemThemeChanged;

    public async Task<AppTheme> GetSystemThemeAsync(CancellationToken token)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return ReadWindows();
            }

            if (OperatingSystem.IsMacOS())
            {
                var value = await ReadCommandAsync("defaults", ["read", "-g", "AppleInterfaceStyle"], token)
                    .ConfigureAwait(false);
                return value?.Contains("Dark", StringComparison.OrdinalIgnoreCase) == true ? AppTheme.Dark : AppTheme.Light;
            }

            if (OperatingSystem.IsLinux())
            {
                var value = await ReadCommandAsync(
                        "gsettings", ["get", "org.gnome.desktop.interface", "color-scheme"], token)
                    .ConfigureAwait(false);
                return value?.Contains("dark", StringComparison.OrdinalIgnoreCase) == true ? AppTheme.Dark : AppTheme.Light;
            }

            return AppTheme.Dark;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            _logger.LogWarning(ex, "读取系统主题失败，回退深色");
            return AppTheme.Dark;
        }
    }

    /// <summary>由外壳在系统主题变化时调用（Avalonia ActualThemeVariantChanged）。</summary>
    public void RaiseSystemThemeChanged(AppTheme theme) => SystemThemeChanged?.Invoke(this, theme);

    [SupportedOSPlatform("windows")]
    private static AppTheme ReadWindows()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value != 0 ? AppTheme.Light : AppTheme.Dark;
    }

    private static async Task<string?> ReadCommandAsync(string file, string[] args, CancellationToken token)
    {
        var info = new ProcessStartInfo
        {
            FileName = file,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            UseShellExecute = false
        };

        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        using var process = Process.Start(info);
        if (process is null)
        {
            return null;
        }

        var output = await process.StandardOutput.ReadToEndAsync(token).ConfigureAwait(false);
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        return output;
    }
}

/// <summary>原生依赖探测（Q-10：GPU 后端待确认，当前只报告 CPU 与已探测到的后端）。</summary>
public sealed class NativeDependencyProbe : INativeDependencyProbe
{
    private readonly ILogger<NativeDependencyProbe> _logger;
    private NativeCapabilities? _cached;

    public NativeDependencyProbe(ILogger<NativeDependencyProbe> logger) => _logger = logger;

    public Task<NativeCapabilities> ProbeAsync(CancellationToken token)
    {
        if (_cached is { } cached)
        {
            return Task.FromResult(cached);
        }

        var backend = "None";
        var gpu = false;

        if (PlatformRuntime.Kind == PlatformKind.Windows && NativeLibrary.TryLoad("DirectML.dll", out _))
        {
            backend = "DirectML";
            gpu = true;
        }
        else if (PlatformRuntime.Kind == PlatformKind.MacOS)
        {
            backend = "CoreML";
        }
        else if (PlatformRuntime.Kind == PlatformKind.Linux && NativeLibrary.TryLoad("libcuda.so.1", out _))
        {
            backend = "CUDA";
            gpu = true;
        }

        _cached = new NativeCapabilities(true, gpu, backend, []);
        _logger.LogInformation("平台探测完成：CPU 正常，GPU 后端 {Backend}", backend);
        return Task.FromResult(_cached);
    }
}

/// <summary>更新检查（Q-11：更新机制待确认，当前只返回“暂不可用”，不阻塞使用）。</summary>
public sealed class UpdateService : IUpdateService
{
    public Task<UpdateCheckResult> CheckAsync(CancellationToken token) =>
        Task.FromResult(new UpdateCheckResult(false, null, false, null, "Settings.Update.Unavailable"));
}

/// <summary>文件关联（设计文档 §6.7）：注册需安装包写入系统，运行时只查询状态。</summary>
public sealed class FileAssociation : IFileAssociation
{
    private readonly ILogger<FileAssociation> _logger;

    public FileAssociation(ILogger<FileAssociation> logger) => _logger = logger;

    public Task<FileAssociationState> GetStateAsync(CancellationToken token)
    {
        if (OperatingSystem.IsWindows())
        {
            return Task.FromResult(QueryWindows());
        }

        if (OperatingSystem.IsMacOS())
        {
            return Task.FromResult(FileAssociationState.Unsupported);
        }

        return Task.FromResult(OperatingSystem.IsLinux()
            ? FileAssociationState.NotRegistered
            : FileAssociationState.Unknown);
    }

    public Task<bool> RegisterAsync(CancellationToken token)
    {
        // 运行时不写注册表 / 不修改 .desktop（规范 §17.8），由安装包负责注册。
        _logger.LogInformation("文件关联注册由安装包完成，运行期跳过");
        return Task.FromResult(false);
    }

    [SupportedOSPlatform("windows")]
    private static FileAssociationState QueryWindows()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\Glyphix.Document");
        return key is null ? FileAssociationState.NotRegistered : FileAssociationState.Registered;
    }
}

/// <summary>平台服务注册：按运行时选择实现，缺失时回退并记录警告（设计文档 §17.10）。</summary>
public static class PlatformServiceCollectionExtensions
{
    public static IServiceCollection AddGlyphixPlatform(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IAppPaths>(_ => AppPaths.Create());
        services.AddSingleton<IPlatformService, PlatformService>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<INativeDependencyProbe, NativeDependencyProbe>();
        services.AddSingleton<IUpdateService, UpdateService>();
        services.AddSingleton<IFileAssociation, FileAssociation>();

        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<IProxyResolver, WindowsProxyResolver>();
            services.AddSingleton<ISecretStore, WindowsSecretStore>();
            services.AddSingleton<ISingleInstance>(_ => new WindowsSingleInstance());
            services.AddSingleton<IShellService, WindowsShellService>();
        }
        else if (OperatingSystem.IsMacOS())
        {
            services.AddSingleton<IProxyResolver, MacProxyResolver>();
            services.AddSingleton<ISecretStore, InMemorySecretStore>();
            services.AddSingleton<ISingleInstance>(sp =>
            {
                var paths = sp.GetRequiredService<IAppPaths>();
                return new UnixSingleInstance(paths.ConfigDirectory, paths.CacheDirectory);
            });
            services.AddSingleton<IShellService, MacShellService>();
        }
        else
        {
            services.AddSingleton<IProxyResolver, LinuxProxyResolver>();
            services.AddSingleton<ISecretStore, InMemorySecretStore>();
            services.AddSingleton<ISingleInstance>(sp =>
            {
                var paths = sp.GetRequiredService<IAppPaths>();
                return new UnixSingleInstance(paths.ConfigDirectory, paths.CacheDirectory);
            });
            services.AddSingleton<IShellService, LinuxShellService>();
        }

        return services;
    }
}
