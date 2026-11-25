using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;

namespace Glyphix.Desktop.ViewModels;

/// <summary>
/// 外壳：导航 + 当前页面 + 标题栏状态 + 参数覆盖浮层宿主（设计文档 §8.1）。
/// 页面 ViewModel 由 DI 单例提供，保持队列与结果跨页面存活。
/// </summary>
public sealed class MainViewModel : ViewModelBase
{
    private readonly IToastService _toast;
    private readonly IAppConfigStore _appConfig;
    private readonly Dictionary<string, ViewModelBase> _pages;
    private NavItemViewModel? _selectedNav;
    private ViewModelBase? _currentPage;
    private string _badgeText = string.Empty;
    private bool _isReady;
    private bool _isDragOver;

    public MainViewModel(
        EngineCenterViewModel engineCenter,
        BatchViewModel batch,
        AiModelsViewModel aiModels,
        TaskLogViewModel taskLog,
        SettingsViewModel settings,
        AboutViewModel about,
        NavigationService navigation,
        IResultWindowService resultWindows,
        IToastService toast,
        IAppConfigStore appConfig,
        ILocalizer localizer)
        : base(localizer)
    {
        _toast = toast;
        _appConfig = appConfig;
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
            [NavigationPages.Settings] = settings,
            [NavigationPages.About] = about
        };

        NavItems =
        [
            new NavItemViewModel(NavigationPages.Batch, "Nav.Batch", FluentIcons.Common.Symbol.TaskListSquare, localizer, () => NavigateTo(NavigationPages.Batch)),
            new NavItemViewModel(NavigationPages.Engine, "Nav.Engine", FluentIcons.Common.Symbol.Engine, localizer, () => NavigateTo(NavigationPages.Engine)),
            new NavItemViewModel(NavigationPages.Log, "Nav.Log", FluentIcons.Common.Symbol.TextBulletListSquare, localizer, () => NavigateTo(NavigationPages.Log)),
            new NavItemViewModel(NavigationPages.Settings, "Nav.Settings", FluentIcons.Common.Symbol.Settings, localizer, () => NavigateTo(NavigationPages.Settings)),
            new NavItemViewModel(NavigationPages.About, "Nav.About", FluentIcons.Common.Symbol.Info, localizer, () => NavigateTo(NavigationPages.About))
        ];

        // 校对关闭（appconfig features.enableAi）：在线模型页连入口一起不出现。
        if (AiFeaturesEnabled)
        {
            _pages[NavigationPages.AiModels] = aiModels;
            NavItems.Insert(
                2,
                new NavItemViewModel(NavigationPages.AiModels, "Nav.AiModels", FluentIcons.Common.Symbol.BoxMultiple, localizer, () => NavigateTo(NavigationPages.AiModels)));
        }

        navigation.NavigateHandler = NavigateTo;

        // 结果预览已并入任务队列：行内“查看结果”以独立窗口打开，不再占用导航页。
        navigation.OpenResultHandler = resultWindows.Show;

        batch.Tasks.CollectionChanged += (_, _) => UpdateBatchCount();
        batch.PropertyChanged += HandleBatchPropertyChanged;
        engineCenter.PropertyChanged += HandleEnginePropertyChanged;
        Batch.Override.PropertyChanged += HandleOverridePropertyChanged;

        UpdateBatchCount();
        UpdateBadge();

        // 默认页跟随导航首项（批量任务），启动即可直接投放文件。
        NavigateTo(NavigationPages.Batch);
    }

    /// <summary>全局配置是否启用校对（在线模型接入 + AI 校对），默认关闭。</summary>
    public bool AiFeaturesEnabled => _appConfig.Current.Features.EnableAi;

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

    public string VersionText => F("Sidebar.Version", AppInfo.Version);

    /// <summary>拖拽悬停在窗口上：显示全窗提示层（View 只负责事件转发）。</summary>
    public bool IsDragOver
    {
        get => _isDragOver;
        private set => SetProperty(ref _isDragOver, value);
    }

    public string DropHintTitle => L("Drop.Hint.Title");

    public string DropHintDetail => L("Drop.Hint.Detail");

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

        // 页面级刷新（如批次页重算已安装档位）：不等待，失败由页面自己记日志。
        if (target is IPageActivation activation)
        {
            _ = activation.OnNavigatedToAsync();
        }

        SelectedNav = NavItems.FirstOrDefault(item => string.Equals(item.Key, page, StringComparison.Ordinal));

        foreach (var item in NavItems)
        {
            item.IsActive = ReferenceEquals(item, SelectedNav);
        }
    }

    public void UpdateBadge()
    {
        BadgeText = F("Window.ReadyBadge", EngineCenter.ReadyCount, EngineCenter.TotalCount);
        IsReady = EngineCenter.ReadyCount > 0;
    }

    /// <summary>拖拽进入窗口：显示提示层（重复调用不重复通知）。</summary>
    public void BeginDragOver()
    {
        if (!_isDragOver)
        {
            IsDragOver = true;
        }
    }

    /// <summary>拖拽离开、放下或窗口失焦：收起提示层。</summary>
    public void EndDragOver()
    {
        if (_isDragOver)
        {
            IsDragOver = false;
        }
    }

    /// <summary>
    /// 窗口拖放入口：文档加入识别队列，离线包（.zip 模型包 / 运行时包）交给引擎中心导入。
    /// 两类同时拖入时先加队列再导包；只有文档时跳过数由批量页统一提示。
    /// </summary>
    public async Task HandleDroppedPathsAsync(
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken = default)
    {
        var dropped = FileDropClassifier.Expand(paths);

        if (dropped.Documents.Count > 0)
        {
            NavigateTo(NavigationPages.Batch);
            Batch.AddPaths(dropped.Documents);
        }

        if (dropped.Packages.Count > 0)
        {
            NavigateTo(NavigationPages.Engine);
            await EngineCenter.ImportPackagesAsync(dropped.Packages, cancellationToken).ConfigureAwait(true);

            if (dropped.UnsupportedCount > 0)
            {
                _toast.Show("Toast.FilesAddSkipped", ToastLevel.Warning, dropped.UnsupportedCount);
            }
        }

        if (dropped.Documents.Count == 0 && dropped.Packages.Count == 0)
        {
            _toast.Show("Toast.FilesAddEmpty", ToastLevel.Warning);
        }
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

    protected override void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(AppName));
        OnPropertyChanged(nameof(AppSubtitle));
        OnPropertyChanged(nameof(VersionText));
        OnPropertyChanged(nameof(DropHintTitle));
        OnPropertyChanged(nameof(DropHintDetail));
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
