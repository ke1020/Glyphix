using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;

namespace Glyphix.Desktop.Services.Logging;

/// <summary>
/// 文件日志（Serilog）+ Microsoft.Extensions.Logging 桥接。
/// 日志只写本地用户日志目录，不写 .tmp/（规范 §14.10）。
/// </summary>
public static class AppLogger
{
    public static void Initialize(string logDirectory)
    {
        var path = Path.Combine(logDirectory, "glyphix-.log");

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.FromLogContext()
            .WriteTo.File(
                path,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                shared: false,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        Log.Information("日志已启动：{Path}", path);
    }

    public static ILoggerFactory CreateLoggerFactory() =>
        LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddSerilog(Log.Logger, dispose: false);
        });

    public static void Shutdown() => Log.CloseAndFlush();
}
