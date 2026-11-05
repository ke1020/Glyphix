using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Glyphix.Ai;
using Glyphix.Ai.PostProcess;
using Glyphix.Core.Configuration;
using Glyphix.Core.Domain;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;
using Glyphix.Desktop.Services.Logging;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.ViewModels;

/// <summary>平台预设：只决定端点与推荐模型，切换后仍可手改。</summary>
public sealed record AiPlatformPreset(string Key, string Name, string BaseUrl, string DefaultModel);

/// <summary>接入列表的一行：只做展示，编辑通过右侧表单写回设置。</summary>
public sealed class AiProviderItemViewModel : ObservableObject
{
    private string _name = string.Empty;
    private string _meta = string.Empty;
    private bool _isActive;
    private string _activeText = string.Empty;

    public AiProviderItemViewModel(string id) => Id = id;

    public string Id { get; }

    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    /// <summary>平台 · 模型（模型为空时显示「未配置模型」）。</summary>
    public string Meta
    {
        get => _meta;
        private set => SetProperty(ref _meta, value);
    }

    public bool IsActive
    {
        get => _isActive;
        private set => SetProperty(ref _isActive, value);
    }

    public string ActiveText
    {
        get => _activeText;
        private set => SetProperty(ref _activeText, value);
    }

    public void Apply(string name, string meta, bool isActive, string activeText)
    {
        Name = name;
        Meta = meta;
        IsActive = isActive;
        ActiveText = activeText;
    }
}

/// <summary>
/// 模型管理页（AI 后处理）：多平台 API 接入的增删改选、独立密钥与连通性测试。
/// 全局开关仍留在设置页；这里只管「用哪个平台/模型」。
/// </summary>
public sealed class AiModelsViewModel : ViewModelBase
{
    private const string CustomPlatform = "custom";

