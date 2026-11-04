using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;
using Glyphix.Platform;

namespace Glyphix.Desktop.ViewModels;

/// <summary>
/// 外壳：导航 + 当前页面 + 标题栏状态 + 参数覆盖浮层宿主（设计文档 §8.1）。
/// 页面 ViewModel 由 DI 单例提供，保持队列与结果跨页面存活。
/// </summary>
public sealed class MainViewModel : ViewModelBase
{
    private readonly IAppPaths _paths;
    private readonly IResultWindowService _resultWindows;
    private readonly Dictionary<string, ViewModelBase> _pages;
    private NavItemViewModel? _selectedNav;
    private ViewModelBase? _currentPage;
    private string _badgeText = string.Empty;
    private bool _isReady;

    public MainViewModel(
        EngineCenterViewModel engineCenter,
        BatchViewModel batch,
        TaskLogViewModel taskLog,
        SettingsViewModel settings,
        IAppPaths paths,
        NavigationService navigation,
        IResultWindowService resultWindows,
        IToastService toast,
        ILocalizer localizer)
        : base(localizer)
    {
        _paths = paths;
        _resultWindows = resultWindows;
        Toasts = toast.Messages;
        DismissToastCommand = new RelayCommand<ToastMessage>(message =>
        {
            if (message is not null)
            {
                toast.Dismiss(message.Id);
            }
        });
        EngineCenter = engineCenter;
        Batch = batch;
        TaskLog = taskLog;
        Settings = settings;

        _pages = new Dictionary<string, ViewModelBase>(StringComparer.Ordinal)
        {
            [NavigationPages.Engine] = engineCenter,
            [NavigationPages.Batch] = batch,
            [NavigationPages.Log] = taskLog,
            [NavigationPages.Settings] = settings
        };

        NavItems =
        [
            new NavItemViewModel(NavigationPages.Batch, "Nav.Batch", FluentIcons.Common.Symbol.List, localizer, () => NavigateTo(NavigationPages.Batch)),
            new NavItemViewModel(NavigationPages.Engine, "Nav.Engine", FluentIcons.Common.Symbol.Database, localizer, () => NavigateTo(NavigationPages.Engine)),
            new NavItemViewModel(NavigationPages.Log, "Nav.Log", FluentIcons.Common.Symbol.Document, localizer, () => NavigateTo(NavigationPages.Log)),
            new NavItemViewModel(NavigationPages.Settings, "Nav.Settings", FluentIcons.Common.Symbol.Settings, localizer, () => NavigateTo(NavigationPages.Settings))
        ];

        navigation.NavigateHandler = NavigateTo;

        // 结果预览已并入任务队列：行内“查看结果”以独立窗口打开，不再占用导航页。
        navigation.OpenResultHandler = resultWindows.Show;

        batch.Tasks.CollectionChanged += (_, _) => UpdateBatchCount();
        batch.PropertyChanged += HandleBatchPropertyChanged;
        engineCenter.PropertyChanged += HandleEnginePropertyChanged;
        Batch.Override.PropertyChanged += HandleOverridePropertyChanged;
        _resultWindows.PropertyChanged += HandleResultWindowPropertyChanged;

        UpdateBatchCount();
        UpdateBadge();

        // 默认页跟随导航首项（批量任务），启动即可直接投放文件。
        NavigateTo(NavigationPages.Batch);
    }

    public string AppName => L("App.Name");

    public string AppSubtitle => L("App.Subtitle");

    public ObservableCollection<NavItemViewModel> NavItems { get; }

    public ObservableCollection<ToastMessage> Toasts { get; }

    public IRelayCommand<ToastMessage> DismissToastCommand { get; }

    public EngineCenterViewModel EngineCenter { get; }

    public BatchViewModel Batch { get; }

    public TaskLogViewModel TaskLog { get; }

    public SettingsViewModel Settings { get; }

    public OverrideDialogViewModel Override => Batch.Override;

    public CommunityToolkit.Mvvm.Input.IAsyncRelayCommand AddFilesCommand => Batch.AddFilesCommand;

    public bool IsOverrideOpen => Batch.Override.IsOpen;

    /// <summary>结果预览窗口打开时主窗口压暗并拦截交互。</summary>
    public bool IsPreviewOpen => _resultWindows.IsOpen;

    public NavItemViewModel? SelectedNav
    {
        get => _selectedNav;
        private set => SetProperty(ref _selectedNav, value);
    }

    public ViewModelBase? CurrentPage
    {
        get => _currentPage;
        private set => SetProperty(ref _currentPage, value);
    }

    public string BadgeText
    {
        get => _badgeText;
        private set => SetProperty(ref _badgeText, value);
    }

    public bool IsReady
    {
        get => _isReady;
        private set => SetProperty(ref _isReady, value);
    }

    public string ModelDirectoryText => F("Sidebar.ModelDirectory", _paths.ModelDirectory);

    public string VersionText => F("Sidebar.Version", AppInfo.Version);

    public string MinimizeTooltip => L("Window.Minimize");

    public string MaximizeTooltip => L("Window.Maximize");

    public string CloseTooltip => L("Window.Close");

    public void NavigateTo(string page)
    {
        if (!_pages.TryGetValue(page, out var target))
        {
            return;
        }

        CurrentPage = target;
        SelectedNav = NavItems.FirstOrDefault(item => string.Equals(item.Key, page, StringComparison.Ordinal));

        foreach (var item in NavItems)
        {
            item.IsActive = ReferenceEquals(item, SelectedNav);
        }

        if (string.Equals(page, NavigationPages.Engine, StringComparison.Ordinal))
        {
            EngineCenter.UpdateProxyNotice();
        }
    }

    public void UpdateBadge()
    {
        BadgeText = F("Window.ReadyBadge", EngineCenter.ReadyCount, EngineCenter.TotalCount);
        IsReady = EngineCenter.ReadyCount > 0;
    }

    private void UpdateBatchCount()
    {
        var batchNav = NavItems.FirstOrDefault(item => item.Key == NavigationPages.Batch);
        if (batchNav is not null)
        {
            batchNav.Count = Batch.Tasks.Count;
        }
    }

    private void HandleBatchPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BatchViewModel.TotalCount))
        {
            UpdateBatchCount();
        }
    }

    private void HandleEnginePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EngineCenterViewModel.ReadyCount) or nameof(EngineCenterViewModel.TotalCount))
        {
            UpdateBadge();
        }
    }

    private void HandleOverridePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OverrideDialogViewModel.IsOpen))
        {
            OnPropertyChanged(nameof(IsOverrideOpen));
        }
    }

    private void HandleResultWindowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IResultWindowService.IsOpen))
        {
            OnPropertyChanged(nameof(IsPreviewOpen));
        }
    }

    protected override void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(AppName));
        OnPropertyChanged(nameof(AppSubtitle));
        OnPropertyChanged(nameof(ModelDirectoryText));
        OnPropertyChanged(nameof(VersionText));
        OnPropertyChanged(nameof(MinimizeTooltip));
        OnPropertyChanged(nameof(MaximizeTooltip));
        OnPropertyChanged(nameof(CloseTooltip));
        UpdateBadge();
    }

    protected override void DisposeCore()
    {
        Batch.PropertyChanged -= HandleBatchPropertyChanged;
        EngineCenter.PropertyChanged -= HandleEnginePropertyChanged;
        Batch.Override.PropertyChanged -= HandleOverridePropertyChanged;
        foreach (var item in NavItems)
        {
            item.Dispose();
        }
    }
}
