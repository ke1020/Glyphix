using Avalonia;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Logging;
using Glyphix.Desktop.Services.Platform;
using Glyphix.Platform;
using Serilog;

namespace Glyphix.Desktop;

internal static class Program
{
    /// <summary>第一实例的通道；为空表示当前是第二实例。</summary>
    internal static IInstanceChannel? InstanceChannel { get; private set; }

    internal static ISingleInstance? SingleInstance { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        var paths = AppPaths.Create();
        AppLogger.Initialize(paths.LogDirectory);
        AppLogger.InstallCrashHandlers();
        StartupTrace.Mark("Main 入口");
        Log.Information(
            "构建版本：{Edition}（国内镜像：{Mirror}）",
            AppEdition.Name,
            AppEdition.StripMirrorSources ? "已移除" : "优先使用");

        try
        {
            SingleInstance = CreateSingleInstance(paths);
            if (!SingleInstance.TryAcquire(out var channel))
            {
                SingleInstance.ForwardAsync(args, CancellationToken.None).GetAwaiter().GetResult();
                Log.Information("已有实例在运行，已转发参数并退出");
                return 0;
            }

            InstanceChannel = channel;
            StartupTrace.Mark("单实例就绪");
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "应用启动失败");
            return 1;
        }
        finally
        {
            (SingleInstance as IDisposable)?.Dispose();
            AppLogger.Shutdown();
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static ISingleInstance CreateSingleInstance(IAppPaths paths)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsSingleInstance();
        }

        return new UnixSingleInstance(paths.ConfigDirectory, paths.CacheDirectory);
    }
}
