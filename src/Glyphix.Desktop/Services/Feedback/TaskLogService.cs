using System.Collections.ObjectModel;
using Glyphix.Desktop.Services.Localization;
using Serilog;

namespace Glyphix.Desktop.Services.Feedback;

public enum TaskLogLevel
{
    Info,
    Success,
    Warning,
    Error
}

public sealed record TaskLogEntry(DateTimeOffset Timestamp, TaskLogLevel Level, string Message);

public interface ITaskLogService
{
    ObservableCollection<TaskLogEntry> Entries { get; }

    void Write(TaskLogLevel level, string messageKey, params object?[] args);

    void WriteText(TaskLogLevel level, string message);

    void Clear();
}

/// <summary>
/// 会话日志（设计文档 §14.4）：任务级事件只进内存集合 + 文件日志，不写数据库。
/// 所有集合修改经 IUiDispatcher，避免后台线程触碰控件集合。
/// </summary>
public sealed class TaskLogService : ITaskLogService
{
    private readonly ILocalizer _localizer;
    private readonly IUiDispatcher _dispatcher;

    public TaskLogService(ILocalizer localizer, IUiDispatcher dispatcher)
    {
        _localizer = localizer;
        _dispatcher = dispatcher;
    }

    public ObservableCollection<TaskLogEntry> Entries { get; } = [];

    public void Write(TaskLogLevel level, string messageKey, params object?[] args) =>
        WriteText(level, _localizer.Format(messageKey, args));

    public void WriteText(TaskLogLevel level, string message)
    {
        var entry = new TaskLogEntry(DateTimeOffset.Now, level, message);
        _dispatcher.Post(() =>
        {
            Entries.Add(entry);
            while (Entries.Count > 2000)
            {
                Entries.RemoveAt(0);
            }
        });

        var serilogLevel = level switch
        {
            TaskLogLevel.Error => Serilog.Events.LogEventLevel.Error,
            TaskLogLevel.Warning => Serilog.Events.LogEventLevel.Warning,
            _ => Serilog.Events.LogEventLevel.Information
        };

        Log.Write(serilogLevel, "{Message}", message);
    }

    public void Clear()
    {
        _dispatcher.Post(Entries.Clear);
    }
}
