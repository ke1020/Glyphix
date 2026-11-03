using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Desktop.Services;
using Glyphix.Media;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.ViewModels;

/// <summary>引擎中心：清单驱动、平台能力可见、模型安装状态来自磁盘（设计文档 §12）。</summary>
public sealed class EngineCenterViewModel : ViewModelBase
{
    private readonly IModelCatalogClient _catalog;
    private readonly IEngineRegistry _registry;
    private readonly IEngineRegistryUpdater _updater;
    private readonly ICatalogStatus _catalogStatus;
    private readonly IModelInstallService _install;
    private readonly IPlatformService _platform;
    private readonly IAppPaths _paths;
    private readonly IShellService _shell;
    private readonly IToastService _toast;
    private readonly ITaskLogService _log;
    private readonly IUiDispatcher _dispatcher;
    private readonly INativeDependencyProbe _probe;
    private readonly INavigationService _navigation;
    private readonly ISettingsStore _settings;
    private readonly ILogger<EngineCenterViewModel> _logger;

    private EngineItemViewModel? _selectedEngine;
    private bool _isLoading;
    private bool _isBannerVisible;
    private string _bannerText = string.Empty;
    private string _statBackend = "—";
    private string _statLatency = "—";
    private string _statLanguages = "—";
    private string _statDisk = "—";
    private string _statDiskCaption = string.Empty;
    private string _proxyNotice = string.Empty;
    private string _catalogSourceText = string.Empty;

    public EngineCenterViewModel(
        IModelCatalogClient catalog,
        IEngineRegistry registry,
        IEngineRegistryUpdater updater,
        ICatalogStatus catalogStatus,
        IModelInstallService install,
        IPlatformService platform,
        IAppPaths paths,
        IShellService shell,
        IToastService toast,
        ITaskLogService log,
        IUiDispatcher dispatcher,
        INativeDependencyProbe probe,
        INavigationService navigation,
        ISettingsStore settings,
        ILocalizer localizer,
        ILogger<EngineCenterViewModel> logger)
        : base(localizer)
    {
        _catalog = catalog;
        _registry = registry;
        _updater = updater;
        _catalogStatus = catalogStatus;
        _install = install;
        _platform = platform;
        _paths = paths;
        _shell = shell;
        _toast = toast;
        _log = log;
        _dispatcher = dispatcher;
        _probe = probe;
        _navigation = navigation;
        _settings = settings;
        _logger = logger;

        RefreshCommand = new AsyncRelayCommand(() => LoadAsync(forceRefresh: true, CancellationToken.None));
        OpenModelDirectoryCommand = new AsyncRelayCommand(OpenModelDirectoryAsync);
        ChangeCatalogSourceCommand = new RelayCommand(() => _navigation.NavigateTo(NavigationPages.Settings));
        GoSettingsCommand = new RelayCommand(() => _navigation.NavigateTo(NavigationPages.Settings));
        OpenLogsCommand = new RelayCommand(() => _navigation.NavigateTo(NavigationPages.Log));
        SelectEngineCommand = new RelayCommand<EngineItemViewModel>(SelectEngine);

        ProxyNotice = F("Engine.Notice.ProxyMode", L("Settings.Proxy.Mode.None"));
        CatalogSourceText = F("Engine.Notice.CatalogSourceValue", L("Engine.Catalog.Loading"));
    }

    public string Title => L("Engine.PageTitle");

    public string Description => L("Engine.PageDescription");

    public ObservableCollection<EngineItemViewModel> Engines { get; } = [];

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand OpenModelDirectoryCommand { get; }

    public IRelayCommand ChangeCatalogSourceCommand { get; }

    public IRelayCommand GoSettingsCommand { get; }

    public IRelayCommand OpenLogsCommand { get; }

    public IRelayCommand<EngineItemViewModel> SelectEngineCommand { get; }

    public IReadOnlyList<ModelItemViewModel> Models => SelectedEngine?.Models ?? [];

    public EngineItemViewModel? SelectedEngine
    {
        get => _selectedEngine;
        set
        {
            if (ReferenceEquals(_selectedEngine, value))
            {
                return;
            }

            if (_selectedEngine is not null)
            {
                _selectedEngine.IsSelected = false;
            }

            if (SetProperty(ref _selectedEngine, value))
            {
                if (_selectedEngine is not null)
                {
                    _selectedEngine.IsSelected = true;
                }

                OnPropertyChanged(nameof(Models));
                OnPropertyChanged(nameof(ModelsHeader));
                OnPropertyChanged(nameof(HasSelection));
                UpdateStats();
            }
        }
    }

