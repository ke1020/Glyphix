using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using Glyphix.Core.Domain;
using Glyphix.Core.Contracts;
using Glyphix.Core.Services;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;

namespace Glyphix.Desktop.ViewModels;

public sealed record PreviewLineViewModel(
    int Number,
    string Text,
    double Indent,
    string Meta,
    bool IsLowConfidence);

public sealed record WarningItemViewModel(string Text, bool IsWarning);

public sealed record FormatOption(string Code, string DisplayName);

/// <summary>
/// 结果预览（设计文档 §11.4）：只读分页预览、低置信度标记、警告卡片与导出。
/// </summary>
public sealed class ResultPreviewViewModel : ViewModelBase
{
    private const double LowConfidenceThreshold = 0.85;

    private readonly IResultStore _store;
    private readonly IExportService _export;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IClipboardService _clipboard;
    private readonly IToastService _toast;
    private readonly ITaskLogService _log;
    private readonly ISettingsStore _settings;

    private ResultItemViewModel? _selected;
    private int _pageIndex;
    private string _viewMode = "text";
    private string _engineText = "—";
    private string _languageText = "—";
    private string _pageCountText = "—";
    private string _durationText = "—";
    private string _confidenceText = "—";
    private string _completedText = "—";
    private FormatOption _selectedFormat;
    private bool _includeCoordinates;
    private bool _includeConfidence = true;
    private bool _mergePages = true;
    private bool _isExporting;

    public ResultPreviewViewModel(
        IResultStore store,
        IExportService export,
        IDialogService dialogs,
        IShellService shell,
        IClipboardService clipboard,
        IToastService toast,
        ITaskLogService log,
        ISettingsStore settings,
        ILocalizer localizer)
        : base(localizer)
    {
        _store = store;
        _export = export;
        _dialogs = dialogs;
        _shell = shell;
        _clipboard = clipboard;
        _toast = toast;
        _log = log;
        _settings = settings;

        Formats =
        [
            new FormatOption("txt", "TXT"),
            new FormatOption("json", "JSON"),
            new FormatOption("csv", "CSV"),
            new FormatOption("markdown", "Markdown")
        ];

        _selectedFormat = Formats.FirstOrDefault(item =>
            string.Equals(item.Code, settings.Current.LastExportFormat, StringComparison.OrdinalIgnoreCase)) ?? Formats[0];

        ExportCommand = new AsyncRelayCommand(ExportAsync);
        CopyCommand = new AsyncRelayCommand(CopyAsync);
        PreviousPageCommand = new RelayCommand(() => PageIndex--);
        NextPageCommand = new RelayCommand(() => PageIndex++);
        OpenResultDirectoryCommand = new AsyncRelayCommand(OpenResultDirectoryAsync);

        store.Added += HandleResultAdded;
        foreach (var item in store.Items)
        {
            Results.Add(new ResultItemViewModel(item, localizer));
        }

        SelectedResult = Results.FirstOrDefault();
    }

    public string Title => L("Result.PageTitle");

    public string Description => L("Result.PageDescription");

    public ObservableCollection<ResultItemViewModel> Results { get; } = [];

    public ObservableCollection<PreviewLineViewModel> Lines { get; } = [];

    public ObservableCollection<WarningItemViewModel> Warnings { get; } = [];

    /// <summary>全局瞬时反馈：子窗口同样从顶部居中弹出（与主窗口同一数据源）。</summary>
    public ObservableCollection<ToastMessage> Toasts => _toast.Messages;

    public IReadOnlyList<FormatOption> Formats { get; }

    public IAsyncRelayCommand ExportCommand { get; }

    /// <summary>复制当前视图（当前页文本或原始 JSON）到剪贴板。</summary>
    public IAsyncRelayCommand CopyCommand { get; }

    public IRelayCommand PreviousPageCommand { get; }

    public IRelayCommand NextPageCommand { get; }

    public IAsyncRelayCommand OpenResultDirectoryCommand { get; }

