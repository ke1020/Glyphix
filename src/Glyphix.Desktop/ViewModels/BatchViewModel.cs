using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Glyphix.Core.Configuration;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Glyphix.Desktop.Services;
using Glyphix.Media;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.ViewModels;

/// <summary>
/// 批量任务页：批次参数只影响未开始任务；执行/取消/失败重试都可观察（设计文档 §14）。
/// </summary>
public sealed class BatchViewModel : ViewModelBase, IPageActivation
{
    private static readonly string[] BatchLanguages = ["auto", "zh-CN", "en-US", "ja-JP", "ko-KR"];

    /// <summary>版面模型（PP-DocLayoutV4）的清单 ID，用于判断「保留版面结构」能否真正生效。</summary>
    private const string LayoutModelId = "ppdoclayout-v4-onnx";

    private readonly IBatchRunner _runner;
    private readonly IEngineRegistry _registry;
    private readonly IEngineRegistryUpdater _updater;
    private readonly IDialogService _dialogs;
    private readonly IResultStore _results;
    private readonly IToastService _toast;
    private readonly ITaskLogService _log;
    private readonly ISettingsStore _settings;
    private readonly ISecretStore _secretStore;
    private readonly IUiDispatcher _dispatcher;
    private readonly INavigationService _navigation;
    private readonly IModelInstallService _install;
    private readonly IAppConfigStore _appConfig;
    private readonly ILogger<BatchViewModel> _logger;

    /// <summary>已安装的模型 id：批次引擎下拉只列这些档位（未安装的引擎不出现）。</summary>
    private readonly HashSet<string> _installedModelIds = new(StringComparer.OrdinalIgnoreCase);

    private EngineOption? _selectedEngineOption;
    private LanguageOption? _selectedLanguage;
    private int _selectedConcurrency = 1;
    private bool _preserveLayout;
    private bool _installedStatesLoaded;
    private bool _layoutModelInstalled;

    /// <summary>用户本人在本页改过版面开关：之后刷新安装状态不再自动把它拨回默认。</summary>
    private bool _preserveLayoutUserSet;
    private bool _isRunning;
    private bool _showInferenceOptions;
    private bool _showRegionOptions = true;
    private bool _inferenceRecognizeSeals;
    private CancellationTokenSource? _cts;
    private BatchTaskItemViewModel? _overrideTask;
    private bool _isAiConfigured;

    public BatchViewModel(
        IBatchRunner runner,
        IEngineRegistry registry,
        IEngineRegistryUpdater updater,
        IDialogService dialogs,
        IResultStore results,
        IToastService toast,
        ITaskLogService log,
        ISettingsStore settings,
        ISecretStore secretStore,
        IUiDispatcher dispatcher,
        INavigationService navigation,
        IParameterMergeService merge,
        IModelInstallService install,
        IAppConfigStore appConfig,
        ILocalizer localizer,
        ILogger<BatchViewModel> logger)
        : base(localizer)
    {
        _runner = runner;
        _registry = registry;
        _updater = updater;
        _dialogs = dialogs;
        _results = results;
        _toast = toast;
        _log = log;
        _settings = settings;
        _secretStore = secretStore;
        _dispatcher = dispatcher;
        _navigation = navigation;
        _install = install;
        _appConfig = appConfig;
        _logger = logger;

        Override = new OverrideDialogViewModel(merge, EngineOptions, LanguageOptions, ApplyOverride, localizer);

        AddFilesCommand = new AsyncRelayCommand(AddFilesAsync);
        ClearQueueCommand = new RelayCommand(ClearQueue);
        StartBatchCommand = new AsyncRelayCommand(StartBatchAsync);
        CancelBatchCommand = new RelayCommand(CancelBatch);
        RetryFailedCommand = new AsyncRelayCommand(RetryFailedAsync);
        ToggleInferenceCommand = new RelayCommand(ToggleInference);
        ApplyRecommendedInferenceCommand = new RelayCommand(ApplyRecommendedInference);
        NotifyPreserveLayoutUnavailableCommand = new RelayCommand(NotifyPreserveLayoutUnavailable);
        OpenAiModelsCommand = new RelayCommand(() =>
        {
            if (AiFeaturesEnabled)
            {
                _navigation.NavigateTo(NavigationPages.AiModels);
            }
        });

        Tasks.CollectionChanged += HandleTasksChanged;
        _updater.Changed += HandleRegistryChanged;
        _settings.Changed += HandleSettingsChanged;

        RebuildOptions();
        ApplyDefaults();

        // 引擎下拉只列已安装档位、版面开关按安装情况决定初始状态：先探一次，避免首次选择才等待。
        _ = RefreshInstalledStatesAsync();

        // 打开任务开关前要知道「配置是否齐全」：先探一次，避免首次点击才等待。
        _ = RefreshAiConfiguredAsync();
    }

    public string Title => L("Batch.PageTitle");

    public string Description => L("Batch.PageDescription");

    public ObservableCollection<BatchTaskItemViewModel> Tasks { get; } = [];

    public ObservableCollection<EngineOption> EngineOptions { get; } = [];

    public ObservableCollection<LanguageOption> LanguageOptions { get; } = [];

    /// <summary>当前引擎的推理参数（随引擎下拉选择重建）。</summary>
    public ObservableCollection<InferenceParameterOption> InferenceModelParameters { get; } = [];

    public IReadOnlyList<int> ConcurrencyOptions { get; } = [1, 2, 3];

    public OverrideDialogViewModel Override { get; }

    public IAsyncRelayCommand AddFilesCommand { get; }

    public IRelayCommand ClearQueueCommand { get; }