    public bool HasSelection => SelectedEngine is not null;

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public bool IsEmpty => Engines.Count == 0 && !IsLoading;

    public bool IsBannerVisible
    {
        get => _isBannerVisible;
        private set => SetProperty(ref _isBannerVisible, value);
    }

    public string BannerText
    {
        get => _bannerText;
        private set => SetProperty(ref _bannerText, value);
    }

    public string StatBackend
    {
        get => _statBackend;
        private set => SetProperty(ref _statBackend, value);
    }

    public string StatLatency
    {
        get => _statLatency;
        private set => SetProperty(ref _statLatency, value);
    }

    public string StatLanguages
    {
        get => _statLanguages;
        private set => SetProperty(ref _statLanguages, value);
    }

    public string StatDisk
    {
        get => _statDisk;
        private set => SetProperty(ref _statDisk, value);
    }

    public string StatDiskCaption
    {
        get => _statDiskCaption;
        private set => SetProperty(ref _statDiskCaption, value);
    }

    public string ProxyNotice
    {
        get => _proxyNotice;
        private set => SetProperty(ref _proxyNotice, value);
    }

    public string CatalogSourceText
    {
        get => _catalogSourceText;
        private set => SetProperty(ref _catalogSourceText, value);
    }

    public string StatBackendLabel => L("Engine.Stat.Backend");

    public string StatLatencyLabel => L("Engine.Stat.AverageLatency");

    public string StatLanguagesLabel => L("Engine.Stat.Languages");

    public string StatDiskLabel => L("Engine.Stat.DiskUsage");

    public string OpenModelDirectoryLabel => L("Engine.Action.OpenModelDirectory");

    public string RefreshLabel => L("Engine.Action.RefreshCatalog");

    /// <summary>
    /// 模型表按“系列”分组：一个引擎即一个系列，标题展示系列名与档位数量，
    /// 保证同一系列的不同档位聚在一起而不是散成多张引擎卡。
    /// </summary>
    public string ModelsHeader => SelectedEngine is { } engine
        ? F("Engine.Models.SeriesHeader", engine.Name, engine.Models.Count)
        : L("Engine.Models.Header");

    public string ModelHeader_Name => L("Model.Header.Model");

    public string ModelHeader_Language => L("Model.Header.Language");

    public string ModelHeader_Size => L("Model.Header.Size");

    public string ModelHeader_Status => L("Model.Header.Status");

    public string ModelHeader_Progress => L("Model.Header.Progress");

    public string ModelHeader_Actions => L("Model.Header.Actions");

    public string ChangeCatalogSourceLabel => L("Engine.Action.ChangeCatalogSource");

    public string OpenLogsLabel => L("Engine.Action.OpenLogs");

    public string GoSettingsLabel => L("Engine.Notice.GoSettings");

    public string ReadySummary
    {
        get
        {
            var ready = Engines.Count(engine => engine.IsReady);
            return $"{ready}/{Engines.Count}";
        }
    }

    public int ReadyCount => Engines.Count(engine => engine.IsReady);

    public int TotalCount => Engines.Count;