    /// <summary>平台预设：端点都是 OpenAI 兼容格式，差异只在地址与推荐模型。</summary>
    private static readonly (string Key, string NameKey, string BaseUrl, string Model)[] PresetData =
    [
        ("openai", "AiModels.Platform.OpenAI", "https://api.openai.com/v1", "gpt-4o-mini"),
        ("deepseek", "AiModels.Platform.DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat"),
        ("dashscope", "AiModels.Platform.Qwen", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus"),
        ("zhipu", "AiModels.Platform.Zhipu", "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash"),
        ("moonshot", "AiModels.Platform.Moonshot", "https://api.moonshot.cn/v1", "moonshot-v1-8k"),
        ("ollama", "AiModels.Platform.Ollama", "http://localhost:11434/v1", "llama3.1"),
        (CustomPlatform, "AiModels.Platform.Custom", string.Empty, string.Empty)
    ];

    private readonly ISettingsStore _settings;
    private readonly ISecretStore _secretStore;
    private readonly IAiChatClient _aiChat;
    private readonly IToastService _toast;
    private readonly ITaskLogService _log;
    private readonly ILogger<AiModelsViewModel> _logger;

    private AiProviderItemViewModel? _selectedProvider;
    private AiPlatformPreset? _selectedPlatform;

    /// <summary>右侧表单当前回显的是哪条接入：按 Id 判重，避免重建实例后点同一项不回显。</summary>
    private string? _editorProviderId;
    private bool _syncingEditor;
    private string _editorName = string.Empty;
    private string _editorBaseUrl = string.Empty;
    private string _editorModel = string.Empty;
    private string _apiKeyInput = string.Empty;
    private string _keyStatus = string.Empty;
    private string _testStatus = string.Empty;
    private bool _isTesting;
    private string _timeout = "60";
    private int _maxConcurrency = 1;
    private string _confidenceThreshold = "1";

    public AiModelsViewModel(
        ISettingsStore settings,
        ISecretStore secretStore,
        IAiChatClient aiChat,
        IToastService toast,
        ITaskLogService log,
        ILocalizer localizer,
        ILogger<AiModelsViewModel> logger)
        : base(localizer)
    {
        _settings = settings;
        _secretStore = secretStore;
        _aiChat = aiChat;
        _toast = toast;
        _log = log;
        _logger = logger;

        AddProviderCommand = new RelayCommand(AddProvider);
        RemoveProviderCommand = new RelayCommand(RemoveProvider);
        SetActiveProviderCommand = new RelayCommand(SetActiveProvider);
        SaveApiKeyCommand = new AsyncRelayCommand(SaveApiKeyAsync);
        ClearApiKeyCommand = new AsyncRelayCommand(ClearApiKeyAsync);
        TestConnectionCommand = new AsyncRelayCommand(TestConnectionAsync);

        BuildPlatformOptions();
        LoadFromSettings();
    }

    private AppSettings Settings => _settings.Current;

    private AiPostProcessSettings Ai => Settings.AiPostProcess ?? new AiPostProcessSettings();

    public ObservableCollection<AiProviderItemViewModel> Providers { get; } = [];

    public ObservableCollection<AiPlatformPreset> PlatformOptions { get; } = [];

    public IReadOnlyList<int> ConcurrencyOptions { get; } = [1, 2, 3, 4];

    public IRelayCommand AddProviderCommand { get; }

    public IRelayCommand RemoveProviderCommand { get; }

    public IRelayCommand SetActiveProviderCommand { get; }

    public IRelayCommand SaveApiKeyCommand { get; }

    public IRelayCommand ClearApiKeyCommand { get; }

    public IRelayCommand TestConnectionCommand { get; }

    public string Title => L("AiModels.Title");

    public string Description => L("AiModels.Description");

    public string ProvidersTitle => L("AiModels.Providers");

    public string AddProviderLabel => L("AiModels.Add");

    public string RemoveProviderLabel => L("AiModels.Remove");

    public string SetActiveLabel => L("AiModels.SetActive");

    public string ActiveBadgeText => L("AiModels.Active");

    public string EditorTitle => L("AiModels.Editor");

    public string PlatformLabel => L("AiModels.Platform");

    public string NameLabel => L("AiModels.Name");

    public string BaseUrlLabel => L("Settings.Ai.BaseUrl");

    public string ModelLabel => L("Settings.Ai.Model");

    public string ApiKeyLabel => L("Settings.Ai.ApiKey");

    public string ApiKeyPlaceholder => L("Settings.Ai.ApiKey.Placeholder");

    public string SaveKeyLabel => L("Settings.Ai.ApiKey.Save");

    public string ClearKeyLabel => L("Settings.Ai.ApiKey.Clear");

    public string TestLabel => L("Settings.Ai.Test");

    public string RuntimeTitle => L("AiModels.Runtime");

    public string TimeoutLabel => L("Settings.Ai.Timeout");

    public string MaxConcurrencyLabel => L("Settings.Ai.MaxConcurrency");

    public string ConfidenceThresholdLabel => L("Settings.Ai.ConfidenceThreshold");

    public string PrivacyNotice => L("Settings.Ai.Privacy");

    public AiProviderItemViewModel? SelectedProvider
    {
        get => _selectedProvider;
        set
        {
            if (!SetProperty(ref _selectedProvider, value))
            {
                return;
            }

            LoadEditor();
            OnPropertyChanged(nameof(HasSelectedProvider));
            OnPropertyChanged(nameof(CanSetActive));
        }
    }

    public bool HasSelectedProvider => _selectedProvider is not null;

    /// <summary>当前选中的已经是生效接入时，「设为当前」置灰。</summary>
    public bool CanSetActive => _selectedProvider is { IsActive: false };

    public AiPlatformPreset? SelectedPlatform
    {
        get => _selectedPlatform;
        set
        {
            if (!SetProperty(ref _selectedPlatform, value) || _syncingEditor || value is null)
            {
                return;
            }

            ApplyPreset(value);
        }
    }

    public string EditorName
    {
        get => _editorName;
        set
        {
            if (!SetProperty(ref _editorName, value) || _syncingEditor)
            {
                return;
            }

            UpdateSelected(provider => provider with { Name = value });
            RefreshSelectedItem();
        }
    }

    public string EditorBaseUrl
    {
        get => _editorBaseUrl;
        set
        {
            if (!SetProperty(ref _editorBaseUrl, value) || _syncingEditor)
            {
                return;
            }

            UpdateSelected(provider => provider with { BaseUrl = value });
            RefreshSelectedItem();
        }
    }

    public string EditorModel
    {
        get => _editorModel;
        set
        {
            if (!SetProperty(ref _editorModel, value) || _syncingEditor)
            {
                return;
            }

            UpdateSelected(provider => provider with { Model = value });
            RefreshSelectedItem();
        }
    }

    /// <summary>API Key 只写不回显：保存后立即清空输入框，界面只显示状态。</summary>
    public string ApiKeyInput
    {
        get => _apiKeyInput;
        set => SetProperty(ref _apiKeyInput, value);
    }

    public string KeyStatus
    {
        get => _keyStatus;
        private set => SetProperty(ref _keyStatus, value);
    }

    public string TestStatus
    {
        get => _testStatus;
        private set => SetProperty(ref _testStatus, value);
    }

    public bool IsTesting
    {
        get => _isTesting;
        private set => SetProperty(ref _isTesting, value);
    }

    /// <summary>超时秒数（5–600）：文本框输入，非法值不落盘。</summary>
    public string Timeout
    {
        get => _timeout;
        set
        {
            if (!SetProperty(ref _timeout, value))
            {
                return;
            }

            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
            {
                UpdateAi(ai => ai with { TimeoutSeconds = Math.Clamp(seconds, 5, 600) });
            }
        }
    }

    public int MaxConcurrency
    {
        get => _maxConcurrency;
        set
        {
            var clamped = Math.Clamp(value, 1, 4);
            if (!SetProperty(ref _maxConcurrency, clamped))
            {
                return;
            }

            UpdateAi(ai => ai with { MaxConcurrency = clamped });
        }
    }

    /// <summary>只处理置信度不高于该值的块（0–1）：1 表示全部处理。</summary>
    public string ConfidenceThreshold
    {
        get => _confidenceThreshold;
        set
        {
            if (!SetProperty(ref _confidenceThreshold, value))
            {
                return;
            }

            if (double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var threshold)
                || double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out threshold))
            {
                UpdateAi(ai => ai with { ConfidenceThreshold = Math.Clamp(threshold, 0, 1) });
            }
        }
    }

    protected override void OnLanguageChanged()
    {
        BuildPlatformOptions();
        RefreshAllItems();
        OnPropertyChanged(nameof(ActiveBadgeText));
    }

    private void BuildPlatformOptions()
    {
        var previous = _selectedPlatform?.Key;
        PlatformOptions.Clear();
        foreach (var (key, nameKey, baseUrl, model) in PresetData)
        {
            PlatformOptions.Add(new AiPlatformPreset(key, L(nameKey), baseUrl, model));
        }

        _selectedPlatform = PlatformOptions.FirstOrDefault(item =>
                                 string.Equals(item.Key, previous, StringComparison.Ordinal))
                             ?? PlatformOptions[0];
        OnPropertyChanged(nameof(SelectedPlatform));
    }

    private void LoadFromSettings()
    {
        // 配置可能来自旧版本或被手改：先规范化，保证至少有一条接入可选。
        var ai = Ai.Normalize();
        Settings.AiPostProcess = ai;

        _timeout = ai.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        _maxConcurrency = ai.MaxConcurrency;
        _confidenceThreshold = ai.ConfidenceThreshold.ToString(CultureInfo.CurrentCulture);
        OnPropertyChanged(nameof(Timeout));
        OnPropertyChanged(nameof(MaxConcurrency));
        OnPropertyChanged(nameof(ConfidenceThreshold));

        RefreshAllItems();

        var activeId = ai.ActiveProviderId;
        SelectedProvider = Providers.FirstOrDefault(item =>
                               string.Equals(item.Id, activeId, StringComparison.Ordinal))
                           ?? Providers.FirstOrDefault();
    }

    /// <summary>重建接入列表（增删/切换当前项后调用）。</summary>
    private void RefreshAllItems()
    {
        var ai = Ai;
        var selectedId = _selectedProvider?.Id;

        Providers.Clear();
        foreach (var provider in ai.Providers)
        {
            var item = new AiProviderItemViewModel(provider.Id);
            ApplyItem(item, provider, string.Equals(provider.Id, ai.ActiveProviderId, StringComparison.Ordinal));
            Providers.Add(item);
        }

        // 实例全部重建，但「选的是哪条接入」按 Id 延续；表单是否重灌由 LoadEditor 判重。
        SelectedProvider = Providers.FirstOrDefault(item =>
                               selectedId is not null
                               && string.Equals(item.Id, selectedId, StringComparison.Ordinal))
                           ?? Providers.FirstOrDefault();
    }

    private void ApplyItem(AiProviderItemViewModel item, AiProviderSettings provider, bool isActive)
    {
        var platform = PlatformOptions.FirstOrDefault(option =>
                           string.Equals(option.Key, provider.Platform, StringComparison.Ordinal))
                       ?? PlatformOptions[^1];
        var model = string.IsNullOrWhiteSpace(provider.Model) ? L("AiModels.ModelMissing") : provider.Model;
        item.Apply(
            string.IsNullOrWhiteSpace(provider.Name) ? platform.Name : provider.Name,
            $"{platform.Name} · {model}",
            isActive,
            ActiveBadgeText);
    }

    private void RefreshSelectedItem()
    {
        var item = _selectedProvider;
        if (item is null)
        {
            return;
        }

        var provider = Ai.Providers.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, item.Id, StringComparison.Ordinal));
        if (provider is null)
        {
            return;
        }

        ApplyItem(item, provider, string.Equals(provider.Id, Ai.ActiveProviderId, StringComparison.Ordinal));
    }

    private void LoadEditor()
    {
        var provider = SelectedProviderSettings();
        if (provider is null)
        {
            _editorProviderId = null;
            return;
        }

        // 同一接入（按 Id 判定）已经回显过就不再重灌表单：列表重建后点同一项不丢输入。
        if (string.Equals(provider.Id, _editorProviderId, StringComparison.Ordinal))
        {
            return;
        }

        _editorProviderId = provider.Id;
        _syncingEditor = true;
        try
        {
            _editorName = provider.Name;
            _editorBaseUrl = provider.BaseUrl;
            _editorModel = provider.Model;
            _selectedPlatform = PlatformOptions.FirstOrDefault(option =>
                                    string.Equals(option.Key, provider.Platform, StringComparison.Ordinal))
                                ?? PlatformOptions[^1];
            _apiKeyInput = string.Empty;
        }
        finally
        {
            _syncingEditor = false;
        }

        // 换了接入就换了目标端点：上一次的连接测试结论不再适用。
        TestStatus = string.Empty;

        OnPropertyChanged(nameof(EditorName));
        OnPropertyChanged(nameof(EditorBaseUrl));
        OnPropertyChanged(nameof(EditorModel));
        OnPropertyChanged(nameof(SelectedPlatform));
        OnPropertyChanged(nameof(ApiKeyInput));
        OnPropertyChanged(nameof(CanSetActive));

        _ = RefreshKeyStatusAsync();
    }

    private AiProviderSettings? SelectedProviderSettings()
    {
        var id = _selectedProvider?.Id;
        return id is null
            ? null
            : Ai.Providers.FirstOrDefault(provider => string.Equals(provider.Id, id, StringComparison.Ordinal));
    }

    /// <summary>切换平台预设：填入该平台的默认端点与推荐模型，之后仍可手改。</summary>
    private void ApplyPreset(AiPlatformPreset preset)
    {
        if (string.Equals(preset.Key, CustomPlatform, StringComparison.Ordinal))
        {
            UpdateSelected(provider => provider with { Platform = preset.Key });
            RefreshSelectedItem();
            return;
        }

        _syncingEditor = true;
        try
        {
            _editorBaseUrl = preset.BaseUrl;
            _editorModel = preset.DefaultModel;
        }
        finally
        {
            _syncingEditor = false;
        }

        OnPropertyChanged(nameof(EditorBaseUrl));
        OnPropertyChanged(nameof(EditorModel));

        UpdateSelected(provider => provider with
        {
            Platform = preset.Key,
            BaseUrl = preset.BaseUrl,
            Model = preset.DefaultModel,
            Name = string.IsNullOrWhiteSpace(provider.Name) ? preset.Name : provider.Name
        });
        RefreshSelectedItem();
    }

    private void AddProvider()
    {
        var ai = Ai;
        var preset = PlatformOptions.First(option => string.Equals(option.Key, "openai", StringComparison.Ordinal));
        var provider = new AiProviderSettings
        {
            // 稳定 Id：改名不影响密钥键名与「当前接入」的指向
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = F("AiModels.NewProvider", ai.Providers.Count + 1),
            Platform = preset.Key,
            BaseUrl = preset.BaseUrl,
            Model = preset.DefaultModel
        };

        Settings.AiPostProcess = ai with
        {
            Providers = [.. ai.Providers, provider],
            ActiveProviderId = ai.ActiveProviderId ?? provider.Id
        };
        SaveSettings();
        RefreshAllItems();

        SelectedProvider = Providers.FirstOrDefault(item =>
                               string.Equals(item.Id, provider.Id, StringComparison.Ordinal))
                           ?? Providers.FirstOrDefault();
    }

    private void RemoveProvider()
    {
        var provider = SelectedProviderSettings();
        if (provider is null)
        {
            return;
        }

        if (Ai.Providers.Count <= 1)
        {
            _toast.Show("Toast.AiModels.LastProvider", ToastLevel.Warning);
            return;
        }

        var ai = Ai;
        var remaining = ai.Providers
            .Where(candidate => !string.Equals(candidate.Id, provider.Id, StringComparison.Ordinal))
            .ToList();

        Settings.AiPostProcess = ai with
        {
            Providers = remaining,
            ActiveProviderId = string.Equals(ai.ActiveProviderId, provider.Id, StringComparison.Ordinal)
                ? remaining[0].Id
                : ai.ActiveProviderId
        };

        SaveSettings();

        // 被删的正好是当前选中项时，RefreshAllItems 会按 Id 找不到而自动落到第一条并重灌表单。
        RefreshAllItems();

        // 删除后顺手清掉这条接入的密钥，避免凭证库里留孤儿。
        _ = DeleteProviderKeyAsync(provider.Id);
    }

    private void SetActiveProvider()
    {
        var provider = SelectedProviderSettings();
        if (provider is null || string.Equals(Ai.ActiveProviderId, provider.Id, StringComparison.Ordinal))
        {
            return;
        }

        Settings.AiPostProcess = Ai with { ActiveProviderId = provider.Id };
        SaveSettings();
        RefreshAllItems();
        RefreshSelectedItem();
    }

    private void UpdateSelected(Func<AiProviderSettings, AiProviderSettings> update)
    {
        var id = _selectedProvider?.Id;
        if (id is null)
        {
            return;
        }

        var ai = Ai;
        if (ai.Providers.All(provider => !string.Equals(provider.Id, id, StringComparison.Ordinal)))
        {
            return;
        }

        Settings.AiPostProcess = ai with
        {
            Providers = [.. ai.Providers.Select(provider =>
                string.Equals(provider.Id, id, StringComparison.Ordinal) ? update(provider) : provider)]
        };
        SaveSettings();
    }

    private void UpdateAi(Func<AiPostProcessSettings, AiPostProcessSettings> update)
    {
        Settings.AiPostProcess = update(Ai);
        SaveSettings();
    }

    private async Task RefreshKeyStatusAsync()
    {
        var id = _selectedProvider?.Id;
        if (id is null)
        {
            KeyStatus = string.Empty;
            return;
        }

        SecretReadResult result;
        try
        {
            result = await _secretStore
                .ReadAsync(AiProviderSecretKey.For(id), CancellationToken.None)
                .ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "读取 AI 密钥失败");
            KeyStatus = L("Settings.Ai.ApiKey.ReadFailed");
            return;
        }

        KeyStatus = result.Success
            ? L(_secretStore.IsAvailable ? "Settings.Ai.ApiKey.Saved" : "Settings.Ai.ApiKey.SessionOnly")
            : L("Settings.Ai.ApiKey.Missing");
    }

    private async Task SaveApiKeyAsync()
    {
        var id = _selectedProvider?.Id;
        if (id is null)
        {
            return;
        }

        var key = ApiKeyInput.Trim();
        if (key.Length == 0)
        {
            _toast.Show("Toast.AiApiKeyEmpty", ToastLevel.Warning);
            return;
        }

        var result = await _secretStore
            .SaveAsync(AiProviderSecretKey.For(id), key, CancellationToken.None)
            .ConfigureAwait(true);

        if (!result.Success)
        {
            _toast.Show(result.MessageKey ?? "Toast.AiApiKeySaveFailed", ToastLevel.Error);
            return;
        }

        // 只写不回显：保存后清空输入框，界面只显示状态。
        ApiKeyInput = string.Empty;
        await RefreshKeyStatusAsync().ConfigureAwait(true);
        _toast.Show("Toast.AiApiKeySaved", ToastLevel.Success);
    }

    private async Task ClearApiKeyAsync()
    {
        var id = _selectedProvider?.Id;
        if (id is null)
        {
            return;
        }

        await DeleteProviderKeyAsync(id).ConfigureAwait(true);
        ApiKeyInput = string.Empty;
        TestStatus = string.Empty;
        await RefreshKeyStatusAsync().ConfigureAwait(true);
        _toast.Show("Toast.AiApiKeyCleared", ToastLevel.Info);
    }

    private async Task DeleteProviderKeyAsync(string providerId)
    {
        try
        {
            await _secretStore
                .DeleteAsync(AiProviderSecretKey.For(providerId), CancellationToken.None)
                .ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
        {
            // 清不掉也不影响移除接入本身：只在日志里留痕。
            _logger.LogWarning(ex, "清理 AI 密钥失败");
        }
    }

    /// <summary>测试连接：用当前表单的端点/模型发一次最小请求；失败只展示分类文案，不展示响应正文。</summary>
    private async Task TestConnectionAsync()
    {
        if (IsTesting)
        {
            return;
        }

        var provider = SelectedProviderSettings();
        if (provider is null)
        {
            return;
        }

        IsTesting = true;
        TestStatus = L("Settings.Ai.Test.Running");

        try
        {
            var key = ApiKeyInput.Trim();
            if (key.Length == 0)
            {
                var stored = await _secretStore
                    .ReadAsync(AiProviderSecretKey.For(provider.Id), CancellationToken.None)
                    .ConfigureAwait(true);
                key = stored.Success ? stored.Secret ?? string.Empty : string.Empty;
            }

            if (key.Length == 0)
            {
                TestStatus = L("AiPostProcess.Error.NotConfigured");
                return;
            }

            await _aiChat.CompleteAsync(
                key,
                new AiChatRequest
                {
                    BaseUrl = provider.BaseUrl,
                    Model = provider.Model,
                    SystemPrompt = "You are a connectivity probe. Reply with OK only.",
                    UserContent = "OK",
                    // 连接测试要快速给出结论，不跟随长超时。
                    TimeoutSeconds = Math.Clamp(Ai.TimeoutSeconds, 5, 15),
                    RetryDelay = TimeSpan.Zero
                },
                CancellationToken.None).ConfigureAwait(true);

            TestStatus = L("Settings.Ai.Test.Success");
            _log.Write(TaskLogLevel.Info, "Log.Settings.AiTestSucceeded");
        }
        catch (OperationCanceledException)
        {
            TestStatus = L("AiPostProcess.Error.Timeout");
        }
        catch (AiPostProcessException ex)
        {
            TestStatus = L(ex.MessageKey);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            // 只记异常类型，不记响应正文（规范 §9）。
            _logger.LogWarning("AI 连接测试失败：{Type}", ex.GetType().Name);
            TestStatus = L("AiPostProcess.Error.Network");
        }
        finally
        {
            IsTesting = false;
        }
    }

    private void SaveSettings()
    {
        if (!_settings.Save())
        {
            _toast.Show("Toast.SettingsSaveFailed", ToastLevel.Error);
        }
    }
}