    public IAsyncRelayCommand StartBatchCommand { get; }

    public IRelayCommand CancelBatchCommand { get; }

    public IAsyncRelayCommand RetryFailedCommand { get; }

    /// <summary>展开 / 收起引擎推理参数区域。</summary>
    public IRelayCommand ToggleInferenceCommand { get; }

    /// <summary>填入 MiniCPM-OCR 官方部署文档推荐的推理参数。</summary>
    public IRelayCommand ApplyRecommendedInferenceCommand { get; }

    /// <summary>跳转「在线模型」：AI 开关打开但没配置时给用户一条出路。</summary>
    public IRelayCommand OpenAiModelsCommand { get; }

    /// <summary>
    /// 全局配置是否启用校对（<c>appconfig.json</c> 的 <c>features.enableAi</c>，默认关闭）：
    /// 关闭时 AI 列（表头 + 每行开关）与未配置提示条都不显示，任务也不会带 AI 开关。
    /// </summary>
    public bool AiFeaturesEnabled => _appConfig.Current.Features.EnableAi;

    /// <summary>任务级 AI 开关的列标题。</summary>
    public string AiHeader => L("Batch.Table.Ai");

    /// <summary>未配置提示条。</summary>
    public string AiConfigNotice => L("Batch.Ai.NotConfigured");

    public string AiConfigureText => L("Batch.Ai.Configure");

    /// <summary>当前是否有可用的模型接入（接入 + 模型 + 密钥齐全）。</summary>
    public bool IsAiConfigured => _isAiConfigured;

    /// <summary>有任务开了 AI 但配置不全时，在队列上方常驻一条提示。</summary>
    public bool ShowAiConfigNotice =>
        AiFeaturesEnabled && !_isAiConfigured && Tasks.Any(task => task.AiEnabled);

    public EngineOption? SelectedEngineOption
    {
        get => _selectedEngineOption;
        set
        {
            if (SetProperty(ref _selectedEngineOption, value))
            {
                OnPropertyChanged(nameof(ParameterSummary));
                RebuildModelParameters();
            }
        }
    }

