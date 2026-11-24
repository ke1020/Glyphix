using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Glyphix.Core.Domain;
using Glyphix.Media.LlamaCpp;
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
            var capabilities = PlatformCapabilities.SecretStore;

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

/// <summary>
/// 原生依赖探测：CPU 是否可用，以及 GPU 推理能不能真的跑起来。
/// <para>
/// GPU 版 llama.cpp 运行时由用户自行导入，所以这里两件事都要看：运行时目录里有没有后端库
/// （<c>libggml-cuda.so</c> 之类），以及系统驱动是否就绪。只看驱动会把「有显卡但装的是 CPU 版」
/// 误报成可用，届时 <c>-ngl</c> 不生效，用户只会觉得「开了 GPU 还是慢」。
/// </para>
/// </summary>
public sealed class NativeDependencyProbe : INativeDependencyProbe
{
    private readonly ILogger<NativeDependencyProbe> _logger;
    private readonly IAppPaths _paths;
    private readonly IPlatformService _platform;
    private NativeCapabilities? _cached;

    public NativeDependencyProbe(
        ILogger<NativeDependencyProbe> logger,
        IAppPaths paths,
        IPlatformService platform)
    {
        _logger = logger;
        _paths = paths;
        _platform = platform;
    }

    public async Task<NativeCapabilities> ProbeAsync(CancellationToken token)
    {
        if (_cached is { } cached)
        {
            return cached;
        }

        var runtime = RuntimeGpuProbe.Detect(
            Path.Combine(_paths.DataDirectory, "tools", "llama.cpp", _platform.RuntimeIdentifier));

        // 运行时带后端库就以它为准；否则报告系统支持的后端，让用户知道「差的是运行时包」。
        var backend = runtime.Backend != RuntimeGpuBackend.None
            ? runtime.Backend.ToString()
            : RuntimeGpuProbe.DetectSystemBackend().ToString();

        // 驱动层面能跑哪些后端：调用方据此只列出本机可安装的运行时变体。
        var drivers = RuntimeGpuProbe.DetectAvailableDrivers();
        var families = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cpu" };
        foreach (var driver in drivers)
        {
            switch (driver)
            {
                case RuntimeGpuBackend.Cuda:
                    families.Add("cuda");
                    break;
                case RuntimeGpuBackend.Vulkan:
                    families.Add("vulkan");
                    break;
                case RuntimeGpuBackend.Metal:
                    families.Add("metal");
                    break;
                case RuntimeGpuBackend.Hip:
                    families.Add("rocm");
                    break;
            }
        }

        // CUDA 13 运行时要求 580+ 驱动：读 nvidia-smi 的主版本号，用来筛掉 cuda-13.x 变体。
        var cudaDriverMajor = drivers.Contains(RuntimeGpuBackend.Cuda)
            ? ParseDriverMajor(await TryReadNvidiaDriverAsync(token).ConfigureAwait(false))
            : null;

        _cached = new NativeCapabilities(true, runtime.Usable, backend, [])
        {
            AvailableBackends = families,
            CudaDriverMajor = cudaDriverMajor
        };
        _logger.LogInformation(
            "平台探测完成：CPU 正常，运行时后端 {Backend}（后端库 {Libraries}，驱动 {Driver}），GPU 推理 {State}；可安装后端 {Families}，NVIDIA 驱动 {CudaDriver}",
            backend,
            runtime.Libraries.Count == 0 ? "无" : string.Join(", ", runtime.Libraries),
            runtime.DriverAvailable ? "就绪" : "缺失",
            runtime.Usable ? "启用" : "未启用",
            string.Join(", ", families),
            cudaDriverMajor?.ToString() ?? "未知");
        return _cached;
    }

    /// <summary>读 NVIDIA 驱动版本（<c>nvidia-smi --query-gpu=driver_version</c>）；没装或超时返回 null。</summary>
    private static async Task<string?> TryReadNvidiaDriverAsync(CancellationToken token)
    {
        var info = new ProcessStartInfo
        {
            FileName = "nvidia-smi",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            UseShellExecute = false
        };
        info.ArgumentList.Add("--query-gpu=driver_version");
        info.ArgumentList.Add("--format=csv,noheader");

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var process = Process.Start(info);
            if (process is null)
            {
                return null;
            }

            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
            or IOException
            or InvalidOperationException
            or OperationCanceledException)
        {
            // 没有 nvidia-smi / 超时：当作驱动版本未知，不因此隐藏 CUDA 变体。
            return null;
        }
    }

    /// <summary>驱动版本字符串（<c>551.61</c> / <c>550.54.14</c>）→ 主版本号。</summary>
    internal static int? ParseDriverMajor(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        var first = version.Split('-', ' ')[0].Trim();
        return Version.TryParse(first, out var parsed) ? parsed.Major : null;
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

        // 代理只支持手动配置，与平台无关，无需按 OS 分派。
        services.AddSingleton<IProxyResolver, ManualProxyResolver>();

        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<ISecretStore, WindowsSecretStore>();
            services.AddSingleton<ISingleInstance>(_ => new WindowsSingleInstance());
            services.AddSingleton<IShellService, WindowsShellService>();
        }
        else if (OperatingSystem.IsMacOS())
        {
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