    public async Task LoadAsync(bool forceRefresh, CancellationToken token)
    {
        if (IsLoading)
        {
            return;
        }

        IsLoading = true;
        try
        {
            var descriptors = await _catalog
                .FetchCatalogAsync(new CatalogQuery(_platform.RuntimeIdentifier, forceRefresh), token)
                .ConfigureAwait(true);

            _updater.Update(descriptors);
            BuildEngines(descriptors);
            IsBannerVisible = false;
            UpdateCatalogInfo();
            UpdateProxyNotice();
            _log.Write(TaskLogLevel.Success, "Log.Catalog.Refreshed", descriptors.Count, DescribeSource());
            await RefreshModelStatesAsync(token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 用户切换页面/关闭窗口，不需要提示。
        }
        catch (CatalogException ex)
        {
            IsBannerVisible = true;
            BannerText = L(ex.MessageKey);
            _log.Write(TaskLogLevel.Error, "Log.Catalog.Failed", L(ex.MessageKey));
            _toast.Show(ex.MessageKey, ToastLevel.Error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            IsBannerVisible = true;
            BannerText = L("Catalog.Error.Unavailable");
            _logger.LogError(ex, "刷新清单失败");
            _log.Write(TaskLogLevel.Error, "Log.Catalog.Failed", L("Catalog.Error.Unavailable"));
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(ReadySummary));
            OnPropertyChanged(nameof(ReadyCount));
            OnPropertyChanged(nameof(TotalCount));
        }
    }

    public async Task RefreshModelStatesAsync(CancellationToken token)
    {
        foreach (var engine in Engines)
        {
            foreach (var model in engine.Models)
            {
                await model.RefreshStateAsync(token).ConfigureAwait(true);
            }

            engine.RefreshSummary();
        }

        UpdateStats();
        OnPropertyChanged(nameof(ReadySummary));
        OnPropertyChanged(nameof(ReadyCount));
        OnPropertyChanged(nameof(TotalCount));
    }

    public void UpdateProxyNotice()
    {
        var mode = _settings.Current.Proxy.Mode switch
        {
            Glyphix.Core.Configuration.ProxyMode.None => L("Settings.Proxy.Mode.None"),
            Glyphix.Core.Configuration.ProxyMode.Manual => L("Settings.Proxy.Mode.Manual"),
            _ => L("Settings.Proxy.Mode.System")
        };

        ProxyNotice = F("Engine.Notice.ProxyMode", mode);
    }

    private void BuildEngines(IReadOnlyList<EngineDescriptor> descriptors)
    {
        var previousId = SelectedEngine?.Descriptor.Id;
        Engines.Clear();

        foreach (var descriptor in descriptors)
        {
            var item = new EngineItemViewModel(
                descriptor,
                Localizer,
                model => new ModelItemViewModel(model, _install, _toast, _log, _dispatcher, Localizer),
                SelectEngine)
            {
                IsUnsupported = !descriptor.SupportsRid(_platform.RuntimeIdentifier)
            };

            Engines.Add(item);
        }

        SelectedEngine = Engines.FirstOrDefault(engine => engine.Descriptor.Id == previousId)
                         ?? Engines.FirstOrDefault(engine => !engine.IsUnsupported)
                         ?? Engines.FirstOrDefault();
    }

    private void SelectEngine(EngineItemViewModel? engine)
    {
        if (engine is not null)
        {
            SelectedEngine = engine;
        }
    }

    private void UpdateStats()
    {
        var engine = SelectedEngine;
        if (engine is null)
        {
            StatBackend = "—";
            StatLanguages = "—";
            StatDisk = "—";
            StatDiskCaption = string.Empty;
            return;
        }

        var backend = engine.Descriptor.RuntimeKind switch
        {
            EngineRuntimeKind.NativeCpu => L("Engine.Backend.OnnxCpu"),
            _ => L("Engine.Backend.LlamaCpu")
        };

        StatBackend = backend;
        StatLanguages = engine.Models
            .SelectMany(model => model.Descriptor.Languages)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count()
            .ToString(System.Globalization.CultureInfo.InvariantCulture);

        var installed = engine.Models.Where(model => model.IsInstalled).ToArray();
        StatDisk = installed.Length == 0
            ? L("Engine.Disk.Empty")
            : UiFormat.Bytes(installed.Sum(model => model.Descriptor.PackageSize));
        StatDiskCaption = F("Engine.Disk.Installed", installed.Length, engine.Models.Count);
    }

    private void UpdateCatalogInfo()
    {
        var source = _catalogStatus.UsingEmbedded
            ? L("Catalog.Source.Embedded")
            : _catalogStatus.UsingCache
                ? L("Catalog.Source.Cache")
                : _catalogStatus.SourceDescription ?? L("Catalog.Source.Embedded");

        CatalogSourceText = F("Engine.Notice.CatalogSourceValue", source);
    }

    private string DescribeSource() => _catalogStatus.UsingEmbedded
        ? L("Catalog.Source.Embedded")
        : _catalogStatus.UsingCache
            ? L("Catalog.Source.Cache")
            : _catalogStatus.SourceDescription ?? "—";

    private async Task OpenModelDirectoryAsync()
    {
        var opened = await _shell.OpenFolderAsync(_paths.ModelDirectory).ConfigureAwait(true);
        if (!opened)
        {
            _toast.Show("Toast.OpenFolderFailed", ToastLevel.Error);
        }
    }

    protected override void OnLanguageChanged()
    {
        UpdateProxyNotice();
        UpdateStats();
        UpdateCatalogInfo();
        OnPropertyChanged(nameof(StatBackendLabel));
        OnPropertyChanged(nameof(StatLatencyLabel));
        OnPropertyChanged(nameof(StatLanguagesLabel));
        OnPropertyChanged(nameof(StatDiskLabel));
        OnPropertyChanged(nameof(OpenModelDirectoryLabel));
        OnPropertyChanged(nameof(RefreshLabel));
        OnPropertyChanged(nameof(ModelsHeader));
        OnPropertyChanged(nameof(ModelHeader_Name));
        OnPropertyChanged(nameof(ModelHeader_Language));
        OnPropertyChanged(nameof(ModelHeader_Size));
        OnPropertyChanged(nameof(ModelHeader_Status));
        OnPropertyChanged(nameof(ModelHeader_Progress));
        OnPropertyChanged(nameof(ModelHeader_Actions));
        OnPropertyChanged(nameof(ChangeCatalogSourceLabel));
        OnPropertyChanged(nameof(OpenLogsLabel));
        OnPropertyChanged(nameof(GoSettingsLabel));
    }

    protected override void DisposeCore()
    {
        foreach (var engine in Engines)
        {
            engine.Dispose();
        }
    }
}

/// <summary>引擎卡片：平台支持、能力标签、模型安装概览。</summary>
public sealed class EngineItemViewModel : ViewModelBase
{
    private readonly Action<EngineItemViewModel?> _onSelect;
    private bool _isSelected;
    private bool _isUnsupported;

