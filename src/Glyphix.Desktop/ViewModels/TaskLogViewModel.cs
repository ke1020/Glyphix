using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;
using Glyphix.Platform;

namespace Glyphix.Desktop.ViewModels;

public sealed record LogLineViewModel(string Time, string LevelText, string LevelKind, string Message)
{
    /// <summary>等级标签着色用；XAML 通过 Classes.xxx 绑定，避免在 View 里写转换器。</summary>
    public bool IsSuccess => LevelKind == "success";

    public bool IsWarning => LevelKind == "warning";

    public bool IsError => LevelKind == "danger";
}

public sealed record LogFilterOption(TaskLogLevel? Value, string DisplayName);

/// <summary>任务日志页：按等级筛选、复制、清空、打开日志目录（设计文档 §14.4）。</summary>
public sealed class TaskLogViewModel : ViewModelBase
{
    private readonly ITaskLogService _log;
    private readonly IClipboardService _clipboard;
    private readonly IShellService _shell;
    private readonly IAppPaths _paths;
    private readonly IToastService _toast;

    private LogFilterOption _selectedFilter;

    public TaskLogViewModel(
        ITaskLogService log,
        IClipboardService clipboard,
        IShellService shell,
        IAppPaths paths,
        IToastService toast,
        ILocalizer localizer)
        : base(localizer)
    {
        _log = log;
        _clipboard = clipboard;
        _shell = shell;
        _paths = paths;
        _toast = toast;

        Filters =
        [
            new LogFilterOption(null, L("Log.Filter.All")),
            new LogFilterOption(TaskLogLevel.Success, L("Log.Filter.Success")),
            new LogFilterOption(TaskLogLevel.Warning, L("Log.Filter.Warning")),
            new LogFilterOption(TaskLogLevel.Error, L("Log.Filter.Error"))
        ];

        _selectedFilter = Filters[0];

        CopyAllCommand = new AsyncRelayCommand(CopyAllAsync);
        ClearCommand = new RelayCommand(Clear);
        OpenDirectoryCommand = new AsyncRelayCommand(OpenDirectoryAsync);

        _log.Entries.CollectionChanged += HandleEntriesChanged;
        Rebuild();
    }

    public string Title => L("Log.PageTitle");

    public string Description => L("Log.PageDescription");

    public string CardTitle => L("Log.Card.Title");

    public string EmptyHint => L("Log.Empty");

    public string CopyAllLabel => L("Log.Action.CopyAll");

    public string ClearLabel => L("Log.Action.Clear");

    public string OpenDirectoryLabel => L("Log.Action.OpenDirectory");

    public IReadOnlyList<LogFilterOption> Filters { get; private set; }

    public ObservableCollection<LogLineViewModel> VisibleEntries { get; } = [];

    public IAsyncRelayCommand CopyAllCommand { get; }

    public IRelayCommand ClearCommand { get; }

    public IAsyncRelayCommand OpenDirectoryCommand { get; }

    public LogFilterOption SelectedFilter
    {
        get => _selectedFilter;
        set
        {
            if (SetProperty(ref _selectedFilter, value))
            {
                Rebuild();
            }
        }
    }

    public bool IsEmpty => VisibleEntries.Count == 0;

    public string CountText => F("Log.Count", VisibleEntries.Count);

    private void HandleEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void Rebuild()
    {
        VisibleEntries.Clear();

        foreach (var entry in _log.Entries)
        {
            if (_selectedFilter.Value is { } level && entry.Level != level)
            {
                continue;
            }

            VisibleEntries.Add(ToLine(entry));
        }

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CountText));
    }

    private LogLineViewModel ToLine(TaskLogEntry entry) => new(
        entry.Timestamp.ToString("HH:mm:ss", System.Globalization.CultureInfo.CurrentCulture),
        LevelText(entry.Level),
        LevelKind(entry.Level),
        entry.Message);

    private string LevelText(TaskLogLevel level) => level switch
    {
        TaskLogLevel.Success => L("Log.Level.Success"),
        TaskLogLevel.Warning => L("Log.Level.Warning"),
        TaskLogLevel.Error => L("Log.Level.Error"),
        _ => L("Log.Level.Info")
    };

    private static string LevelKind(TaskLogLevel level) => level switch
    {
        TaskLogLevel.Success => "success",
        TaskLogLevel.Warning => "warning",
        TaskLogLevel.Error => "danger",
        _ => "muted"
    };

    private async Task CopyAllAsync()
    {
        if (VisibleEntries.Count == 0)
        {
            _toast.Show("Log.Empty", ToastLevel.Warning);
            return;
        }

        var builder = new StringBuilder();
        foreach (var line in VisibleEntries)
        {
            builder.Append(line.Time).Append(" [").Append(line.LevelText).Append("] ").AppendLine(line.Message);
        }

        var copied = await _clipboard.CopyAsync(builder.ToString()).ConfigureAwait(true);
        _toast.Show(copied ? "Toast.Copied" : "Toast.CopyFailed", copied ? ToastLevel.Success : ToastLevel.Error);
    }

    private void Clear()
    {
        _log.Clear();
        Rebuild();
    }

    private async Task OpenDirectoryAsync()
    {
        if (!await _shell.OpenFolderAsync(_paths.LogDirectory).ConfigureAwait(true))
        {
            _toast.Show("Toast.OpenFolderFailed", ToastLevel.Error);
        }
    }

    protected override void OnLanguageChanged()
    {
        var index = Filters.ToList().FindIndex(item => item.Value == _selectedFilter.Value);
        var filters = new List<LogFilterOption>
        {
            new(null, L("Log.Filter.All")),
            new(TaskLogLevel.Success, L("Log.Filter.Success")),
            new(TaskLogLevel.Warning, L("Log.Filter.Warning")),
            new(TaskLogLevel.Error, L("Log.Filter.Error"))
        };

        Filters = filters;
        _selectedFilter = filters[Math.Clamp(index, 0, filters.Count - 1)];
        OnPropertyChanged(nameof(Filters));
        OnPropertyChanged(nameof(SelectedFilter));
        OnPropertyChanged(nameof(CountText));
        Rebuild();
    }

    protected override void DisposeCore()
    {
        _log.Entries.CollectionChanged -= HandleEntriesChanged;
    }
}
