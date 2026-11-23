using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Glyphix.Desktop.Services.Logging;

/// <summary>
/// 文件日志（Serilog）+ Microsoft.Extensions.Logging 桥接。
/// 日志只写本地用户日志目录，不写 .tmp/（规范 §14.10）。
/// 级别由设置里的「调试模式」控制：开启时 Debug（记录下载/校验/安装细节），否则 Information。
/// </summary>
public static class AppLogger
{
    /// <summary>运行时可切换的级别开关；Serilog 与 MEL 桥接共享同一实例。</summary>
    private static readonly LoggingLevelSwitch LevelSwitch = new(LogEventLevel.Information);

    public static bool IsDebugEnabled => LevelSwitch.MinimumLevel <= LogEventLevel.Debug;

    public static void Initialize(string logDirectory, bool debugMode = false)
    {
        LevelSwitch.MinimumLevel = debugMode ? LogEventLevel.Debug : LogEventLevel.Information;

        var path = Path.Combine(logDirectory, "glyphix-.log");

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.ControlledBy(LevelSwitch)
            .Enrich.FromLogContext()
            .WriteTo.File(
                path,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                shared: false,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        Log.Information("日志已启动：{Path}（调试模式：{Debug}）", path, debugMode ? "开启" : "关闭");
    }

    /// <summary>运行时切换级别（设置页开关立即生效，无需重启）。</summary>
    public static void SetDebugMode(bool enabled)
    {
        var current = IsDebugEnabled;
        LevelSwitch.MinimumLevel = enabled ? LogEventLevel.Debug : LogEventLevel.Information;

        if (current != enabled)
        {
            Log.Information("调试模式已{State}", enabled ? "开启" : "关闭");
        }
    }

    /// <summary>
    /// 全局崩溃兜底：后台线程/未观察任务抛出的异常默认会让进程静默消失，
    /// 这里至少保证最后一条日志落盘（原生库崩溃不会走到这里，靠 exit code / coredump 定位）。
    /// </summary>
    public static void InstallCrashHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Fatal(e.ExceptionObject as Exception, "未处理异常，进程即将终止");
            Log.CloseAndFlush();
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "未观察的任务异常");
            e.SetObserved();
        };
    }

    /// <summary>
    /// MEL 侧不设门槛（Trace），由 Serilog 的级别开关统一过滤；
    /// 若在这里写死 Information，运行时的调试开关就不会对 <see cref="ILogger{T}"/> 生效。
    /// </summary>
    public static ILoggerFactory CreateLoggerFactory() =>
        LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Trace);
            builder.AddSerilog(Log.Logger, dispose: false);
        });

    public static void Shutdown() => Log.CloseAndFlush();
}
