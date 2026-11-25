using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Glyphix.Core.Configuration;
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
    private readonly IRuntimeInstallService _runtimeInstall;
    private readonly IModelPackageService _packages;
    private readonly IDialogService _dialogs;
    private readonly IPlatformService _platform;
    private readonly IAppPaths _paths;
    private readonly IShellService _shell;
    private readonly IToastService _toast;
    private readonly ITaskLogService _log;
    private readonly IUiDispatcher _dispatcher;
    private readonly INativeDependencyProbe _probe;
    private readonly INavigationService _navigation;
    private readonly ISettingsStore _settings;
    private readonly IAppConfigStore _appConfig;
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
    
    private bool _isRefreshingStates;

    public EngineCenterViewModel(
        IModelCatalogClient catalog,
        IEngineRegistry registry,
        IEngineRegistryUpdater updater,
        ICatalogStatus catalogStatus,
        IModelInstallService install,
        IRuntimeInstallService runtimeInstall,
        IModelPackageService packages,
        IDialogService dialogs,
        IPlatformService platform,
        IAppPaths paths,
        IShellService shell,
        IToastService toast,
        ITaskLogService log,
        IUiDispatcher dispatcher,
        INativeDependencyProbe probe,
        INavigationService navigation,
        ISettingsStore settings,
        IAppConfigStore appConfig,
        ILocalizer localizer,
        ILogger<EngineCenterViewModel> logger)
        : base(localizer)
    {
        _catalog = catalog;
        _registry = registry;
        _updater = updater;
        _catalogStatus = catalogStatus;
        _install = install;
        _runtimeInstall = runtimeInstall;
        _packages = packages;
        _dialogs = dialogs;
        _platform = platform;
        _paths = paths;
        _shell = shell;
        _toast = toast;
        _log = log;
        _dispatcher = dispatcher;
        _probe = probe;
        _navigation = navigation;
        _settings = settings;
        _appConfig = appConfig;
        _logger = logger;

        RefreshCommand = new AsyncRelayCommand(() => LoadAsync(forceRefresh: true, CancellationToken.None));
        OpenModelDirectoryCommand = new AsyncRelayCommand(OpenModelDirectoryAsync);
        ImportPackageCommand = new AsyncRelayCommand(ImportPackageAsync);
        ImportRuntimeCommand = new AsyncRelayCommand(ImportRuntimeAsync);
        OpenModelPackagesCommand = new AsyncRelayCommand(OpenModelPackagesAsync);
        GoSettingsCommand = new RelayCommand(() => _navigation.NavigateTo(NavigationPages.Settings));
        OpenLogsCommand = new RelayCommand(() => _navigation.NavigateTo(NavigationPages.Log));
        SelectEngineCommand = new RelayCommand<EngineItemViewModel>(SelectEngine);
    }

    public string Title => L("Engine.PageTitle");

    public string Description => L("Engine.PageDescription");

    public ObservableCollection<EngineItemViewModel> Engines { get; } = [];

    /// <summary>共享运行时（llama.cpp 等）：独立于引擎与模型单独安装维护，引擎只按 runtimeId 引用。</summary>
    public ObservableCollection<RuntimeItemViewModel> Runtimes { get; } = [];

    /// <summary>
    /// 当前选中引擎引用的共享运行时：运行时卡片只跟随相关引擎显示，
    /// 不依赖运行时的引擎（如 ppocr-onnx 系列）不出现该区块。
    /// </summary>
    public IReadOnlyList<RuntimeItemViewModel> SelectedRuntimes => SelectedEngine?.RuntimeId is { } runtimeId
        ? [.. Runtimes.Where(runtime => string.Equals(runtime.RuntimeId, runtimeId, StringComparison.Ordinal))]
        : [];

    public bool HasRuntimes => SelectedRuntimes.Count > 0;

    /// <summary>
    /// 当前引擎依赖共享运行时，但本平台清单里没有可安装的包（例如 arm64 未发布）：
    /// 卡片整体不出现，改为一条提示 + 导入入口，避免用户不知道缺什么。
    /// </summary>
    public bool ShowRuntimeMissingHint => !HasRuntimes && SelectedEngine?.RuntimeId is not null;

    public string RuntimeMissingHint => L("Engine.Runtime.NoPackage");

    public string RuntimesHeader => L("Engine.Runtime.Section");

    public string RuntimesHint => L("Engine.Runtime.SectionHint");

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand OpenModelDirectoryCommand { get; }

    /// <summary>导入他人分发的模型包或运行时包（zip），按包内清单自动分流。</summary>
    public IAsyncRelayCommand ImportPackageCommand { get; }

    /// <summary>只导入运行时包（共享运行时区块的入口，不受 enableInstall 影响）。</summary>
    public IAsyncRelayCommand ImportRuntimeCommand { get; }

    /// <summary>在系统浏览器打开全局配置里指定的模型包下载地址列表。</summary>
    public IAsyncRelayCommand OpenModelPackagesCommand { get; }

    public string ImportPackageLabel => L("Engine.Action.ImportPackage");

    /// <summary>按钮提示：除了点选文件，也可以直接把 .zip 拖进窗口。</summary>
    public string ImportPackageDropHint => L("Engine.Action.ImportPackage.DropHint");

    public string ImportRuntimeLabel => L("Engine.Action.ImportRuntime");

    public string ImportRuntimeTooltip => L("Engine.Action.ImportRuntime.Tooltip");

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
                OnPropertyChanged(nameof(SelectedRuntimes));
                OnPropertyChanged(nameof(HasRuntimes));
        OnPropertyChanged(nameof(ShowRuntimeMissingHint));
                UpdateStats();
                _ = RefreshSelectedRuntimeStateAsync();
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

    /// <summary>
    /// 下载源提示首段：允许在线安装时说明模型与运行时的实际来源（国内版镜像优先、国际版官方源）、
    /// 也可导入离线包；部署方关闭在线安装（<c>enableInstall: false</c>）时只提示按需导入离线包，
    /// 且作为整句的开头与链接同排。
    /// </summary>
    public string ProxyNoticeHead => L(NoticeHeadKey);

    /// <summary>
    /// 首段文案随构建版本走：国内版不得出现「从 Hugging Face / GitHub 下载」的国际版口吻。
    /// </summary>
    private string NoticeHeadKey => !InstallAllowed
        ? "Engine.Notice.ProxyHead.ImportOnly"
        : AppEdition.StripMirrorSources
            ? "Engine.Notice.ProxyHead.Intl"
            : "Engine.Notice.ProxyHead";

    /// <summary>提示条中段开头（与链接、尾句同排；仅导入构建下还并入了首句，整条只占一行）。</summary>
    public string ProxyNoticeLead => L("Engine.Notice.ProxyLead");

    public string ModelPackagesLinkText => L("Engine.Notice.ModelPackagesLink");

    public string ProxyNoticeTail => L(InstallAllowed
        ? "Engine.Notice.ProxyTail"
        : "Engine.Notice.ProxyTail.ImportOnly");

    /// <summary>
    /// 「模型包下载地址列表」页面：来自全局配置 <c>appconfig.json</c>（部署方指定）；
    /// 未配置或地址非法时为 null，界面按普通文案展示。
    /// </summary>
    public Uri? ModelPackagesUri => AppLinks.ParseUrl(_appConfig.Current.Links.ModelPackages);

    public bool HasModelPackagesLink => ModelPackagesUri is not null;

    /// <summary>未配置地址时同一短语退化成普通文案（XAML 里用显式属性，避免依赖绑定取反）。</summary>
    public bool HasNoModelPackagesLink => !HasModelPackagesLink;

    /// <summary>
    /// 是否允许在线安装：<c>features.enableInstall</c> 为 false 时隐藏安装/更新入口
    /// 与代理设置跳转，只保留导入离线包（模型包 / 运行时包）与导出。
    /// </summary>
    public bool InstallAllowed => _appConfig.Current.Features.EnableInstall;

    /// <summary>
    /// 仅导入模式（<c>enableInstall: false</c>）：提示条首句并进链接所在的一行，
    /// 整条提示按单行展示；XAML 里用显式属性，避免依赖绑定取反。
    /// </summary>
    public bool ImportOnly => !InstallAllowed;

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

            // 清单就绪后复制随包资源：注册表此时才拿到运行时与模型的 bundled 声明；
            // 用户主动卸载/移除过的随包资源由安装服务按标记跳过。
            await _runtimeInstall.EnsureBundledRuntimesAsync(token).ConfigureAwait(true);
            await _install.EnsureBundledModelsAsync(token).ConfigureAwait(true);

            IsBannerVisible = false;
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
        // 批量刷新期间逐条重排会造成列表抖动，统一在末尾排一次
        _isRefreshingStates = true;
        try
        {
            foreach (var engine in Engines)
            {
                foreach (var model in engine.Models)
                {
                    await model.RefreshStateAsync(token).ConfigureAwait(true);
                }

                await engine.RefreshRuntimeStateAsync(token).ConfigureAwait(true);
                engine.RefreshSummary();
            }

            foreach (var runtime in Runtimes)
            {
                await runtime.RefreshStateAsync(token).ConfigureAwait(true);
            }
        }
        finally
        {
            _isRefreshingStates = false;
        }

        SortEnginesByInstallState();

        UpdateStats();
        OnPropertyChanged(nameof(ReadySummary));
        OnPropertyChanged(nameof(ReadyCount));
        OnPropertyChanged(nameof(TotalCount));
    }

    private void OnEngineInstallStateChanged(object? sender, EventArgs args)
    {
        if (_isRefreshingStates)
        {
            return;
        }

        _dispatcher.Post(SortEnginesByInstallState);
    }

    /// <summary>
    /// 引擎列表按「已安装 → 未安装 → 当前平台不支持」排列，同组内保持清单顺序。
    /// 用 Move 而不是 Clear/Add，避免重建控件与丢失选中态。
    /// </summary>
    private void SortEnginesByInstallState()
    {
        var ordered = Engines
            .Select((engine, index) => (Engine: engine, Index: index))
            .OrderByDescending(item => item.Engine.IsReady)
            .ThenBy(item => item.Engine.IsUnsupported)
            .ThenBy(item => item.Index)
            .Select(item => item.Engine)
            .ToList();

        for (var position = 0; position < ordered.Count; position++)
        {
            var current = Engines.IndexOf(ordered[position]);
            if (current != position)
            {
                Engines.Move(current, position);
            }
        }
    }

    private void BuildEngines(IReadOnlyList<EngineDescriptor> descriptors)
    {
        var previousId = SelectedEngine?.Descriptor.Id;
        Engines.Clear();
        BuildRuntimes(descriptors);

        foreach (var descriptor in descriptors)
        {
            var item = new EngineItemViewModel(
                descriptor,
                _runtimeInstall,
                _dispatcher,
                _log,
                Localizer,
                model => new ModelItemViewModel(
                    model, _install, _packages, _dialogs, _shell, _toast, _log, _dispatcher, Localizer, InstallAllowed),
                SelectEngine)
            {
                IsUnsupported = !descriptor.SupportsRid(_platform.RuntimeIdentifier)
            };

            item.InstallStateChanged += OnEngineInstallStateChanged;
            Engines.Add(item);
        }

        SelectedEngine = Engines.FirstOrDefault(engine => engine.Descriptor.Id == previousId)
                         ?? Engines.FirstOrDefault(engine => !engine.IsUnsupported)
                         ?? Engines.FirstOrDefault();
        OnPropertyChanged(nameof(HasRuntimes));
        OnPropertyChanged(nameof(ShowRuntimeMissingHint));
    }

    /// <summary>
    /// 按 <c>runtimeId</c> 汇总共享运行时：与引擎/模型分开成独立列表，每个运行时只出现一次，
    /// 并记录引用它的引擎名（安装一次，全部生效）。后端变体由行内的下拉选择，不再拆行。
    /// </summary>
    private void BuildRuntimes(IReadOnlyList<EngineDescriptor> descriptors)
    {
        foreach (var runtime in Runtimes)
        {
            runtime.StateChanged -= OnRuntimeStateChanged;
            runtime.Dispose();
        }

        Runtimes.Clear();

        var groups = descriptors
            .Where(descriptor => descriptor.Runtime is not null)
            .GroupBy(descriptor => descriptor.Runtime!.Id, StringComparer.Ordinal);

        foreach (var group in groups)
        {
            // 传显示名键而不是已本地化文本，语言切换时运行时行会跟着重算。
            var nameKeys = group
                .Select(descriptor => descriptor.DisplayNameKey)
                .ToArray();

            var runtimeDescriptor = group.First().Runtime!;
            if (runtimeDescriptor.PackagesForRid(_platform.RuntimeIdentifier).Count == 0)
            {
                continue;   // 本平台清单里没有包：由页面提示引导导入
            }

            var item = new RuntimeItemViewModel(
                runtimeDescriptor,
                _platform.RuntimeIdentifier,
                nameKeys,
                _runtimeInstall,
                _probe,
                _dialogs,
                _shell,
                _toast,
                _log,
                _dispatcher,
                Localizer,
                InstallAllowed);
            item.StateChanged += OnRuntimeStateChanged;
            Runtimes.Add(item);
        }
    }

    /// <summary>运行时安装/卸载完成后，同步刷新引用它的引擎卡片标签（未安装显示危险色）。</summary>
    private void OnRuntimeStateChanged(object? sender, EventArgs args)
    {
        if (sender is not RuntimeItemViewModel runtime)
        {
            return;
        }

        foreach (var engine in Engines)
        {
            if (string.Equals(engine.RuntimeId, runtime.RuntimeId, StringComparison.Ordinal))
            {
                _ = engine.RefreshRuntimeStateAsync(CancellationToken.None);
            }
        }
    }

    private void SelectEngine(EngineItemViewModel? engine)
    {
        if (engine is not null)
        {
            SelectedEngine = engine;
        }
    }

    /// <summary>切换引擎后按需刷新该引擎引用的运行时状态（其它运行时不在卡片里显示）。</summary>
    private async Task RefreshSelectedRuntimeStateAsync()
    {
        foreach (var runtime in SelectedRuntimes)
        {
            await runtime.RefreshStateAsync(CancellationToken.None).ConfigureAwait(true);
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

    private string DescribeSource() => _catalogStatus.UsingEmbedded
        ? L("Catalog.Source.Embedded")
        : _catalogStatus.UsingCache
            ? L("Catalog.Source.Cache")
            : _catalogStatus.SourceDescription ?? "—";

    /// <summary>
    /// 导入分发的压缩包：按包内清单自动区分模型包与运行时包（两者都是 .zip）。
    /// </summary>
    private async Task ImportPackageAsync()
    {
        var path = await _dialogs
            .PickFileAsync(".zip", L("Package.FileType.Offline"), CancellationToken.None)
            .ConfigureAwait(true);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await ImportAnyPackageCoreAsync(path, CancellationToken.None).ConfigureAwait(true);
    }

    /// <summary>共享运行时区块的「导入运行时包」：只按运行时包解析，避免误选模型包。</summary>
    private async Task ImportRuntimeAsync()
    {
        var path = await _dialogs
            .PickFileAsync(".zip", L("Package.FileType.Runtime"), CancellationToken.None)
            .ConfigureAwait(true);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await ImportRuntimeCoreAsync(path, CancellationToken.None).ConfigureAwait(true);
    }

    /// <summary>拖放入口：一次导入多个包（模型包 / 运行时包），单个失败不中断其余，返回成功的数量。</summary>
    public async Task<int> ImportPackagesAsync(
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken = default)
    {
        var imported = 0;
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await ImportAnyPackageCoreAsync(path, cancellationToken).ConfigureAwait(true))
            {
                imported++;
            }
        }

        return imported;
    }

    /// <summary>按包内清单分流：运行时包交给运行时安装，其余按模型包处理（未知包由导入流程给出统一错误）。</summary>
    private Task<bool> ImportAnyPackageCoreAsync(string path, CancellationToken cancellationToken) =>
        PackageSniffer.Detect(path) == PackageKind.Runtime
            ? ImportRuntimeCoreAsync(path, cancellationToken)
            : ImportPackageCoreAsync(path, cancellationToken);

    private async Task<bool> ImportPackageCoreAsync(string path, CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(path);
        try
        {
            _log.Write(TaskLogLevel.Info, "Log.Package.ImportStarted", fileName);
            var result = await _packages
                .ImportAsync(path, null, cancellationToken)
                .ConfigureAwait(true);

            if (!result.Success)
            {
                var key = result.ErrorMessageKey ?? "Package.Error.ImportFailed";
                _toast.Show(key, ToastLevel.Error);
                _log.Write(TaskLogLevel.Error, "Log.Package.ImportFailed", fileName, L(key));
                return false;
            }

            _toast.Show("Toast.PackageImported", ToastLevel.Success, result.ModelId ?? fileName);
            _log.Write(
                TaskLogLevel.Success,
                "Log.Package.Imported",
                result.ModelId ?? fileName,
                result.Version ?? string.Empty);

            await RefreshModelStatesAsync(cancellationToken).ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException)
        {
            _log.Write(TaskLogLevel.Warning, "Log.Package.ImportFailed", fileName, "canceled");
            return false;
        }
        catch (Exception ex)
        {
            // 拖放路径没有命令包装兜底：这里吞掉异常并提示，避免一次坏包打断整个拖放流程。
            _log.Write(TaskLogLevel.Error, "Log.Package.ImportFailed", fileName, ex.Message);
            _toast.Show("Package.Error.ImportFailed", ToastLevel.Error);
            return false;
        }
    }

    /// <summary>
    /// 导入运行时包：与在线安装等价，只是文件来自包内；导入后刷新运行时行与引用它的引擎标签。
    /// </summary>
    private async Task<bool> ImportRuntimeCoreAsync(string path, CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(path);
        try
        {
            _log.Write(TaskLogLevel.Info, "Log.Runtime.ImportStarted", fileName);
            var result = await _runtimeInstall
                .ImportAsync(path, null, cancellationToken)
                .ConfigureAwait(true);

            if (!result.Success)
            {
                var key = result.ErrorMessageKey ?? "Runtime.Error.ImportFailed";
                _toast.Show(key, ToastLevel.Error);
                _log.Write(TaskLogLevel.Error, "Log.Runtime.ImportFailed", fileName, L(key));
                return false;
            }

            _toast.Show("Toast.RuntimeImported", ToastLevel.Success, result.RuntimeId ?? fileName);
            _log.Write(
                TaskLogLevel.Success,
                "Log.Runtime.Imported",
                result.RuntimeId ?? fileName,
                result.Version ?? string.Empty);

            await RefreshRuntimeStatesAsync(cancellationToken).ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException)
        {
            _log.Write(TaskLogLevel.Warning, "Log.Runtime.ImportFailed", fileName, "canceled");
            return false;
        }
        catch (Exception ex)
        {
            // 拖放路径没有命令包装兜底：这里吞掉异常并提示，避免一次坏包打断整个拖放流程。
            _log.Write(TaskLogLevel.Error, "Log.Runtime.ImportFailed", fileName, ex.Message);
            _toast.Show("Runtime.Error.ImportFailed", ToastLevel.Error);
            return false;
        }
    }

    /// <summary>刷新全部运行时行（引擎卡片标签由 <see cref="OnRuntimeStateChanged"/> 跟随更新）。</summary>
    private async Task RefreshRuntimeStatesAsync(CancellationToken token)
    {
        foreach (var runtime in Runtimes)
        {
            await runtime.RefreshStateAsync(token).ConfigureAwait(true);
        }
    }

    private async Task OpenModelDirectoryAsync()
    {
        var opened = await _shell.OpenFolderAsync(_paths.ModelDirectory).ConfigureAwait(true);
        if (!opened)
        {
            _toast.Show("Toast.OpenFolderFailed", ToastLevel.Error);
        }
    }

    /// <summary>打开全局配置指定的模型包下载地址列表；未配置时按钮不显示，这里只做兜底。</summary>
    private async Task OpenModelPackagesAsync()
    {
        if (ModelPackagesUri is not { } uri)
        {
            return;
        }

        if (await _shell.OpenUrlAsync(uri.AbsoluteUri).ConfigureAwait(true))
        {
            return;
        }

        _logger.LogWarning("打开模型包下载地址列表失败：{Url}", uri);
        _toast.Show("Toast.OpenLinkFailed", ToastLevel.Warning);
    }

    protected override void OnLanguageChanged()
    {
        UpdateStats();
        OnPropertyChanged(nameof(ProxyNoticeHead));
        OnPropertyChanged(nameof(ProxyNoticeLead));
        OnPropertyChanged(nameof(ModelPackagesLinkText));
        OnPropertyChanged(nameof(ImportPackageDropHint));
        OnPropertyChanged(nameof(ProxyNoticeTail));
        OnPropertyChanged(nameof(StatBackendLabel));
        OnPropertyChanged(nameof(StatLatencyLabel));
        OnPropertyChanged(nameof(StatLanguagesLabel));
        OnPropertyChanged(nameof(StatDiskLabel));
        OnPropertyChanged(nameof(OpenModelDirectoryLabel));
        OnPropertyChanged(nameof(RefreshLabel));
        OnPropertyChanged(nameof(ModelsHeader));
        OnPropertyChanged(nameof(RuntimeMissingHint));
        OnPropertyChanged(nameof(ModelHeader_Name));
        OnPropertyChanged(nameof(ModelHeader_Language));
        OnPropertyChanged(nameof(ModelHeader_Size));
        OnPropertyChanged(nameof(ModelHeader_Status));
        OnPropertyChanged(nameof(ModelHeader_Progress));
        OnPropertyChanged(nameof(ModelHeader_Actions));
        OnPropertyChanged(nameof(OpenLogsLabel));
        OnPropertyChanged(nameof(GoSettingsLabel));
    }

    protected override void DisposeCore()
    {
        foreach (var engine in Engines)
        {
            engine.InstallStateChanged -= OnEngineInstallStateChanged;
            engine.Dispose();
        }

        foreach (var runtime in Runtimes)
        {
            runtime.StateChanged -= OnRuntimeStateChanged;
            runtime.Dispose();
        }
    }
}

