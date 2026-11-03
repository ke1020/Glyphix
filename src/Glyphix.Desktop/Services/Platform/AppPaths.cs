using Glyphix.Platform;
using Serilog;

namespace Glyphix.Desktop.Services.Platform;

/// <summary>
/// 应用目录三平台实现（设计文档 §6.3）：启动时创建，失败降级到用户主目录并记录警告。
/// Linux 内部路径比较使用 Ordinal；路径不含显示名。
/// </summary>
public sealed class AppPaths : IAppPaths
{
    private AppPaths(string config, string data, string cache, string log)
    {
        ConfigDirectory = Ensure(config, "config");
        DataDirectory = Ensure(data, "data");
        CacheDirectory = Ensure(cache, "cache");
        LogDirectory = Ensure(log, "logs");
        ModelDirectory = Ensure(Path.Combine(DataDirectory, "models"), "models");
        DownloadDirectory = Ensure(Path.Combine(DataDirectory, "downloads"), "downloads");
        StagingDirectory = Ensure(Path.Combine(ModelDirectory, ".staging"), "staging");
    }

    public string ConfigDirectory { get; }

    public string DataDirectory { get; }

    public string CacheDirectory { get; }

    public string LogDirectory { get; }

    public string ModelDirectory { get; }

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
                Path.Combine(appData, "Glyphix", "logs")),

            PlatformKind.MacOS => new AppPaths(
                Path.Combine(appData, "Glyphix"),
                Path.Combine(appData, "Glyphix"),
                Path.Combine(home, "Library", "Caches", "Glyphix"),
                Path.Combine(home, "Library", "Logs", "Glyphix")),

            PlatformKind.Linux => new AppPaths(
                Path.Combine(Xdg("XDG_CONFIG_HOME", Path.Combine(home, ".config")), "Glyphix"),
                Path.Combine(Xdg("XDG_DATA_HOME", Path.Combine(home, ".local", "share")), "Glyphix"),
                Path.Combine(Xdg("XDG_CACHE_HOME", Path.Combine(home, ".cache")), "Glyphix"),
                Path.Combine(Xdg("XDG_STATE_HOME", Path.Combine(home, ".local", "state")), "Glyphix", "logs")),

            _ => new AppPaths(
                Path.Combine(home, ".glyphix"),
                Path.Combine(home, ".glyphix", "data"),
                Path.Combine(home, ".glyphix", "cache"),
                Path.Combine(home, ".glyphix", "logs"))
        };
    }

    private static string Xdg(string variable, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private static string Ensure(string path, string name)
    {
        try
        {
            Directory.CreateDirectory(path);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".glyphix", name);
            Directory.CreateDirectory(fallback);
            Log.Warning(ex, "创建目录失败，降级到 {Fallback}（原路径 {Path}）", fallback, path);
            return fallback;
        }
    }
}