    public LanguageOption? SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            if (SetProperty(ref _selectedLanguage, value))
            {
                OnPropertyChanged(nameof(ParameterSummary));
            }
        }
    }

    public int SelectedConcurrency
    {
        get => _selectedConcurrency;
        set => SetProperty(ref _selectedConcurrency, Math.Clamp(value, 1, 3));
    }

    /// <summary>
    /// 保留版面结构：没有安装版面模型（PP-DocLayoutV3）时不允许开启，
    /// 否则引擎会静默回落到文本行输出，用户以为开了其实没生效。
    /// 界面层同时用 <see cref="CanPreserveLayout"/> 把开关置灰，并用透明按钮接管点击给提示。
    /// </summary>
    public bool PreserveLayout
    {
        get => _preserveLayout;
        set
        {
            if (value && !CanPreserveLayout)
            {
                NotifyPreserveLayoutUnavailable();

                // 控件已把自己置为打开：补一次通知让绑定回写到关闭值（正常情况下开关已被置灰，走不到这里）。
                OnPropertyChanged(nameof(PreserveLayout));
                return;
            }

            if (SetProperty(ref _preserveLayout, value))
            {
                _preserveLayoutUserSet = true;
            }
        }
    }

    /// <summary>
    /// 版面开关是否可用：未安装版面模型时置灰，保证永远不会显示成打开状态。
    /// 安装状态还没探到时先按可用处理，避免启动瞬间闪一下禁用态。
    /// </summary>
    public bool CanPreserveLayout => !_installedStatesLoaded || _layoutModelInstalled;

    /// <summary>置灰时鼠标悬停的说明（点击由透明层接管并弹 toast）。</summary>
    public string PreserveLayoutUnavailableHint => L("Batch.Params.PreserveLayoutUnavailable");

    /// <summary>置灰状态下点击：说明为什么开不了，并指向引擎中心。</summary>
    public IRelayCommand NotifyPreserveLayoutUnavailableCommand { get; }

    /// <summary>是否展开「推理参数」区域（默认收起，批次级覆盖该批次所有任务）。</summary>
    public bool ShowInferenceOptions
    {
        get => _showInferenceOptions;
        set
        {
            if (SetProperty(ref _showInferenceOptions, value))
            {
                OnPropertyChanged(nameof(InferenceToggleText));
                OnPropertyChanged(nameof(InferenceToggleIcon));
            }
        }
    }

    /// <summary>展开 / 收起按钮的文字：收起时「展开」，展开后「收起」。</summary>
    public string InferenceToggleText =>
        L(ShowInferenceOptions ? "Batch.Inference.Collapse" : "Batch.Inference.Expand");

    /// <summary>展开 / 收起按钮的箭头图标。</summary>
    public FluentIcons.Common.Symbol InferenceToggleIcon => ShowInferenceOptions
        ? FluentIcons.Common.Symbol.ChevronUp
        : FluentIcons.Common.Symbol.ChevronDown;

    /// <summary>当前引擎是否支持区域级开关（印章 / 图表）。</summary>
    public bool ShowRegionOptions
    {
        get => _showRegionOptions;
        private set => SetProperty(ref _showRegionOptions, value);
    }

    /// <summary>当前引擎是采样型 VLM（有 temperature），才提供「填入官方推荐值」。</summary>
    public bool CanApplyRecommended =>
        InferenceModelParameters.Any(parameter =>
            string.Equals(parameter.Key, "temperature", StringComparison.OrdinalIgnoreCase));

    /// <summary>识别印章区域（<c>Seal Recognition:</c>）；默认关闭。</summary>
    public bool RecognizeSealsEnabled
    {
        get => _inferenceRecognizeSeals;
        set => SetProperty(ref _inferenceRecognizeSeals, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                NotifyExecutionDependents();
            }
        }
    }

    public bool IsEmpty => Tasks.Count == 0;

    public int TotalCount => Tasks.Count;

    public int PendingCount => Tasks.Count(task => task.State == BatchItemState.Pending);

    public int RunningCount => Tasks.Count(task => task.State == BatchItemState.Running);

    public int SucceededCount => Tasks.Count(task => task.State == BatchItemState.Succeeded);

    public int FailedCount => Tasks.Count(task => task.State == BatchItemState.Failed);

    public int CanceledCount => Tasks.Count(task => task.State == BatchItemState.Canceled);

    public string TaskCountBadge => TotalCount.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>整体进度：终态计为完成，运行中取单项进度。</summary>
    public double OverallProgress
    {
        get
        {
            if (TotalCount == 0)
            {
                return 0;
            }

            var total = Tasks.Sum(task => task.State switch
            {
                BatchItemState.Succeeded or BatchItemState.Failed or BatchItemState.Canceled => 1d,
                BatchItemState.Running => Math.Clamp(task.Progress, 0, 1),
                _ => 0d
            });

            return total / TotalCount;
        }
    }

    public bool CanStart => !IsRunning && Tasks.Any(task => task.State == BatchItemState.Pending);

    public bool CanCancel => IsRunning;

    public bool CanRetryFailed => !IsRunning && Tasks.Any(task => task.State is BatchItemState.Failed or BatchItemState.Canceled);

    public bool CanClear => !IsRunning && Tasks.Count > 0;

    public string ExecutionStatus => IsRunning
        ? F("Batch.Exec.Running", RunningCount + PendingCount, TotalCount)
        : CanceledCount > 0 && PendingCount == 0
            ? F("Batch.Exec.Canceled", SucceededCount + FailedCount + CanceledCount, TotalCount)
            : CanStart
                ? L("Batch.Exec.Ready")
                : L("Batch.Exec.Idle");

    /// <summary>运行中不允许改动任务参数覆盖（覆盖只在任务开始前快照生效）。</summary>
    public bool CanEditOverrides => !IsRunning;

    public string ParameterSummary => F(
        "Batch.Params.Summary",
        SelectedEngineOption?.DisplayName ?? "—",
        SelectedLanguage?.DisplayName ?? "—",
        SelectedConcurrency);

    public string StartLabel => L("Batch.Action.Start");

    public string CancelLabel => L("Batch.Action.CancelBatch");

    public string RetryLabel => L("Batch.Action.RetryFailed");

    public string ClearLabel => L("Batch.Action.ClearQueue");

    public string AddFilesLabel => L("Batch.Action.AddFiles");

    public string EngineLabel => L("Batch.Params.Engine");

    public string LanguageLabel => L("Batch.Params.Language");

    public string InferenceToggleLabel => L("Batch.Inference.Toggle");

    public string InferenceHint => L("Batch.Inference.Hint");

    public string InferenceRecommendedLabel => L("Batch.Inference.Recommended");

    public string InferenceRecommendedHint => L("Batch.Inference.RecommendedHint");

    public string InferenceRecognizeSealsLabel => L("Batch.Inference.RecognizeSeals");

    public string ConcurrencyLabel => L("Batch.Params.Concurrency");

    public string LayoutLabel => L("Batch.Params.Layout");

    public string PreserveLayoutLabel => L("Batch.Params.PreserveLayout");

    public string EmptyHint => L("Batch.Empty");

    public string QueueTitle => L("Batch.Queue.Title");

    public string FileHeader => L("Batch.Table.File");

    public string SizeHeader => L("Batch.Table.Size");

    public string EngineHeader => L("Batch.Table.Engine");

    public string LanguageHeader => L("Batch.Table.Language");

    public string StatusHeader => L("Batch.Table.Status");

    public string ProgressHeader => L("Batch.Table.Progress");

    public string ActionsHeader => L("Batch.Table.Actions");

    public string SucceededLabel => L("Batch.Exec.Count.Succeeded");

    public string RunningLabel => L("Batch.Exec.Count.Running");

    public string PendingLabel => L("Batch.Exec.Count.Pending");

    public string FailedLabel => L("Batch.Exec.Count.Failed");

    public string CanceledLabel => L("Batch.Exec.Count.Canceled");

    public bool HasCanceled => CanceledCount > 0;

    public string ViewResultLabel => L("Batch.Action.ViewResult");

    public string CancelTaskLabel => L("Batch.Action.Cancel");

    public string OverrideLabel => L("Batch.Action.Override");

    public string RemoveLabel => L("Batch.Action.Remove");

    public string FollowBatchLabel => L("Batch.FollowBatch");

    public void RefreshAfterCatalog()
    {
        RebuildOptions();
    }

    private void RebuildOptions()
    {
        var engines = _registry.GetEngines();
        var previous = SelectedEngineOption;

        EngineOptions.Clear();
        var defaultName = BuildDefaultEngineName(engines);
        EngineOptions.Add(new EngineOption(null, F("Batch.FollowDefault", defaultName)));

        foreach (var engine in engines)
        {
            // 辅助组件（如版面模型）只参与安装，不作为识别引擎出现在下拉框。
            if (engine.Auxiliary || !engine.SupportsRid(PlatformRuntime.RuntimeIdentifier))
            {
                continue;
            }

            // 只列已安装的档位：引擎一个档位都没装就不出现，避免选了才发现跑不了。
            var installed = engine.Models
                .Where(model => _installedModelIds.Contains(model.ModelId))
                .ToList();

            if (installed.Count == 0)
            {
                continue;
            }

            var engineName = L(engine.DisplayNameKey);
            foreach (var model in installed)
            {
                var variant = ModelVariantLabel.FromModelId(model.ModelId);
                EngineOptions.Add(new EngineOption(
                    engine.Id,
                    variant is null ? engineName : $"{engineName} · {variant}",
                    engine.Adapter,
                    model.ModelId,
                    engineName));
            }
        }

        _selectedEngineOption = RestoreEngineSelection(previous);
        OnPropertyChanged(nameof(SelectedEngineOption));
        OnPropertyChanged(nameof(ParameterSummary));

        var previousLanguage = SelectedLanguage?.Code;
        // 语言项原地更新文案：清空重填会让 ComboBox 在切语言时掉选中项（显示空白）。
        LanguageOptionList.Sync(
            LanguageOptions,
            BatchLanguages
                .Select(code => (code, code == "auto" ? L("Batch.Language.Auto") : LanguageNames.Display(code, Localizer)))
                .ToList());

        _selectedLanguage = LanguageOptions.FirstOrDefault(option => option.Code == previousLanguage) ?? LanguageOptions[0];
        OnPropertyChanged(nameof(SelectedLanguage));
        OnPropertyChanged(nameof(ParameterSummary));
        RebuildModelParameters();
    }

    /// <summary>
    /// 重建下拉后恢复选中项：先按「引擎 + 档位」精确匹配，再退回该引擎的首个档位，最后落到跟随默认。
    /// </summary>
    private EngineOption RestoreEngineSelection(EngineOption? previous)
    {
        if (previous is not null)
        {
            var exact = EngineOptions.FirstOrDefault(option =>
                option.EngineId == previous.EngineId && option.ModelId == previous.ModelId);
            if (exact is not null)
            {
                return exact;
            }

            var sameEngine = EngineOptions.FirstOrDefault(option =>
                option.EngineId == previous.EngineId && option.ModelId is not null);
            if (sameEngine is not null)
            {
                return sameEngine;
            }
        }

        return EngineOptions[0];
    }

    /// <summary>进入批次页时重算已安装档位：引擎中心刚装/卸的模型要立刻反映到下拉与版面开关。</summary>
    public Task OnNavigatedToAsync() => RefreshInstalledStatesAsync();

    /// <summary>
    /// 刷新本地已安装模型快照：引擎下拉与版面开关都依赖它。
    /// 安装/卸载发生在别处（引擎中心），所以每次进入批次页、清单刷新后都要重算。
    /// </summary>
    private async Task RefreshInstalledStatesAsync()
    {
        try
        {
            var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var engine in _registry.GetEngines())
            {
                foreach (var model in engine.Models)
                {
                    if (await IsInstalledAsync(model.ModelId).ConfigureAwait(true))
                    {
                        installed.Add(model.ModelId);
                    }
                }
            }

            _installedModelIds.Clear();
            _installedModelIds.UnionWith(installed);
            _layoutModelInstalled = installed.Contains(LayoutModelId);
            _installedStatesLoaded = true;
            OnPropertyChanged(nameof(CanPreserveLayout));

            RebuildOptions();

            // 版面模型没装：强制关闭（用户想开也开不了）；装了且用户没表过态（首次加载）则回到默认开启。
            if (!_layoutModelInstalled)
            {
                if (_preserveLayout)
                {
                    _preserveLayout = false;
                    _preserveLayoutUserSet = false;
                    OnPropertyChanged(nameof(PreserveLayout));
                }
            }
            else if (!_preserveLayout && !_preserveLayoutUserSet)
            {
                _preserveLayout = true;
                OnPropertyChanged(nameof(PreserveLayout));
            }
        }
        catch (Exception ex) when (ex is ModelInstallException or IOException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "读取模型安装状态失败，批次引擎下拉保持原样");
        }
    }

    /// <summary>版面开关被置灰时的统一说明：点击与代码拒绝都走这里。</summary>
    private void NotifyPreserveLayoutUnavailable() =>
        _toast.Show("Toast.LayoutModelRequired", ToastLevel.Warning);

    private async Task<bool> IsInstalledAsync(string modelId)
    {
        try
        {
            var state = await _install.GetStateAsync(modelId, CancellationToken.None).ConfigureAwait(true);
            return state is ModelInstallState.Installed or ModelInstallState.UpdateAvailable;
        }
        catch (Exception ex) when (ex is ModelInstallException or IOException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "读取模型状态失败：{ModelId}", modelId);
            return false;
        }
    }

    /// <summary>按当前引擎的 adapter 重建推理参数面板；切换引擎时清空旧值。</summary>
    private void RebuildModelParameters()
    {
        InferenceModelParameters.Clear();

        var adapter = SelectedEngineOption?.Adapter ?? ResolveDefaultAdapter();
        foreach (var spec in EngineOptionCatalog.ForAdapter(adapter))
        {
            InferenceModelParameters.Add(new InferenceParameterOption(spec, L(spec.LabelKey)));
        }

        ShowRegionOptions = EngineOptionCatalog.SupportsRegionOptions(adapter);
        OnPropertyChanged(nameof(CanApplyRecommended));
    }

    /// <summary>“跟随应用默认”时取默认引擎的 adapter，与批次执行时的解析口径一致。</summary>
    private string? ResolveDefaultAdapter()
    {
        var configured = _settings.Current.DefaultEngineId;
        var engine = (!string.IsNullOrWhiteSpace(configured) ? _registry.Find(configured) : null)
                     ?? _registry.GetEngines().FirstOrDefault(item => !item.Auxiliary
                                                                     && item.SupportsRid(PlatformRuntime.RuntimeIdentifier));
        return engine?.Adapter;
    }

    private string BuildDefaultEngineName(IReadOnlyList<EngineDescriptor> engines)
    {
        var id = _settings.Current.DefaultEngineId;
        var engine = engines.FirstOrDefault(item => !item.Auxiliary && item.Id == id)
                     ?? engines.FirstOrDefault(item => !item.Auxiliary
                                                       && item.SupportsRid(PlatformRuntime.RuntimeIdentifier));

        return engine is null ? "—" : L(engine.DisplayNameKey);
    }

    private void ToggleInference() => ShowInferenceOptions = !ShowInferenceOptions;

    /// <summary>
    /// 填入 MiniCPM-OCR 官方部署文档（vllm_deploy.md）给出的推荐采样参数，
    /// 便于对照官方基线复现问题。
    /// </summary>
    public void ApplyRecommendedInference()
    {
        var recommended = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["prompt"] = "Text Recognition:",
            ["temperature"] = "0.01",
            ["topP"] = "0.001",
            ["topK"] = "1",
            ["repeatPenalty"] = "1.0",
            ["maxTokens"] = "2048"
        };

        foreach (var parameter in InferenceModelParameters)
        {
            if (recommended.TryGetValue(parameter.Key, out var value))
            {
                parameter.Value = value;
            }
        }

        ShowInferenceOptions = true;
    }

    private void ApplyDefaults()
    {
        var configured = _settings.Current.DefaultEngineId;
        SelectedEngineOption = EngineOptions.FirstOrDefault(option => option.EngineId == configured) ?? EngineOptions[0];
        SelectedLanguage = LanguageOptions.FirstOrDefault();
        SelectedConcurrency = _settings.Current.MaxConcurrency;

        // 版面开关默认跟随安装情况（初始快照尚未加载时为关闭，随后由 RefreshInstalledStatesAsync 校正）。
        _preserveLayout = _layoutModelInstalled;
        OnPropertyChanged(nameof(PreserveLayout));
        _inferenceRecognizeSeals = false;
        OnPropertyChanged(nameof(RecognizeSealsEnabled));

        foreach (var parameter in InferenceModelParameters)
        {
            parameter.Value = string.Empty;
        }
    }

    private async Task AddFilesAsync()
    {
        IReadOnlyList<string> files;
        try
        {
            files = await _dialogs.PickFilesAsync(CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _logger.LogWarning(ex, "打开文件选择器失败");
            return;
        }

        AddPaths(files);
    }

    /// <summary>
    /// 外部入口（文件关联 / 第二实例转发 / 拖放）：文件夹取第一层，只收支持的类型。
    /// 模型包（.zip）不在这里处理，由调用方交给引擎中心导入。
    /// </summary>
    public int AddPaths(IEnumerable<string> paths)
    {
        var dropped = FileDropClassifier.Expand(paths);
        var added = 0;

        foreach (var path in dropped.Documents)
        {
            if (Tasks.Any(task => string.Equals(task.SourcePath, path, StringComparison.OrdinalIgnoreCase)))
            {
                _log.Write(TaskLogLevel.Warning, "Log.File.Duplicate", Path.GetFileName(path));
                continue;
            }

            var info = new FileInfo(path);
            if (!info.Exists)
            {
                continue;
            }

            Tasks.Add(new BatchTaskItemViewModel(
                path,
                info.Length,
                DateTimeOffset.Now,
                ResolveEngineName,
                RemoveTask,
                OpenOverride,
                OpenResult,
                OnTaskAiToggled,
                Localizer)
            {
                IsOverrideEnabled = !IsRunning,
                AiToggleEnabled = AiFeaturesEnabled && !IsRunning,
                IsAiAvailable = AiFeaturesEnabled
            });
            added++;
        }

        if (added > 0)
        {
            _toast.Show("Toast.FilesAdded", ToastLevel.Success, added);
            _log.Write(TaskLogLevel.Info, "Log.File.Added", added);
        }
        else if (dropped.Documents.Count == 0 && dropped.Packages.Count == 0)
        {
            // 一件都用不上时说清楚支持什么，避免「拖了没反应」。
            _toast.Show("Toast.FilesAddEmpty", ToastLevel.Warning);
        }

        if (dropped.UnsupportedCount > 0)
        {
            _toast.Show("Toast.FilesAddSkipped", ToastLevel.Warning, dropped.UnsupportedCount);
        }

        UpdateCounts();
        return added;
    }

    private async Task StartBatchAsync()
    {
        if (IsRunning)
        {
            return;
        }

        var pending = Tasks.Where(task => task.State == BatchItemState.Pending).ToArray();
        if (pending.Length == 0)
        {
            _toast.Show("Toast.Batch.NothingToRun", ToastLevel.Warning);
            return;
        }

        // 版面模型没装时「保留版面结构」不会生效（引擎静默回落逐行/整页）：开跑前给一次可见提示，不阻断执行。
        if (PreserveLayout && !await IsLayoutModelInstalledAsync().ConfigureAwait(true))
        {
            _toast.Show("Toast.LayoutModelMissing", ToastLevel.Warning);
        }

        // 任务开了 AI 但没配置：直接开跑只会静默退回原文，不如先提示去配置。
        if (pending.Any(task => task.AiEnabled))
        {
            await RefreshAiConfiguredAsync().ConfigureAwait(true);
            if (!_isAiConfigured)
            {
                _toast.Show("Toast.AiNotConfigured", ToastLevel.Warning);
                return;
            }
        }

        var options = BuildBatchOptions();
        IsRunning = true;
        _cts = new CancellationTokenSource();

        foreach (var task in pending)
        {
            task.ResetForRun();
        }

        UpdateCounts();
        _log.Write(TaskLogLevel.Info, "Log.Batch.Started", pending.Length, options.MaxConcurrency);

        var progress = new Progress<BatchProgress>(HandleProgress);

        try
        {
            var request = new BatchRequest(
                pending.Select(task => new OcrTaskInput(
                    task.SourcePath,
                    options.DefaultLanguage,
                    task.ParameterOverride?.EngineId,
                    task.ParameterOverride,
                    AiPostProcess: task.AiEnabled)).ToArray(),
                options);

            await _runner.RunAsync(request, progress, _cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            _log.Write(TaskLogLevel.Warning, "Log.Batch.Canceled");
        }
        catch (Exception ex)
        {
            // 不限定异常类型：引擎初始化失败（原生库缺失、模型损坏）也必须弹提示，
            // 不能让异常冒到 UI 线程把整个进程带走。
            _logger.LogError(ex, "批量执行异常");
            _log.Write(TaskLogLevel.Error, "Log.Batch.Failed", ex.Message);
            _toast.Show("Toast.BatchCrashed", ToastLevel.Error, ex.Message);
        }
        finally
        {
            if (_cts.IsCancellationRequested)
            {
                foreach (var task in Tasks)
                {
                    task.MarkCanceled();
                }
            }

            _cts.Dispose();
            _cts = null;
            IsRunning = false;
            UpdateCounts();

            _log.Write(TaskLogLevel.Info, "Log.Batch.Finished", SucceededCount, FailedCount, CanceledCount);

            // 文案必须与日志口径一致：取消过的批次不能再报“完成”。
            if (CanceledCount > 0)
            {
                _toast.Show("Toast.BatchCanceled", ToastLevel.Warning, SucceededCount, FailedCount, CanceledCount);
            }
            else if (SucceededCount > 0)
            {
                _toast.Show("Toast.BatchFinished", ToastLevel.Success, SucceededCount, FailedCount);
            }
            else if (FailedCount > 0)
            {
                _toast.Show("Toast.BatchFailed", ToastLevel.Error, FailedCount);
            }
        }
    }

    private void CancelBatch()
    {
        if (!IsRunning)
        {
            return;
        }

        _cts?.Cancel();
        _log.Write(TaskLogLevel.Warning, "Log.Batch.CancelRequested");
    }

    private async Task RetryFailedAsync()
    {
        if (IsRunning)
        {
            return;
        }

        foreach (var task in Tasks.Where(task => task.State is BatchItemState.Failed or BatchItemState.Canceled))
        {
            task.ResetForRun();
        }

        UpdateCounts();
        await StartBatchAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// 版面模型（PP-DocLayoutV4）是否已安装。
    /// 查询失败时按「已安装」处理：宁可漏提示，也不要每次开跑都误报。
    /// </summary>
    private async Task<bool> IsLayoutModelInstalledAsync()
    {
        try
        {
            var state = await _install.GetStateAsync(LayoutModelId, CancellationToken.None).ConfigureAwait(true);
            return state is ModelInstallState.Installed or ModelInstallState.UpdateAvailable;
        }
        catch (Exception ex) when (ex is ModelInstallException or IOException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "读取版面模型状态失败，跳过版面提示");
            return true;
        }
    }

    private void ClearQueue()
    {
        if (IsRunning)
        {
            _toast.Show("Toast.Batch.RunningCannotClear", ToastLevel.Warning);
            return;
        }

        Tasks.Clear();
        UpdateCounts();
        _log.Write(TaskLogLevel.Info, "Log.Batch.Cleared");
    }

    private void RemoveTask(BatchTaskItemViewModel task)
    {
        if (task.State == BatchItemState.Running)
        {
            return;
        }

        Tasks.Remove(task);
        UpdateCounts();
    }

    private void OpenOverride(BatchTaskItemViewModel task)
    {
        // 参数在任务开始时快照，运行中修改不会有任何效果，直接拒绝而不是假装成功。
        if (IsRunning)
        {
            _toast.Show("Toast.OverrideLocked", ToastLevel.Warning);
            return;
        }

        _overrideTask = task;
        Override.Open(task, BuildBatchOptions());
    }

    private void ApplyOverride(OcrParameterOverride? parameterOverride)
    {
        if (_overrideTask is null)
        {
            return;
        }

        if (IsRunning)
        {
            Override.Close();
            _overrideTask = null;
            _toast.Show("Toast.OverrideLocked", ToastLevel.Warning);
            return;
        }

        _overrideTask.ParameterOverride = parameterOverride;
        _log.Write(
            TaskLogLevel.Info,
            "Log.Batch.OverrideApplied",
            _overrideTask.FileName,
            parameterOverride is null ? L("Batch.FollowBatch") : L("Batch.Override.Applied"));

        _overrideTask = null;
    }

    private void OpenResult(BatchTaskItemViewModel task)
    {
        if (task.Record is { } record)
        {
            _navigation.OpenResult(record);
        }
    }

    private void HandleProgress(BatchProgress progress)
    {
        // 引擎线程的进度经 Progress<T> 异步投递，批次结束后仍可能排到 UI 队列；
        // 迟到的「识别中」不得覆盖已完成 / 已取消的终态。
        if (!IsRunning && progress.State == BatchItemState.Running)
        {
            return;
        }

        var task = Tasks.FirstOrDefault(item =>
            string.Equals(item.SourcePath, progress.TaskId, StringComparison.Ordinal));

        if (task is null)
        {
            return;
        }

        ResultRecord? record = null;
        if (progress.State == BatchItemState.Succeeded && progress.ItemResult?.Result is { } result)
        {
            record = new ResultRecord(
                result,
                task.SourcePath,
                ResolveEngineName(result.EngineId),
                result.Language,
                DateTimeOffset.Now);

            _results.Add(record);
            _log.Write(
                TaskLogLevel.Success,
                "Log.Batch.ItemSucceeded",
                task.FileName,
                result.Pages.Count,
                UiFormat.Duration(result.Duration));
        }
        else if (progress.State == BatchItemState.Failed)
        {
            _log.Write(
                TaskLogLevel.Error,
                "Log.Batch.ItemFailed",
                task.FileName,
                progress.ErrorMessageKey is { } key ? L(key) : L("Engine.Error.Unknown"));
        }

        task.Apply(progress, record);
        UpdateCounts();
    }

    private BatchOptions BuildBatchOptions()
    {
        var fallbackEngine = _registry.GetEngines()
                                 .FirstOrDefault(engine => !engine.Auxiliary && engine.SupportsRid(PlatformRuntime.RuntimeIdentifier))?.Id
                             ?? ParameterMergeService.FallbackEngineId;

        // AI 后处理连接参数快照：是否真的调用由任务级开关决定（见 OcrTaskInput.AiPostProcess）。
        // 全局开关关闭时强制 Enabled=false，保证即使任务残留了旧标记也不会发起请求。
        var aiOptions = (_settings.Current.AiPostProcess ?? new AiPostProcessSettings()).ToOptions();
        return new BatchOptions(
            DefaultEngineId: SelectedEngineOption?.EngineId
                             ?? _settings.Current.DefaultEngineId
                             ?? fallbackEngine,
            DefaultLanguage: SelectedLanguage?.Code ?? "auto",
            PreserveLayout: PreserveLayout,
            MaxConcurrency: SelectedConcurrency,
            EngineOptions: BuildEngineOptions(),
            AiPostProcess: AiFeaturesEnabled ? aiOptions : aiOptions with { Enabled = false });
    }

    /// <summary>
    /// 批次级引擎推理参数：留空表示沿用引擎/模型默认；数值非法时忽略该项并记日志。
    /// </summary>
    private Dictionary<string, string> BuildEngineOptions()
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // 面板只展示当前引擎的参数（提示词 / 采样 / PP-OCR 阈值），留空即不覆盖
        foreach (var parameter in InferenceModelParameters)
        {
            if (parameter.Kind == EngineOptionKind.Text)
            {
                if (!string.IsNullOrWhiteSpace(parameter.Value))
                {
                    options[parameter.Key] = parameter.Value.Trim();
                }
            }
            else
            {
                AddNumber(options, parameter.Key, parameter.Value, double.MinValue, double.MaxValue);
            }
        }

        // 区域级开关默认关闭，显式下发（不再依赖模型默认值）；
        // 方向分类恒开启、EXIF 方向恒按模型 meta 处理，不再有批次开关。
        // 图表不设批次开关：固定按引擎的 ChartPrompt 处理，需要关闭时改模型 meta。
        if (ShowRegionOptions)
        {
            AddFlag(options, "recognizeSeals", _inferenceRecognizeSeals);
        }

        // 选了具体档位就按档位下发：引擎的模型定位器优先使用该 id（多量化版本共存时决定调用哪一个）。
        if (SelectedEngineOption?.ModelId is { Length: > 0 } modelId)
        {
            options["model"] = modelId;
        }

        return options;
    }

    private static void AddFlag(Dictionary<string, string> options, string key, bool? value)
    {
        if (value is { } flag)
        {
            options[key] = flag ? "true" : "false";
        }
    }

    private void AddNumber(
        Dictionary<string, string> options,
        string key,
        string text,
        double min,
        double max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (!double.TryParse(
                text.Trim(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var value)
            || !double.IsFinite(value)
            || value < min
            || value > max)
        {
            _logger.LogWarning("忽略非法的推理参数 {Key}：{Value}", key, text);
            return;
        }

        options[key] = value.ToString(CultureInfo.InvariantCulture);
    }

    private string ResolveEngineName(string? engineId)
    {
        if (string.IsNullOrWhiteSpace(engineId))
        {
            return L("Batch.FollowBatch");
        }

        var engine = _registry.Find(engineId);
        return engine is null ? engineId : L(engine.DisplayNameKey);
    }

    private void HandleTasksChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateCounts();

    private void HandleRegistryChanged(object? sender, EventArgs e) =>
        _dispatcher.Post(() => _ = RefreshInstalledStatesAsync());

    private void UpdateCounts()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(HasCanceled));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(RunningCount));
        OnPropertyChanged(nameof(SucceededCount));
        OnPropertyChanged(nameof(FailedCount));
        OnPropertyChanged(nameof(CanceledCount));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(TaskCountBadge));
        // 队列变化会直接影响「有没有任务开着 AI 却还没配置」的提示条。
        OnPropertyChanged(nameof(ShowAiConfigNotice));
        OnPropertyChanged(nameof(OverallProgress));
        OnPropertyChanged(nameof(ExecutionStatus));
        NotifyExecutionDependents();
    }

    private void NotifyExecutionDependents()
    {
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanRetryFailed));
        OnPropertyChanged(nameof(CanClear));
        OnPropertyChanged(nameof(CanEditOverrides));
        OnPropertyChanged(nameof(ExecutionStatus));

        foreach (var task in Tasks)
        {
            task.IsOverrideEnabled = !IsRunning;
            task.AiToggleEnabled = AiFeaturesEnabled && !IsRunning;
            task.IsAiAvailable = AiFeaturesEnabled;
        }
    }

    private void HandleSettingsChanged(object? sender, EventArgs e) => _dispatcher.Post(SyncDefaultsFromSettings);

    /// <summary>
    /// 设置页保存后即时同步：并发数直接跟随，“跟随应用默认（xx）”的引擎名同步刷新。
    /// 用户已手动选定的引擎/语言不覆盖，避免把显式选择改掉。
    /// </summary>
    private void SyncDefaultsFromSettings()
    {
        var engines = _registry.GetEngines();

        if (EngineOptions.Count > 0 && EngineOptions[0].EngineId is null)
        {
            EngineOptions[0] = new EngineOption(null, F("Batch.FollowDefault", BuildDefaultEngineName(engines)));

            if (SelectedEngineOption?.EngineId is null)
            {
                _selectedEngineOption = EngineOptions[0];
                OnPropertyChanged(nameof(SelectedEngineOption));
            }
        }

        SelectedConcurrency = _settings.Current.MaxConcurrency;
        OnPropertyChanged(nameof(ParameterSummary));

        // 在线模型页保存后可能补齐/清空配置：重新判断能否开启 AI。
        _ = RefreshAiConfiguredAsync();
    }

    /// <summary>任务级 AI 开关变化：没配置就当场提示，并让提示条按需出现。</summary>
    private void OnTaskAiToggled(BatchTaskItemViewModel task)
    {
        if (task.AiEnabled && AiFeaturesEnabled && !_isAiConfigured)
        {
            _toast.Show("Toast.AiNotConfigured", ToastLevel.Warning);
        }

        OnPropertyChanged(nameof(ShowAiConfigNotice));
    }

    /// <summary>
    /// 重新判定「AI 是否可用」：当前接入要有模型，且在凭证库里存了密钥。
    /// 密钥只在需要时读取，不缓存内容本身。
    /// </summary>
    private async Task RefreshAiConfiguredAsync()
    {
        // 全局开关关闭：不读凭证库，直接判定为不可用（提示条仍被 ShowAiConfigNotice 挡住）。
        if (!AiFeaturesEnabled)
        {
            _isAiConfigured = false;
            OnPropertyChanged(nameof(IsAiConfigured));
            OnPropertyChanged(nameof(ShowAiConfigNotice));
            return;
        }

        var ai = (_settings.Current.AiPostProcess ?? new AiPostProcessSettings()).Normalize();
        var provider = ai.ResolveActiveProvider();
        var configured = provider is { } active && !string.IsNullOrWhiteSpace(active.Model);

        if (configured)
        {
            try
            {
                var secret = await _secretStore
                    .ReadAsync(AiProviderSecretKey.For(provider!.Id), CancellationToken.None)
                    .ConfigureAwait(true);
                configured = secret.Success && !string.IsNullOrWhiteSpace(secret.Secret);
            }
            catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "读取 AI 密钥失败");
                configured = false;
            }
        }

        if (_isAiConfigured == configured)
        {
            return;
        }

        _isAiConfigured = configured;
        OnPropertyChanged(nameof(IsAiConfigured));
        OnPropertyChanged(nameof(ShowAiConfigNotice));
    }

    protected override void OnLanguageChanged()
    {
        RebuildOptions();
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(StartLabel));
        OnPropertyChanged(nameof(CancelLabel));
        OnPropertyChanged(nameof(RetryLabel));
        OnPropertyChanged(nameof(ClearLabel));
        OnPropertyChanged(nameof(AddFilesLabel));
        OnPropertyChanged(nameof(EngineLabel));
        OnPropertyChanged(nameof(InferenceToggleText));
        OnPropertyChanged(nameof(InferenceToggleIcon));
        OnPropertyChanged(nameof(InferenceToggleLabel));
        OnPropertyChanged(nameof(InferenceHint));
        OnPropertyChanged(nameof(InferenceRecommendedLabel));
        OnPropertyChanged(nameof(InferenceRecommendedHint));
        OnPropertyChanged(nameof(InferenceRecognizeSealsLabel));
        OnPropertyChanged(nameof(LanguageLabel));
        OnPropertyChanged(nameof(ConcurrencyLabel));
        OnPropertyChanged(nameof(LayoutLabel));
        OnPropertyChanged(nameof(PreserveLayoutLabel));
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(QueueTitle));
        OnPropertyChanged(nameof(FileHeader));
        OnPropertyChanged(nameof(SizeHeader));
        OnPropertyChanged(nameof(EngineHeader));
        OnPropertyChanged(nameof(LanguageHeader));
        OnPropertyChanged(nameof(StatusHeader));
        OnPropertyChanged(nameof(ProgressHeader));
        OnPropertyChanged(nameof(AiHeader));
        OnPropertyChanged(nameof(ActionsHeader));
        OnPropertyChanged(nameof(SucceededLabel));
        OnPropertyChanged(nameof(RunningLabel));
        OnPropertyChanged(nameof(PendingLabel));
        OnPropertyChanged(nameof(FailedLabel));
        OnPropertyChanged(nameof(CanceledLabel));
        OnPropertyChanged(nameof(ViewResultLabel));
        OnPropertyChanged(nameof(CancelTaskLabel));
        OnPropertyChanged(nameof(OverrideLabel));
        OnPropertyChanged(nameof(RemoveLabel));
        OnPropertyChanged(nameof(FollowBatchLabel));
        UpdateCounts();
    }

    protected override void DisposeCore()
    {
        _cts?.Dispose();
        _updater.Changed -= HandleRegistryChanged;
        _settings.Changed -= HandleSettingsChanged;
        Tasks.CollectionChanged -= HandleTasksChanged;
    }
}
