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

/// <summary>设置页：语言/主题/默认引擎/代理/存储/更新，全部即时生效并落盘。</summary>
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
    private readonly ILogger<SettingsViewModel> _logger;

    private AppSettings Settings => _settings.Current;

    private LanguageOption? _selectedLanguageOption;
    private ThemeOption? _selectedThemeOption;
    private EngineOption? _selectedDefaultEngine;
    private LanguageOption? _selectedDefaultLanguage;
    private int _maxConcurrency = 1;
    private bool _proxyEnabled;
    private string _proxyHost = string.Empty;
    private string _proxyPort = string.Empty;
    private string _proxyNoProxy = string.Empty;
    private string _proxyError = string.Empty;
    private string _proxyStatus = string.Empty;
    private FormatOption? _selectedExportFormat;
    private bool _checkUpdatesOnStartup = true;
    private bool _debugMode;
    private string _updateStatus = string.Empty;
    private string? _updateDownloadUrl;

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
        _logger = logger;

        OpenModelDirectoryCommand = new AsyncRelayCommand(() => OpenFolderAsync(_paths.ModelDirectory));
        OpenLogDirectoryCommand = new AsyncRelayCommand(() => OpenFolderAsync(_paths.LogDirectory));
        OpenRuntimeDirectoryCommand = new AsyncRelayCommand(OpenRuntimeDirectoryAsync);
        CheckUpdateCommand = new AsyncRelayCommand(() => CheckUpdateAsync(force: true));
        OpenDownloadCommand = new AsyncRelayCommand(OpenDownloadAsync);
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

    /// <summary>打开共享运行时根目录（<c>{Data}/tools</c>，下面按 <c>{kind}/{rid}</c> 分）。</summary>
    public IAsyncRelayCommand OpenRuntimeDirectoryCommand { get; }

    public IAsyncRelayCommand CheckUpdateCommand { get; }

    /// <summary>打开清单里给出的新版本下载地址；没有地址时按钮不显示。</summary>
    public IAsyncRelayCommand OpenDownloadCommand { get; }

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

    public string ProxyEnabledLabel => L("Settings.Proxy.Enabled");

    public string ProxyHostLabel => L("Settings.Proxy.Host");

    public string ProxyPortLabel => L("Settings.Proxy.Port");

    public string ProxyNoProxyLabel => L("Settings.Proxy.NoProxy");

    public string ProxyNotice => L("Settings.Proxy.Notice");

    public string ModelDirectoryLabel => L("Settings.Storage.ModelDirectory");

    public string LogDirectoryLabel => L("Settings.Storage.LogDirectory");

    public string ExportFormatLabel => L("Settings.Storage.DefaultExportFormat");

    public string CheckUpdatesLabel => L("Settings.Update.CheckOnStartup");

    public string CurrentVersionLabel => L("Settings.Update.CurrentVersion");

    public string OpenLabel => L("Settings.Storage.Open");

    public string ResetProxyLabel => L("Settings.Proxy.Reset");

    public string CheckNowLabel => L("Settings.Update.CheckNow");

    public string DownloadUpdateLabel => L("Settings.Update.Download");

    public string ProxyHostPlaceholder => L("Settings.Proxy.HostPlaceholder");

    public string ProxyPortPlaceholder => L("Settings.Proxy.PortPlaceholder");

    public string ProxyNoProxyPlaceholder => L("Settings.Proxy.NoProxyPlaceholder");

    public string CurrentVersionText => AppInfo.Version;

    public string ModelDirectory => _paths.ModelDirectory;

    public string LogDirectory => _paths.LogDirectory;

    public string RuntimeDirectoryLabel => L("Settings.Storage.RuntimeDirectory");

    /// <summary>共享运行时根目录：<c>{Data}/tools/{kind}/{rid}</c>。</summary>
    public string RuntimeDirectory => Path.Combine(_paths.DataDirectory, "tools");

    public LanguageOption? SelectedLanguageOption
    {
        get => _selectedLanguageOption;
        set
        {
            if (value is null)
            {
                // 下拉项集合被重置时 ComboBox 会写回 null：把原选中项推回去，避免下拉框显示空白。
                if (_selectedLanguageOption is { } current && LanguageOptions.Contains(current))
                {
                    OnPropertyChanged(nameof(SelectedLanguageOption));
                }

                return;
            }

            if (!SetProperty(ref _selectedLanguageOption, value))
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

    /// <summary>代理开关：关闭即直连；打开后使用下面的地址与端口（只支持手动 HTTP 代理）。</summary>
    public bool ProxyEnabled
    {
        get => _proxyEnabled;
        set
        {
            if (!SetProperty(ref _proxyEnabled, value))
            {
                return;
            }

            Settings.Proxy = Settings.Proxy with { Enabled = value };
            SaveProxy();
            OnPropertyChanged(nameof(ProxyFieldsEnabled));
            _ = RefreshProxyStatusAsync();
        }
    }

    /// <summary>开关关闭时地址/端口置灰，但已填的值保留，方便再次打开。</summary>
    public bool ProxyFieldsEnabled => _proxyEnabled;

    public string ProxyHost
    {
        get => _proxyHost;
        set
        {
            if (SetProperty(ref _proxyHost, value))
            {
                Settings.Proxy = Settings.Proxy with { Host = value };
                SaveProxy();
                _ = RefreshProxyStatusAsync();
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
            _ = RefreshProxyStatusAsync();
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
        private set
        {
            if (SetProperty(ref _updateStatus, value))
            {
                OnPropertyChanged(nameof(HasUpdateStatus));
            }
        }
    }

    public bool HasUpdateStatus => _updateStatus.Length > 0;

    /// <summary>清单里的新版本下载地址；检查失败或已是最新时为空。</summary>
    public string? UpdateDownloadUrl
    {
        get => _updateDownloadUrl;
        private set
        {
            if (SetProperty(ref _updateDownloadUrl, value))
            {
                OnPropertyChanged(nameof(HasUpdateDownload));
            }
        }
    }

    public bool HasUpdateDownload => !string.IsNullOrEmpty(_updateDownloadUrl);

    public async Task InitializeAsync(CancellationToken token)
    {
        var systemTheme = await _themeService.GetSystemThemeAsync(token).ConfigureAwait(true);
        _log.Write(TaskLogLevel.Info, "Log.Settings.ThemeProbed", systemTheme.ToString());

        await RefreshProxyStatusAsync().ConfigureAwait(true);

        if (Settings.CheckUpdatesOnStartup)
        {
            // 后台静默检查：清单不可达（未部署 / 断网）不能拖慢启动与「就绪」日志。
            _ = CheckUpdateAsync(force: false);
        }
    }

    private void BuildOptions()
    {
        // 语言项原地更新文案：清空重填会在切换语言时把 ComboBox 的选中项清成空白。
        LanguageOptionList.Sync(
            LanguageOptions,
            LanguageRegistry.Supported
                .Select(language => (language.Code, L(language.DisplayNameKey)))
                .ToList());

        ThemeOptions.Clear();
        ThemeOptions.Add(new ThemeOption("System", L("Settings.Theme.System")));
        ThemeOptions.Add(new ThemeOption("Light", L("Settings.Theme.Light")));
        ThemeOptions.Add(new ThemeOption("Dark", L("Settings.Theme.Dark")));

        // 同上：识别语言下拉同样是原地更新，避免选中项在切语言后显示空白。
        LanguageOptionList.Sync(
            DefaultLanguageOptions,
            new[] { "auto", "zh-CN", "en-US", "ja-JP" }
                .Select(code => (code, code == "auto" ? L("Batch.Language.Auto") : LanguageNames.Display(code, Localizer)))
                .ToList());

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
        _proxyEnabled = Settings.Proxy.Enabled;
        _proxyHost = Settings.Proxy.Host ?? string.Empty;
        _proxyPort = Settings.Proxy.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _proxyNoProxy = Settings.Proxy.NoProxy ?? string.Empty;
        _selectedExportFormat = ExportFormats.FirstOrDefault(option =>
            string.Equals(option.Code, Settings.LastExportFormat, StringComparison.OrdinalIgnoreCase)) ?? ExportFormats[0];
        _checkUpdatesOnStartup = Settings.CheckUpdatesOnStartup;
        _debugMode = Settings.DebugMode;

        OnPropertyChanged(nameof(SelectedLanguageOption));
        OnPropertyChanged(nameof(SelectedThemeOption));
        OnPropertyChanged(nameof(SelectedDefaultLanguage));
        OnPropertyChanged(nameof(MaxConcurrency));
        OnPropertyChanged(nameof(ProxyEnabled));
        OnPropertyChanged(nameof(ProxyFieldsEnabled));
        OnPropertyChanged(nameof(ProxyHost));
        OnPropertyChanged(nameof(ProxyPort));
        OnPropertyChanged(nameof(ProxyNoProxy));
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
                .ResolveAsync(Settings.Proxy, CancellationToken.None)
                .ConfigureAwait(true);

            ProxyStatus = resolution.Enabled
                ? F("Settings.Proxy.Status.Enabled", $"{Settings.Proxy.Host?.Trim()}:{Settings.Proxy.Port}")
                : L("Settings.Proxy.Status.Disabled");
        }
        catch (Exception ex) when (ex is InvalidOperationException or UriFormatException)
        {
            _logger.LogWarning(ex, "解析代理状态失败");
            ProxyStatus = L("Settings.Proxy.Status.Disabled");
        }
    }

    private async Task CheckUpdateAsync(bool force)
    {
        try
        {
            var result = await _update.CheckAsync(force, CancellationToken.None).ConfigureAwait(true);

            // 静默检查失败（未部署、断网、清单损坏）只记日志，不在启动时弹「检查失败」。
            if (!force && result.MessageKey is { Length: > 0 })
            {
                _logger.LogInformation("静默更新检查未完成：{Key}", result.MessageKey);
                return;
            }

            // 只有「确实有新版本」才暴露下载入口：失败/已是最新时旧地址必须清掉。
            var isAvailable = result.IsNewer && result.LatestVersion is { Length: > 0 };
            UpdateDownloadUrl = isAvailable ? result.DownloadUrl : null;
            UpdateStatus = isAvailable
                ? F("Settings.Update.Available", result.LatestVersion!)
                : result.MessageKey is { Length: > 0 }
                    ? L(result.MessageKey)
                    : L("Settings.Update.UpToDate");

            _log.Write(TaskLogLevel.Info, "Log.Update.Checked", UpdateStatus);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            _logger.LogWarning(ex, "检查更新失败");
            if (!force)
            {
                return;
            }

            UpdateStatus = L("Settings.Update.Failed");
            UpdateDownloadUrl = null;
        }
    }

    private async Task OpenDownloadAsync()
    {
        if (UpdateDownloadUrl is not { Length: > 0 } url)
        {
            return;
        }

        if (!await _shell.OpenUrlAsync(url).ConfigureAwait(true))
        {
            _toast.Show("Toast.OpenLinkFailed", ToastLevel.Error);
        }
    }

    private async Task OpenFolderAsync(string path)
    {
        if (!await _shell.OpenFolderAsync(path).ConfigureAwait(true))
        {
            _toast.Show("Toast.OpenFolderFailed", ToastLevel.Error);
        }
    }

    /// <summary>
    /// 打开运行时目录：从未装过运行时的话目录可能还不存在，先建出来再打开，
    /// 用户才能看到 <c>tools/{kind}/{rid}</c> 的实际布局（也是导入/手工摆放运行时的落点）。
    /// </summary>
    private async Task OpenRuntimeDirectoryAsync()
    {
        var path = RuntimeDirectory;
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "创建运行时目录失败：{Path}", path);
        }

        await OpenFolderAsync(path).ConfigureAwait(true);
    }

    private void HandleRegistryChanged(object? sender, EventArgs e) => RebuildEngineOptions();

    protected override void OnLanguageChanged()
    {
        BuildOptions();
        LoadFromSettings();
        _ = RefreshProxyStatusAsync();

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
        OnPropertyChanged(nameof(ProxyEnabledLabel));
        OnPropertyChanged(nameof(ProxyHostLabel));
        OnPropertyChanged(nameof(ProxyPortLabel));
        OnPropertyChanged(nameof(ProxyNoProxyLabel));
        OnPropertyChanged(nameof(ProxyNotice));
        OnPropertyChanged(nameof(ModelDirectoryLabel));
        OnPropertyChanged(nameof(LogDirectoryLabel));
        OnPropertyChanged(nameof(ExportFormatLabel));
        OnPropertyChanged(nameof(CheckUpdatesLabel));
        OnPropertyChanged(nameof(CurrentVersionLabel));
        OnPropertyChanged(nameof(OpenLabel));
        OnPropertyChanged(nameof(ResetProxyLabel));
        OnPropertyChanged(nameof(CheckNowLabel));
        OnPropertyChanged(nameof(DebugModeLabel));
        OnPropertyChanged(nameof(DebugModeHint));
        OnPropertyChanged(nameof(DebugModeNotice));
        OnPropertyChanged(nameof(ProxyHostPlaceholder));
        OnPropertyChanged(nameof(ProxyPortPlaceholder));
        OnPropertyChanged(nameof(ProxyNoProxyPlaceholder));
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
