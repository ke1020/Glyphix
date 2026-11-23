using Glyphix.Platform;
using Serilog;

namespace Glyphix.Desktop.Services.Platform;

/// <summary>
/// 应用目录三平台实现（设计文档 §6.3）：启动时创建，失败降级并记录警告。
/// <para>
/// 模型与日志优先放在应用目录（<c>AppContext.BaseDirectory</c>），随解压位置走、卸载即清；
/// 应用目录不可写时（rpm/deb 的 <c>/opt/glyphix</c>、AppImage 只读挂载、绿色版解压到 Program Files）
/// 降级到各平台标准用户目录，而不是塞进隐藏目录。
/// </para>
/// <para>
/// 设 <c>GLYPHIX_HOME</c> 可强制把模型与日志放到指定位置（便携 U 盘、大容量盘、内网共享）。
/// </para>
/// Linux 内部路径比较使用 Ordinal；路径不含显示名。
/// </summary>
public sealed class AppPaths : IAppPaths
{
    /// <summary>环境变量：覆盖模型与日志的根目录（优先级最高）。</summary>
    public const string HomeEnvironmentVariable = "GLYPHIX_HOME";

    private AppPaths(string config, string data, string cache, string fallbackModel, string fallbackLog)
    {
        ConfigDirectory = Ensure(config, "config");
        DataDirectory = Ensure(data, "data");
        CacheDirectory = Ensure(cache, "cache");

        // 默认跟着应用目录走；显式指定 GLYPHIX_HOME 时以它为准（不再尝试应用目录）。
        var overridden = Environment.GetEnvironmentVariable(HomeEnvironmentVariable);
        var root = string.IsNullOrWhiteSpace(overridden) ? DefaultHomeDirectory() : overridden.Trim();

        ModelDirectory = Ensure(Path.Combine(root, "models"), "models", fallbackModel, requireWrite: true);
        // 随包模型/运行时只在应用目录里，不创建、不降级；不存在表示没有随包分发。
        BundledModelDirectory = Path.Combine(AppDirectory(), "bundled-models");
        BundledRuntimeDirectory = Path.Combine(AppDirectory(), "bundled-runtimes");
        LogDirectory = Ensure(Path.Combine(root, "logs"), "logs", fallbackLog, requireWrite: true);
        DownloadDirectory = Ensure(Path.Combine(DataDirectory, "downloads"), "downloads");
        StagingDirectory = Ensure(Path.Combine(ModelDirectory, ".staging"), "staging");
    }

    public string ConfigDirectory { get; }

    public string DataDirectory { get; }

    public string CacheDirectory { get; }

    public string LogDirectory { get; }

    public string ModelDirectory { get; }

    public string BundledModelDirectory { get; }

    public string BundledRuntimeDirectory { get; }

    public string DownloadDirectory { get; }

    public string StagingDirectory { get; }

    public static AppPaths Create()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        return PlatformRuntime.Kind switch
        {
            PlatformKind.Windows => new AppPaths(
                Path.Combine(appData, "Glyphix"),
                Path.Combine(localAppData, "Glyphix"),
                Path.Combine(localAppData, "Glyphix", "Cache"),
                Path.Combine(localAppData, "Glyphix", "models"),
                Path.Combine(appData, "Glyphix", "logs")),

            PlatformKind.MacOS => new AppPaths(
                Path.Combine(appData, "Glyphix"),
                Path.Combine(appData, "Glyphix"),
                Path.Combine(home, "Library", "Caches", "Glyphix"),
                Path.Combine(appData, "Glyphix", "models"),
                Path.Combine(home, "Library", "Logs", "Glyphix")),

            // rpm/deb 装 /opt、AppImage 只读挂载：降级到 XDG 用户目录，多用户各自一套模型。
            PlatformKind.Linux => new AppPaths(
                Path.Combine(Xdg("XDG_CONFIG_HOME", Path.Combine(home, ".config")), "Glyphix"),
                Path.Combine(Xdg("XDG_DATA_HOME", Path.Combine(home, ".local", "share")), "Glyphix"),
                Path.Combine(Xdg("XDG_CACHE_HOME", Path.Combine(home, ".cache")), "Glyphix"),
                Path.Combine(Xdg("XDG_DATA_HOME", Path.Combine(home, ".local", "share")), "Glyphix", "models"),
                Path.Combine(Xdg("XDG_STATE_HOME", Path.Combine(home, ".local", "state")), "Glyphix", "logs")),

            _ => new AppPaths(
                Path.Combine(home, ".glyphix"),
                Path.Combine(home, ".glyphix", "data"),
                Path.Combine(home, ".glyphix", "cache"),
                Path.Combine(home, ".glyphix", "data", "models"),
                Path.Combine(home, ".glyphix", "logs"))
        };
    }

    private static string Xdg(string variable, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    /// <summary>应用目录；单文件/异常宿主取不到时退回当前目录。</summary>
    private static string AppDirectory()
    {
        var baseDirectory = AppContext.BaseDirectory;
        return string.IsNullOrWhiteSpace(baseDirectory)
            ? Directory.GetCurrentDirectory()
            : baseDirectory;
    }

    /// <summary>
    /// 模型与日志的默认根目录。macOS 打包成 <c>.app</c> 时不能用应用目录：
    /// <c>/Applications</c> 下的 .app 通常对当前用户可写，写进去会破坏代码签名与公证。
    /// 因此 .app 内运行时固定用 <c>~/Library/Application Support/Glyphix</c>。
    /// </summary>
    private static string DefaultHomeDirectory()
    {
        var appDirectory = AppDirectory();
        var inBundle = PlatformRuntime.Kind == PlatformKind.MacOS
                       && appDirectory.Replace('\\', '/')
                           .Contains(".app/Contents/", StringComparison.OrdinalIgnoreCase);

        return inBundle
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Glyphix")
            : appDirectory;
    }

    /// <summary>
    /// 创建目录并（可选）确认可写；失败时降级到 <paramref name="fallbackPath"/>
    /// （缺省为 <c>~/.glyphix/{name}</c>）。
    /// 只读判断靠真实写一次探测文件：安装目录存在但属主是 root 时，<c>CreateDirectory</c> 不会报错。
    /// </summary>
    private static string Ensure(string path, string name, string? fallbackPath = null, bool requireWrite = false)
    {
        var fallback = fallbackPath
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".glyphix", name);

        try
        {
            Directory.CreateDirectory(path);
            if (requireWrite)
            {
                ProbeWrite(path);
            }

            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                Directory.CreateDirectory(fallback);
            }
            catch (Exception fallbackEx) when (fallbackEx is IOException or UnauthorizedAccessException)
            {
                // 降级目录也建不出来：返回原路径，由后续读写报错并留下更具体的日志。
                Log.Warning(fallbackEx, "降级目录也无法创建：{Fallback}", fallback);
                return path;
            }

            Log.Warning(ex, "目录不可用，降级到 {Fallback}（原路径 {Path}）", fallback, path);
            return fallback;
        }
    }

    private static void ProbeWrite(string path)
    {
        var probe = Path.Combine(path, $".write-probe-{Environment.ProcessId}");
        using var stream = new FileStream(
            probe, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
    }
}
