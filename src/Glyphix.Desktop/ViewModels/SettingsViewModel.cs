using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Glyphix.Ai;
using Glyphix.Core.Configuration;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Glyphix.Desktop.Services;
using Glyphix.Media;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;
using Glyphix.Desktop.Services.Logging;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.ViewModels;

/// <summary>设置页：语言/主题/默认引擎/代理/清单源/存储/更新，全部即时生效并落盘。</summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private readonly ISettingsStore _settings;
    private readonly IEngineRegistry _registry;
    private readonly IProxyResolver _proxyResolver;
    private readonly IAppPaths _paths;
    private readonly IShellService _shell;
    private readonly IToastService _toast;
    private readonly ITaskLogService _log;
    private readonly IUpdateService _update;
    private readonly IThemeService _themeService;
    private readonly ThemeManager _themeManager;
    private readonly AiOptions _aiOptions;
    private readonly ILogger<SettingsViewModel> _logger;

    private AppSettings Settings => _settings.Current;

    private LanguageOption? _selectedLanguageOption;
    private ThemeOption? _selectedThemeOption;
    private EngineOption? _selectedDefaultEngine;
    private LanguageOption? _selectedDefaultLanguage;
    private int _maxConcurrency = 1;
    private ProxyModeOption? _selectedProxyMode;
    private string _proxyHost = string.Empty;
    private string _proxyPort = string.Empty;
    private string _proxyNoProxy = string.Empty;
    private bool _useProxyAuthentication;
    private string _proxyError = string.Empty;
    private string _proxyStatus = string.Empty;
    private string _catalogSource = string.Empty;
    private string _catalogSourceStatus = string.Empty;
    private FormatOption? _selectedExportFormat;
    private bool _checkUpdatesOnStartup = true;
    private bool _debugMode;
    private string _updateStatus = string.Empty;

    public SettingsViewModel(
        ISettingsStore settings,
        IEngineRegistry registry,
        IEngineRegistryUpdater updater,
        IProxyResolver proxyResolver,
        IAppPaths paths,
        IShellService shell,
        IToastService toast,
        ITaskLogService log,
        IUpdateService update,
        IThemeService themeService,
        ThemeManager themeManager,
        AiOptions aiOptions,
        ILocalizer localizer,
        ILogger<SettingsViewModel> logger)
        : base(localizer)
    {
        _settings = settings;
        _registry = registry;
        _proxyResolver = proxyResolver;
        _paths = paths;
        _shell = shell;
        _toast = toast;
        _log = log;
        _update = update;
        _themeService = themeService;
        _themeManager = themeManager;
        _aiOptions = aiOptions;
        _logger = logger;

        OpenModelDirectoryCommand = new AsyncRelayCommand(() => OpenFolderAsync(_paths.ModelDirectory));
        OpenLogDirectoryCommand = new AsyncRelayCommand(() => OpenFolderAsync(_paths.LogDirectory));
        RestoreCatalogSourceCommand = new AsyncRelayCommand(RestoreCatalogSourceAsync);
        CheckUpdateCommand = new AsyncRelayCommand(CheckUpdateAsync);
        ResetProxyCommand = new RelayCommand(ResetProxy);

        BuildOptions();
        LoadFromSettings();
        updater.Changed += HandleRegistryChanged;
    }

    public string Title => L("Settings.PageTitle");

    public string Description => L("Settings.PageDescription");

    public ObservableCollection<LanguageOption> LanguageOptions { get; } = [];

    public ObservableCollection<ThemeOption> ThemeOptions { get; } = [];

    public ObservableCollection<EngineOption> DefaultEngineOptions { get; } = [];

    public ObservableCollection<LanguageOption> DefaultLanguageOptions { get; } = [];

    public IReadOnlyList<int> ConcurrencyOptions { get; } = [1, 2, 3];

    public ObservableCollection<ProxyModeOption> ProxyModes { get; } = [];

    public IReadOnlyList<FormatOption> ExportFormats { get; } =
    [
        new("txt", "TXT"),
        new("json", "JSON"),
        new("csv", "CSV"),
        new("markdown", "Markdown"),
        new("html", "HTML"),
        new("docx", "Word"),
        new("xlsx", "Excel")
    ];

    public IAsyncRelayCommand OpenModelDirectoryCommand { get; }

    public IAsyncRelayCommand OpenLogDirectoryCommand { get; }

    public IAsyncRelayCommand RestoreCatalogSourceCommand { get; }

    public IAsyncRelayCommand CheckUpdateCommand { get; }

    public IRelayCommand ResetProxyCommand { get; }

    public string GeneralTitle => L("Settings.General.Title");

    public string ProxyTitle => L("Settings.Proxy.Title");

    public string StorageTitle => L("Settings.Storage.Title");

    public string UpdateTitle => L("Settings.Update.Title");

    public string LanguageLabel => L("Settings.General.Language");

    public string ThemeLabel => L("Settings.General.Theme");

    public string DefaultEngineLabel => L("Settings.General.DefaultEngine");

    public string DefaultLanguageLabel => L("Settings.General.DefaultLanguage");

    public string ConcurrencyLabel => L("Settings.General.Concurrency");

    public string ProxyModeLabel => L("Settings.Proxy.Mode");

    public string ProxyHostLabel => L("Settings.Proxy.Host");

    public string ProxyPortLabel => L("Settings.Proxy.Port");

    public string ProxyNoProxyLabel => L("Settings.Proxy.NoProxy");

    public string ProxyAuthLabel => L("Settings.Proxy.Authentication");

    public string ProxyNotice => L("Settings.Proxy.Notice");

    public string ModelDirectoryLabel => L("Settings.Storage.ModelDirectory");

    public string LogDirectoryLabel => L("Settings.Storage.LogDirectory");

    public string ExportFormatLabel => L("Settings.Storage.DefaultExportFormat");

    public string CatalogSourceLabel => L("Settings.Storage.CatalogSource");

    public string CheckUpdatesLabel => L("Settings.Update.CheckOnStartup");

    public string CurrentVersionLabel => L("Settings.Update.CurrentVersion");

    public string OpenLabel => L("Settings.Storage.Open");

    public string RestoreDefaultLabel => L("Settings.Storage.RestoreDefault");

    public string ResetProxyLabel => L("Settings.Proxy.Reset");

    public string CheckNowLabel => L("Settings.Update.CheckNow");

    public string ProxyHostPlaceholder => L("Settings.Proxy.HostPlaceholder");

    public string ProxyPortPlaceholder => L("Settings.Proxy.PortPlaceholder");

    public string ProxyNoProxyPlaceholder => L("Settings.Proxy.NoProxyPlaceholder");

    public string CatalogSourcePlaceholder => L("Settings.Storage.CatalogSourcePlaceholder");

    public string ProxyAuthHint => L("Settings.Proxy.AuthHint");

    public string CurrentVersionText => AppInfo.Version;

    public string ModelDirectory => _paths.ModelDirectory;

    public string LogDirectory => _paths.LogDirectory;

    public LanguageOption? SelectedLanguageOption
    {
        get => _selectedLanguageOption;
        set
        {
            if (!SetProperty(ref _selectedLanguageOption, value) || value is null)
            {
                return;
            }

            Settings.Language = value.Code;
            SaveSettings();
            Localizer.SetLanguage(value.Code);
        }
    }

    public ThemeOption? SelectedThemeOption
    {
        get => _selectedThemeOption;
        set
        {
            if (!SetProperty(ref _selectedThemeOption, value) || value is null)
            {
                return;
            }

            Settings.Theme = value.Value;
            SaveSettings();
            _themeManager.Apply(value.Value);
        }
    }

    public EngineOption? SelectedDefaultEngine
    {
        get => _selectedDefaultEngine;
        set
        {
            if (!SetProperty(ref _selectedDefaultEngine, value))
            {
                return;
            }

            Settings.DefaultEngineId = value?.EngineId;
            SaveSettings();
            _log.Write(TaskLogLevel.Info, "Log.Settings.Changed", L("Settings.General.DefaultEngine"));
        }
    }

    public LanguageOption? SelectedDefaultLanguage
    {
        get => _selectedDefaultLanguage;
        set
        {
            if (!SetProperty(ref _selectedDefaultLanguage, value))
            {
                return;
            }

            Settings.DefaultLanguage = value?.Code ?? "auto";
            SaveSettings();
        }
    }

    public int MaxConcurrency
    {
        get => _maxConcurrency;
        set
        {
            if (!SetProperty(ref _maxConcurrency, Math.Clamp(value, 1, AppSettings.MaxConcurrencyLimit)))
            {
                return;
            }

            Settings.MaxConcurrency = _maxConcurrency;
            SaveSettings();
        }
    }

    public ProxyModeOption? SelectedProxyMode
    {
        get => _selectedProxyMode;
        set
        {
            if (!SetProperty(ref _selectedProxyMode, value))
            {
                return;
            }

            Settings.Proxy = Settings.Proxy with { Mode = value?.Value ?? ProxyMode.None };
            SaveProxy();
            _ = RefreshProxyStatusAsync();
        }
    }

    public string ProxyHost
    {
        get => _proxyHost;
        set
        {
            if (SetProperty(ref _proxyHost, value))
            {
                Settings.Proxy = Settings.Proxy with { Host = value };
                SaveProxy();
            }
        }
    }

    public string ProxyPort
    {
        get => _proxyPort;
        set
        {
            if (!SetProperty(ref _proxyPort, value))
            {
                return;
            }

            Settings.Proxy = Settings.Proxy with
            {
                Port = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) ? port : null
            };
            SaveProxy();
        }
    }

    public string ProxyNoProxy
    {
        get => _proxyNoProxy;
        set
        {
            if (SetProperty(ref _proxyNoProxy, value))
            {
                Settings.Proxy = Settings.Proxy with { NoProxy = value };
                SaveProxy();
            }
        }
    }

    public bool UseProxyAuthentication
    {
        get => _useProxyAuthentication;
        set
        {
            if (SetProperty(ref _useProxyAuthentication, value))
            {
                Settings.Proxy = Settings.Proxy with { UseAuthentication = value };
                SaveProxy();
            }
        }
    }

    public string ProxyError
    {
        get => _proxyError;
        private set
        {
            if (SetProperty(ref _proxyError, value))
            {
                OnPropertyChanged(nameof(HasProxyError));
            }
        }
    }

    public bool HasProxyError => !string.IsNullOrWhiteSpace(ProxyError);

    public string ProxyStatus
    {
        get => _proxyStatus;
        private set => SetProperty(ref _proxyStatus, value);
    }

    public string CatalogSource
    {
        get => _catalogSource;
        set
        {
            if (!SetProperty(ref _catalogSource, value))
            {
                return;
            }

            var normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            Settings.CatalogSource = normalized;
            _aiOptions.CatalogSourceOverride = normalized;
            SaveSettings();
            _ = RefreshCatalogSourceStatusAsync();
        }
    }

    public string CatalogSourceStatus
    {
        get => _catalogSourceStatus;
        private set => SetProperty(ref _catalogSourceStatus, value);
    }

    public FormatOption? SelectedExportFormat
    {
        get => _selectedExportFormat;
        set
        {
            if (!SetProperty(ref _selectedExportFormat, value))
            {
                return;
            }

            Settings.LastExportFormat = value?.Code;
            SaveSettings();
        }
    }

    public bool CheckUpdatesOnStartup
    {
        get => _checkUpdatesOnStartup;
        set
        {
            if (!SetProperty(ref _checkUpdatesOnStartup, value))
            {
                return;
            }

            Settings.CheckUpdatesOnStartup = value;
            SaveSettings();
        }
    }

    /// <summary>
    /// 调试模式开关：立即切换日志级别并落盘；开启期间下载/校验/安装会输出逐步耗时。
    /// </summary>
    public bool DebugMode
    {
        get => _debugMode;
        set
        {
            if (!SetProperty(ref _debugMode, value))
            {
                return;
            }

            Settings.DebugMode = value;
            SaveSettings();
            AppLogger.SetDebugMode(value);

            OnPropertyChanged(nameof(IsDebugMode));
            _log.Write(TaskLogLevel.Info, value ? "Log.Settings.DebugEnabled" : "Log.Settings.DebugDisabled");
        }
    }

    public bool IsDebugMode => _debugMode;

    public string DebugModeLabel => L("Settings.Debug.Label");

    public string DebugModeHint => L("Settings.Debug.Hint");

    public string DebugModeNotice => L("Settings.Debug.Notice");

    public string UpdateStatus
    {
        get => _updateStatus;
        private set => SetProperty(ref _updateStatus, value);
    }

    public async Task InitializeAsync(CancellationToken token)
    {
        var systemTheme = await _themeService.GetSystemThemeAsync(token).ConfigureAwait(true);
        _log.Write(TaskLogLevel.Info, "Log.Settings.ThemeProbed", systemTheme.ToString());

        await RefreshProxyStatusAsync().ConfigureAwait(true);
        await RefreshCatalogSourceStatusAsync().ConfigureAwait(true);

        if (Settings.CheckUpdatesOnStartup)
        {
            await CheckUpdateAsync().ConfigureAwait(true);
        }
    }

    private void BuildOptions()
    {
        LanguageOptions.Clear();
        foreach (var language in LanguageRegistry.Supported)
        {
            LanguageOptions.Add(new LanguageOption(language.Code, L(language.DisplayNameKey)));
        }

        ThemeOptions.Clear();
        ThemeOptions.Add(new ThemeOption("System", L("Settings.Theme.System")));
        ThemeOptions.Add(new ThemeOption("Light", L("Settings.Theme.Light")));
        ThemeOptions.Add(new ThemeOption("Dark", L("Settings.Theme.Dark")));

        DefaultLanguageOptions.Clear();
        DefaultLanguageOptions.Add(new LanguageOption("auto", L("Batch.Language.Auto")));
        foreach (var code in new[] { "zh-CN", "en-US", "ja-JP" })
        {
            DefaultLanguageOptions.Add(new LanguageOption(code, LanguageNames.Display(code, Localizer)));
        }

        ProxyModes.Clear();
        ProxyModes.Add(new ProxyModeOption(ProxyMode.None, L("Settings.Proxy.Mode.None")));
        ProxyModes.Add(new ProxyModeOption(ProxyMode.System, L("Settings.Proxy.Mode.System")));
        ProxyModes.Add(new ProxyModeOption(ProxyMode.Manual, L("Settings.Proxy.Mode.Manual")));

        RebuildEngineOptions();
    }

    private void RebuildEngineOptions()
    {
        var previous = SelectedDefaultEngine?.EngineId ?? Settings.DefaultEngineId;

        DefaultEngineOptions.Clear();
        DefaultEngineOptions.Add(new EngineOption(null, L("Settings.General.EngineAuto")));

        foreach (var engine in _registry.GetEngines())
        {
            // 辅助组件（如版面模型）只参与安装，不作为识别引擎出现在默认引擎下拉框。
            if (engine.Auxiliary)
            {
                continue;
            }

            DefaultEngineOptions.Add(new EngineOption(engine.Id, L(engine.DisplayNameKey)));
        }

        _selectedDefaultEngine = DefaultEngineOptions.FirstOrDefault(option => option.EngineId == previous)
                                 ?? DefaultEngineOptions[0];
        OnPropertyChanged(nameof(SelectedDefaultEngine));
    }

    private void LoadFromSettings()
    {
        _selectedLanguageOption = LanguageOptions.FirstOrDefault(
                                      option => option.Code == LanguageRegistry.Normalize(Settings.Language))
                                  ?? LanguageOptions[0];
        _selectedThemeOption = ThemeOptions.FirstOrDefault(option => option.Value == Settings.Theme) ?? ThemeOptions[0];
        _selectedDefaultLanguage = DefaultLanguageOptions.FirstOrDefault(option => option.Code == Settings.DefaultLanguage)
                                   ?? DefaultLanguageOptions[0];
        _maxConcurrency = Settings.MaxConcurrency;
        _selectedProxyMode = ProxyModes.FirstOrDefault(option => option.Value == Settings.Proxy.Mode) ?? ProxyModes[1];
        _proxyHost = Settings.Proxy.Host ?? string.Empty;
        _proxyPort = Settings.Proxy.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _proxyNoProxy = Settings.Proxy.NoProxy ?? string.Empty;
        _useProxyAuthentication = Settings.Proxy.UseAuthentication;
        _catalogSource = Settings.CatalogSource ?? string.Empty;
        _selectedExportFormat = ExportFormats.FirstOrDefault(option =>
            string.Equals(option.Code, Settings.LastExportFormat, StringComparison.OrdinalIgnoreCase)) ?? ExportFormats[0];
        _checkUpdatesOnStartup = Settings.CheckUpdatesOnStartup;
        _debugMode = Settings.DebugMode;

        OnPropertyChanged(nameof(SelectedLanguageOption));
        OnPropertyChanged(nameof(SelectedThemeOption));
        OnPropertyChanged(nameof(SelectedDefaultLanguage));
        OnPropertyChanged(nameof(MaxConcurrency));
        OnPropertyChanged(nameof(SelectedProxyMode));
        OnPropertyChanged(nameof(ProxyHost));
        OnPropertyChanged(nameof(ProxyPort));
        OnPropertyChanged(nameof(ProxyNoProxy));
        OnPropertyChanged(nameof(UseProxyAuthentication));
        OnPropertyChanged(nameof(CatalogSource));
        OnPropertyChanged(nameof(SelectedExportFormat));
        OnPropertyChanged(nameof(CheckUpdatesOnStartup));
        OnPropertyChanged(nameof(DebugMode));
        OnPropertyChanged(nameof(IsDebugMode));
    }

    private void SaveProxy()
    {
        var errors = ProxySettingsValidator.Validate(Settings.Proxy);
        ProxyError = errors.Count == 0 ? string.Empty : L(errors[0]);
        SaveSettings();
    }

    private void ResetProxy()
    {
        Settings.Proxy = new ProxySettings();
        SaveSettings();
        LoadFromSettings();
        _ = RefreshProxyStatusAsync();
        _toast.Show("Toast.ProxyReset", ToastLevel.Info);
    }

    private async Task RefreshProxyStatusAsync()
    {
        try
        {
            var resolution = await _proxyResolver
                .ResolveAsync(Settings.Proxy.Mode, Settings.Proxy, CancellationToken.None)
                .ConfigureAwait(true);

            ProxyStatus = resolution.Enabled
                ? F("Settings.Proxy.Status.Enabled", resolution.SourceDescription)
                : L("Settings.Proxy.Status.Disabled");
        }
        catch (Exception ex) when (ex is InvalidOperationException or UriFormatException)
        {
            _logger.LogWarning(ex, "读取代理状态失败");
            ProxyStatus = L("Settings.Proxy.Status.Unavailable");
        }
    }

    private async Task RefreshCatalogSourceStatusAsync()
    {
        await Task.CompletedTask.ConfigureAwait(true);
        CatalogSourceStatus = string.IsNullOrWhiteSpace(Settings.CatalogSource)
            ? L("Settings.Storage.CatalogSourceDefault")
            : F("Settings.Storage.CatalogSourceCurrent", Settings.CatalogSource);
    }

    private async Task RestoreCatalogSourceAsync()
    {
        _aiOptions.CatalogSourceOverride = null;
        Settings.CatalogSource = null;
        SaveSettings();
        _catalogSource = string.Empty;
        OnPropertyChanged(nameof(CatalogSource));
        await RefreshCatalogSourceStatusAsync().ConfigureAwait(true);
        _toast.Show("Toast.CatalogSourceReset", ToastLevel.Success);
    }

    private async Task CheckUpdateAsync()
    {
        try
        {
            var result = await _update.CheckAsync(CancellationToken.None).ConfigureAwait(true);
            UpdateStatus = result.IsNewer && result.LatestVersion is { Length: > 0 }
                ? F("Settings.Update.Available", result.LatestVersion)
                : result.MessageKey is { Length: > 0 }
                    ? L(result.MessageKey)
                    : L("Settings.Update.UpToDate");

            _log.Write(TaskLogLevel.Info, "Log.Update.Checked", UpdateStatus);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            _logger.LogWarning(ex, "检查更新失败");
            UpdateStatus = L("Settings.Update.Failed");
        }
    }

    private async Task OpenFolderAsync(string path)
    {
        if (!await _shell.OpenFolderAsync(path).ConfigureAwait(true))
        {
            _toast.Show("Toast.OpenFolderFailed", ToastLevel.Error);
        }
    }

    private void HandleRegistryChanged(object? sender, EventArgs e) => RebuildEngineOptions();

    protected override void OnLanguageChanged()
    {
        BuildOptions();
        LoadFromSettings();
        _ = RefreshProxyStatusAsync();
        _ = RefreshCatalogSourceStatusAsync();

        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(GeneralTitle));
        OnPropertyChanged(nameof(ProxyTitle));
        OnPropertyChanged(nameof(StorageTitle));
        OnPropertyChanged(nameof(UpdateTitle));
        OnPropertyChanged(nameof(LanguageLabel));
        OnPropertyChanged(nameof(ThemeLabel));
        OnPropertyChanged(nameof(DefaultEngineLabel));
        OnPropertyChanged(nameof(DefaultLanguageLabel));
        OnPropertyChanged(nameof(ConcurrencyLabel));
        OnPropertyChanged(nameof(ProxyModeLabel));
        OnPropertyChanged(nameof(ProxyHostLabel));
        OnPropertyChanged(nameof(ProxyPortLabel));
        OnPropertyChanged(nameof(ProxyNoProxyLabel));
        OnPropertyChanged(nameof(ProxyAuthLabel));
        OnPropertyChanged(nameof(ProxyNotice));
        OnPropertyChanged(nameof(ModelDirectoryLabel));
        OnPropertyChanged(nameof(LogDirectoryLabel));
        OnPropertyChanged(nameof(ExportFormatLabel));
        OnPropertyChanged(nameof(CatalogSourceLabel));
        OnPropertyChanged(nameof(CheckUpdatesLabel));
        OnPropertyChanged(nameof(CurrentVersionLabel));
        OnPropertyChanged(nameof(OpenLabel));
        OnPropertyChanged(nameof(RestoreDefaultLabel));
        OnPropertyChanged(nameof(ResetProxyLabel));
        OnPropertyChanged(nameof(CheckNowLabel));
        OnPropertyChanged(nameof(DebugModeLabel));
        OnPropertyChanged(nameof(DebugModeHint));
        OnPropertyChanged(nameof(DebugModeNotice));
        OnPropertyChanged(nameof(ProxyHostPlaceholder));
        OnPropertyChanged(nameof(ProxyPortPlaceholder));
        OnPropertyChanged(nameof(ProxyNoProxyPlaceholder));
        OnPropertyChanged(nameof(CatalogSourcePlaceholder));
        OnPropertyChanged(nameof(ProxyAuthHint));
        OnPropertyChanged(nameof(CurrentVersionText));
    }

    /// <summary>保存配置并把失败暴露给用户：界面已改但没落盘必须可见（规则 §18）。</summary>
    private void SaveSettings()
    {
        if (_settings.Save())
        {
            return;
        }

        _logger.LogWarning("配置保存失败，改动仅存在于本次运行");
        _toast.Show("Toast.SettingsSaveFailed", ToastLevel.Error);
    }

    protected override void DisposeCore()
    {
        if (_registry is IEngineRegistryUpdater updater)
        {
            updater.Changed -= HandleRegistryChanged;
        }
    }
}