/// <summary>引擎卡片：平台支持、能力标签、模型安装概览；运行时只以标签引用，安装维护在运行时区块。</summary>
public sealed class EngineItemViewModel : ViewModelBase
{
    private readonly Action<EngineItemViewModel?> _onSelect;
    private readonly IRuntimeInstallService _runtimeInstall;
    private readonly IUiDispatcher _dispatcher;
    private readonly ITaskLogService _log;
    private bool _isSelected;
    private bool _isUnsupported;
    private ModelInstallState _runtimeState = ModelInstallState.NotInstalled;
    private string? _runtimeVersion;

    public EngineItemViewModel(
        EngineDescriptor descriptor,
        IRuntimeInstallService runtimeInstall,
        IUiDispatcher dispatcher,
        ITaskLogService log,
        ILocalizer localizer,
        Func<ModelDescriptor, ModelItemViewModel> modelFactory,
        Action<EngineItemViewModel?> onSelect)
        : base(localizer)
    {
        Descriptor = descriptor;
        _runtimeInstall = runtimeInstall;
        _dispatcher = dispatcher;
        _log = log;
        _onSelect = onSelect;
        Models = new ObservableCollection<ModelItemViewModel>(descriptor.Models.Select(modelFactory));
        foreach (var model in Models)
        {
            model.PropertyChanged += OnModelPropertyChanged;
        }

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

    /// <summary>模型安装状态变化后触发，供列表按「已安装优先」重排。</summary>
    public event EventHandler? InstallStateChanged;

    public void RefreshSummary()
    {
        OnPropertyChanged(nameof(IsReady));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusKind));
    }

    private void OnModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(ModelItemViewModel.State))
        {
            return;
        }

        RefreshSummary();
        InstallStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 引擎是否依赖共享运行时（如 llama.cpp）。
    /// 卡片上只显示引用标签；下载/升级/卸载统一在「共享运行时」区块进行，避免与模型混在一起。
    /// </summary>
    public bool HasRuntime => Descriptor.Runtime is not null;

    /// <summary>引用标签文本，如 <c>llama.cpp</c>。</summary>
    public string RuntimeTag => Descriptor.Runtime is null ? string.Empty : Descriptor.Runtime.Kind;

    /// <summary>标签提示：运行时名称与版本（已安装时用本地实际版本，而不是清单版本）。</summary>
    public string RuntimeTagTip => Descriptor.Runtime is null
        ? string.Empty
        : F("Engine.Runtime.TagTip", Descriptor.Runtime.Kind,
            _runtimeVersion ?? Descriptor.Runtime.Version);

    /// <summary>引用的共享运行时 id（无依赖时为 null）。</summary>
    public string? RuntimeId => Descriptor.RuntimeId;

    public ModelInstallState RuntimeState
    {
        get => _runtimeState;
        private set
        {
            if (SetProperty(ref _runtimeState, value))
            {
                OnPropertyChanged(nameof(IsRuntimeInstalled));
                OnPropertyChanged(nameof(IsRuntimeMissing));
            }
        }
    }

    public bool IsRuntimeInstalled => _runtimeState == ModelInstallState.Installed;

    /// <summary>
    /// 依赖的运行时尚未安装（或当前平台无包）：卡片上用危险色标签提示，
    /// 引导用户到「共享运行时」区块安装。
    /// </summary>
    public bool IsRuntimeMissing => HasRuntime &&
        _runtimeState is ModelInstallState.NotInstalled or ModelInstallState.Failed or ModelInstallState.Unsupported;

    public async Task RefreshRuntimeStateAsync(CancellationToken token)
    {
        if (RuntimeId is not { } runtimeId)
        {
            return;
        }

        try
        {
            var state = await _runtimeInstall.GetStateAsync(runtimeId, token).ConfigureAwait(true);
            var installed = await _runtimeInstall.GetInstalledAsync(runtimeId, token).ConfigureAwait(true);
            _dispatcher.Post(() =>
            {
                _runtimeVersion = string.IsNullOrWhiteSpace(installed?.Version) ? null : installed!.Version;
                RuntimeState = state;
                OnPropertyChanged(nameof(RuntimeTagTip));
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(TaskLogLevel.Warning, "Log.Runtime.StateFailed", runtimeId);
        }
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
        OnPropertyChanged(nameof(RuntimeTag));
        OnPropertyChanged(nameof(RuntimeTagTip));
    }

    protected override void DisposeCore()
    {
        foreach (var model in Models)
        {
            model.PropertyChanged -= OnModelPropertyChanged;
            model.Dispose();
        }
    }
}