    public EngineItemViewModel(
        EngineDescriptor descriptor,
        ILocalizer localizer,
        Func<ModelDescriptor, ModelItemViewModel> modelFactory,
        Action<EngineItemViewModel?> onSelect)
        : base(localizer)
    {
        Descriptor = descriptor;
        _onSelect = onSelect;
        Models = new ObservableCollection<ModelItemViewModel>(descriptor.Models.Select(modelFactory));
        SelectCommand = new RelayCommand(() => _onSelect(this));
        RebuildCapabilities();
    }

    public EngineDescriptor Descriptor { get; }

    public ObservableCollection<ModelItemViewModel> Models { get; }

    public IRelayCommand SelectCommand { get; }

    public string Name => L(Descriptor.DisplayNameKey);

    public string Meta => IsUnsupported
        ? F("Engine.Meta.Unsupported", Descriptor.Version)
        : F(
            "Engine.Meta.Line",
            Descriptor.Version,
            Descriptor.Distribution == EngineDistribution.Bundled
                ? L("Engine.Distribution.Bundled")
                : L("Engine.Distribution.OnDemand"),
            Descriptor.ParameterSize ?? "—");

    public bool IsUnsupported
    {
        get => _isUnsupported;
        set
        {
            if (SetProperty(ref _isUnsupported, value))
            {
                OnPropertyChanged(nameof(Meta));
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusKind));
                OnPropertyChanged(nameof(UnsupportedTip));
                foreach (var model in Models)
                {
                    model.IsSupported = !IsUnsupported;
                }
            }
        }
    }

    public string UnsupportedTip => L("Engine.UnsupportedTip");

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public ObservableCollection<string> Capabilities { get; } = [];

    public bool IsReady => Models.Any(model => model.IsInstalled);

    public string StatusText => IsUnsupported
        ? L("Engine.Status.Unsupported")
        : IsReady
            ? F("Engine.Status.InstalledCount", Models.Count(model => model.IsInstalled), Models.Count)
            : L("Engine.Status.NotInstalled");

    /// <summary>状态点颜色语义：ready / warn / muted。</summary>
    public string StatusKind => IsUnsupported ? "muted" : IsReady ? "ready" : "idle";

    public void RefreshSummary()
    {
        OnPropertyChanged(nameof(IsReady));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusKind));
    }

    private void RebuildCapabilities()
    {
        Capabilities.Clear();

        foreach (var capability in new[]
                 {
                     EngineCapability.PrintedText,
                     EngineCapability.Handwriting,
                     EngineCapability.Table,
                     EngineCapability.Formula,
                     EngineCapability.KeyValue,
                     EngineCapability.MultiLanguage
                 })
        {
            if (Descriptor.Capabilities.HasFlag(capability))
            {
                Capabilities.Add(L($"Engine.Capability.{capability}"));
            }
        }
    }

    protected override void OnLanguageChanged()
    {
        RebuildCapabilities();
        OnPropertyChanged(nameof(Meta));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(UnsupportedTip));
    }

    protected override void DisposeCore()
    {
        foreach (var model in Models)
        {
            model.Dispose();
        }
    }
}