    public ResultItemViewModel? SelectedResult
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                _pageIndex = 0;
                RefreshPreview();
            }
        }
    }

    public bool HasSelection => SelectedResult is not null;

    public bool IsEmpty => Results.Count == 0;

    /// <summary>当前预览的文件名；窗口标题栏与页头用它标识“这一条结果”。</summary>
    public string CurrentFileName => SelectedResult?.FileName ?? string.Empty;

    /// <summary>当前预览的摘要（引擎 · 耗时 · 完成时间）。</summary>
    public string CurrentSummary => SelectedResult?.Subtitle ?? string.Empty;

    public int PageIndex
    {
        get => _pageIndex;
        set
        {
            if (!HasSelection)
            {
                return;
            }

            var clamped = Math.Clamp(value, 0, Math.Max(0, SelectedResult!.Record.Result.Pages.Count - 1));
            if (SetProperty(ref _pageIndex, clamped))
            {
                OnPropertyChanged(nameof(PageLabel));
                OnPropertyChanged(nameof(CanPrevious));
                OnPropertyChanged(nameof(CanNext));
                RefreshLines();
            }
        }
    }

    public string PageLabel => F("Result.PageNav", PageIndex + 1, SelectedResult?.Record.Result.Pages.Count ?? 0);

    public bool CanPrevious => PageIndex > 0 && HasSelection;

    public bool CanNext => HasSelection && PageIndex < (SelectedResult?.Record.Result.Pages.Count ?? 0) - 1;

    public bool IsTextMode
    {
        get => _viewMode == "text";
        set
        {
            if (value)
            {
                SetViewMode("text");
            }
        }
    }

    public bool IsLayoutMode
    {
        get => _viewMode == "layout";
        set
        {
            if (value)
            {
                SetViewMode("layout");
            }
        }
    }

    public bool IsRawMode
    {
        get => _viewMode == "raw";
        set
        {
            if (value)
            {
                SetViewMode("raw");
            }
        }
    }

    public string EngineText
    {
        get => _engineText;
        private set => SetProperty(ref _engineText, value);
    }

    public string LanguageText
    {
        get => _languageText;
        private set => SetProperty(ref _languageText, value);
    }

    public string PageCountText
    {
        get => _pageCountText;
        private set => SetProperty(ref _pageCountText, value);
    }

    public string DurationText
    {
        get => _durationText;
        private set => SetProperty(ref _durationText, value);
    }

    public string ConfidenceText
    {
        get => _confidenceText;
        private set => SetProperty(ref _confidenceText, value);
    }

    public string CompletedText
    {
        get => _completedText;
        private set => SetProperty(ref _completedText, value);
    }

    public FormatOption SelectedFormat
    {
        get => _selectedFormat;
        set => SetProperty(ref _selectedFormat, value);
    }

    public bool IncludeCoordinates
    {
        get => _includeCoordinates;
        set => SetProperty(ref _includeCoordinates, value);
    }

    public bool IncludeConfidence
    {
        get => _includeConfidence;
        set => SetProperty(ref _includeConfidence, value);
    }

    public bool MergePages
    {
        get => _mergePages;
        set => SetProperty(ref _mergePages, value);
    }

    public bool IsExporting
    {
        get => _isExporting;
        private set
        {
            if (SetProperty(ref _isExporting, value))
            {
                OnPropertyChanged(nameof(CanExport));
            }
        }
    }

    public bool CanExport => HasSelection && !IsExporting;

    public bool CanCopy => Lines.Count > 0;

    public string EmptyHint => L("Result.Empty");

    public bool HasWarnings => Warnings.Count > 0;

    public string ListTitle => L("Result.List.Title");

    public string TextModeLabel => L("Result.Mode.Text");

    public string LayoutModeLabel => L("Result.Mode.Layout");

    public string RawModeLabel => L("Result.Mode.Raw");

    public string InfoTitle => L("Result.Info.Title");

    public string InfoEngineLabel => L("Result.Info.Engine");

    public string InfoLanguageLabel => L("Result.Info.Language");

    public string InfoPagesLabel => L("Result.Info.Pages");

    public string InfoDurationLabel => L("Result.Info.Duration");

    public string InfoConfidenceLabel => L("Result.Info.Confidence");

    public string InfoCompletedLabel => L("Result.Info.Completed");

    public string WarningsTitle => F("Result.Warnings", Warnings.Count);

    public string ExportTitle => L("Result.Export.Title");

    public string ExportLabel => L("Result.Action.Export");

    public string CopyLabel => L("Result.Action.Copy");

    public string OpenOutputLabel => L("Result.Action.OpenOutputDirectory");

    public string CoordinatesLabel => L("Result.Export.Coordinates");

    public string ConfidenceLabel => L("Result.Export.Confidence");

    public string MergePagesLabel => L("Result.Export.MergePages");

    public string FormatLabel => L("Result.Export.Format");

    public void Select(ResultRecord record)
    {
        var item = Results.FirstOrDefault(result => ReferenceEquals(result.Record, record));
        if (item is null)
        {
            item = new ResultItemViewModel(record, Localizer);
            Results.Insert(0, item);
        }

        if (ReferenceEquals(_selected, item))
        {
            // 复用窗口打开同一条结果时 SetProperty 不会触发刷新，这里强制重算。
            RefreshPreview();
            return;
        }

        SelectedResult = item;
    }

    private void HandleResultAdded(object? sender, ResultRecord record)
    {
        if (Results.Any(item => ReferenceEquals(item.Record, record)))
        {
            return;
        }

        var item = new ResultItemViewModel(record, Localizer);
        Results.Insert(0, item);
        OnPropertyChanged(nameof(IsEmpty));

        if (SelectedResult is null)
        {
            SelectedResult = item;
        }
    }

    private void SetViewMode(string mode)
    {
        if (string.Equals(_viewMode, mode, StringComparison.Ordinal))
        {
            return;
        }

        _viewMode = mode;
        OnPropertyChanged(nameof(IsTextMode));
        OnPropertyChanged(nameof(IsLayoutMode));
        OnPropertyChanged(nameof(IsRawMode));
        RefreshLines();
    }

    private void RefreshPreview()
    {
        var record = SelectedResult?.Record;
        Lines.Clear();
        Warnings.Clear();
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CurrentFileName));
        OnPropertyChanged(nameof(CurrentSummary));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanPrevious));
        OnPropertyChanged(nameof(CanNext));
        OnPropertyChanged(nameof(PageLabel));

        if (record is null)
        {
            EngineText = "—";
            LanguageText = "—";
            PageCountText = "—";
            DurationText = "—";
            ConfidenceText = "—";
            CompletedText = "—";
            return;
        }

        EngineText = record.EngineName;
        LanguageText = LanguageNames.Display(record.Language, Localizer);
        PageCountText = record.Result.Pages.Count.ToString(CultureInfo.InvariantCulture);
        DurationText = UiFormat.Duration(record.Result.Duration);
        ConfidenceText = record.Result.AverageConfidence is { } confidence
            ? confidence.ToString("P1", CultureInfo.CurrentCulture)
            : "—";
        CompletedText = record.CompletedAt.ToString("HH:mm:ss", CultureInfo.CurrentCulture);

        foreach (var warning in record.Result.Warnings)
        {
            Warnings.Add(new WarningItemViewModel(
                warning.PageNumber is { } page
                    ? F(warning.MessageKey, page)
                    : L(warning.MessageKey),
                warning.Level >= OcrWarningLevel.Warning));
        }

        // 引擎已按页报过低置信度时不再重复提示（演示引擎的 DEMO_0002 即属此类）。
        var reportedPages = record.Result.Warnings
            .Where(warning => warning.PageNumber is { } page
                              && string.Equals(warning.MessageKey, "Result.Warning.LowConfidence", StringComparison.Ordinal))
            .Select(warning => warning.PageNumber!.Value)
            .ToHashSet();

        foreach (var pageNumber in record.Result.Pages
                     .Where(page => page.Blocks.Any(block => block.Confidence is { } value && value < LowConfidenceThreshold))
                     .Select(page => page.PageNumber)
                     .Where(pageNumber => !reportedPages.Contains(pageNumber))
                     .Distinct())
        {
            Warnings.Add(new WarningItemViewModel(F("Result.Warning.LowConfidence", pageNumber), true));
        }

        RefreshLines();
        OnPropertyChanged(nameof(WarningsTitle));
        OnPropertyChanged(nameof(HasWarnings));
    }

    private void RefreshLines()
    {
        Lines.Clear();
        OnPropertyChanged(nameof(CanCopy));

        var record = SelectedResult?.Record;
        if (record is null)
        {
            return;
        }

        if (string.Equals(_viewMode, "raw", StringComparison.Ordinal))
        {
            var json = ExportFormatter.Format(
                record.Result,
                new ExportOptions(IncludeCoordinates: true, IncludeConfidence: true, MergePages: true),
                "json");

            var index = 1;
            foreach (var line in json.Split('\n'))
            {
                Lines.Add(new PreviewLineViewModel(index++, line.TrimEnd('\r'), 0, string.Empty, false));
            }

            OnPropertyChanged(nameof(CanCopy));
            return;
        }

        var page = record.Result.Pages.ElementAtOrDefault(PageIndex);
        if (page is null)
        {
            return;
        }

        var isLayout = string.Equals(_viewMode, "layout", StringComparison.Ordinal);
        for (var i = 0; i < page.Blocks.Count; i++)
        {
            var block = page.Blocks[i];
            var low = block.Confidence is { } value && value < LowConfidenceThreshold;
            var indent = isLayout && page.Width > 0
                ? Math.Clamp(block.X / page.Width * 64, 0, 64)
                : 0;

            var meta = isLayout
                ? F(
                    "Result.Line.Bbox",
                    block.X.ToString("0", CultureInfo.InvariantCulture),
                    block.Y.ToString("0", CultureInfo.InvariantCulture),
                    block.Width.ToString("0", CultureInfo.InvariantCulture),
                    block.Height.ToString("0", CultureInfo.InvariantCulture),
                    block.Confidence is { } c ? c.ToString("P0", CultureInfo.CurrentCulture) : "—")
                : block.Confidence is { } confidence
                    ? confidence.ToString("P0", CultureInfo.CurrentCulture)
                    : string.Empty;

            Lines.Add(new PreviewLineViewModel(i + 1, block.Text, indent, meta, low));
        }

        OnPropertyChanged(nameof(PageLabel));
        OnPropertyChanged(nameof(CanPrevious));
        OnPropertyChanged(nameof(CanNext));
        OnPropertyChanged(nameof(CanCopy));
    }

    /// <summary>复制当前视图内容；预览是只读的，复制不改变结果。</summary>
    private async Task CopyAsync()
    {
        if (Lines.Count == 0)
        {
            return;
        }

        var text = string.Join(Environment.NewLine, Lines.Select(line => line.Text));
        var copied = await _clipboard.CopyAsync(text).ConfigureAwait(true);
        _toast.Show(copied ? "Toast.Copied" : "Toast.CopyFailed", copied ? ToastLevel.Success : ToastLevel.Error);
    }

    private async Task ExportAsync()
    {
        if (SelectedResult is null || IsExporting)
        {
            return;
        }

        var record = SelectedResult.Record;
        var extension = ExportFormatter.FileExtension(SelectedFormat.Code);
        var suggested = FileNameSanitizer.Sanitize(
            Path.GetFileNameWithoutExtension(record.SourcePath) + extension,
            OperatingSystem.IsWindows() ? FileNamePlatform.Windows : FileNamePlatform.Linux);

        IsExporting = true;
        try
        {
            var path = await _dialogs.PickSaveFileAsync(suggested, extension, SelectedFormat.DisplayName, CancellationToken.None)
                .ConfigureAwait(true);

            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var result = await _export.ExportAsync(
                record.Result,
                new ExportRequest(
                    SelectedFormat.Code,
                    path,
                    new ExportOptions(IncludeCoordinates, IncludeConfidence, MergePages)),
                CancellationToken.None).ConfigureAwait(true);

            if (result.Success)
            {
                _settings.Current.LastExportFormat = SelectedFormat.Code;
                _settings.Current.LastExportDirectory = Path.GetDirectoryName(result.DestinationPath);
                _settings.Save();
                _toast.Show("Toast.ExportSucceeded", ToastLevel.Success, Path.GetFileName(result.DestinationPath));
                _log.Write(TaskLogLevel.Success, "Log.Export.Succeeded", result.DestinationPath);
            }
            else
            {
                _toast.Show(result.ErrorMessageKey ?? "Toast.ExportFailed", ToastLevel.Error);
                _log.Write(TaskLogLevel.Error, "Log.Export.Failed", L(result.ErrorMessageKey ?? "Toast.ExportFailed"));
            }
        }
        finally
        {
            IsExporting = false;
        }
    }

    private async Task OpenResultDirectoryAsync()
    {
        var directory = _settings.Current.LastExportDirectory;
        var target = !string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory)
            ? directory
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        if (!await _shell.OpenFolderAsync(target).ConfigureAwait(true))
        {
            _toast.Show("Toast.OpenFolderFailed", ToastLevel.Error);
        }
    }

    protected override void OnLanguageChanged()
    {
        RefreshPreview();
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(ListTitle));
        OnPropertyChanged(nameof(TextModeLabel));
        OnPropertyChanged(nameof(LayoutModeLabel));
        OnPropertyChanged(nameof(RawModeLabel));
        OnPropertyChanged(nameof(InfoTitle));
        OnPropertyChanged(nameof(InfoEngineLabel));
        OnPropertyChanged(nameof(InfoLanguageLabel));
        OnPropertyChanged(nameof(InfoPagesLabel));
        OnPropertyChanged(nameof(InfoDurationLabel));
        OnPropertyChanged(nameof(InfoConfidenceLabel));
        OnPropertyChanged(nameof(InfoCompletedLabel));
        OnPropertyChanged(nameof(WarningsTitle));
        OnPropertyChanged(nameof(ExportTitle));
        OnPropertyChanged(nameof(ExportLabel));
        OnPropertyChanged(nameof(OpenOutputLabel));
        OnPropertyChanged(nameof(CoordinatesLabel));
        OnPropertyChanged(nameof(ConfidenceLabel));
        OnPropertyChanged(nameof(MergePagesLabel));
        OnPropertyChanged(nameof(FormatLabel));
        OnPropertyChanged(nameof(PageLabel));
    }

    protected override void DisposeCore()
    {
        _store.Added -= HandleResultAdded;
    }
}
