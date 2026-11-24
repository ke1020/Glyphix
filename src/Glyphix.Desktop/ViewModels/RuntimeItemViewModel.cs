using CommunityToolkit.Mvvm.Input;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;
using Glyphix.Platform;

namespace Glyphix.Desktop.ViewModels;

/// <summary>
/// 共享运行时行（如 llama.cpp）：来自 <c>runtimes.json</c>，独立于模型单独安装维护。
/// 安装前只露出一个版本下拉（选后端 → 安装，先不显示运行时名称）；
/// 装好后显示实际安装的版本/后端，下拉收起，换成导出、卸载等操作。
/// 同一 RID 只装一份，各变体解到同一个目录。
/// </summary>
public sealed class RuntimeItemViewModel : ViewModelBase
{
    private readonly IRuntimeInstallService _install;
    private readonly INativeDependencyProbe _capabilities;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IToastService _toast;
    private readonly ITaskLogService _log;
    private readonly IUiDispatcher _dispatcher;
    private readonly string _rid;
    private readonly IReadOnlyList<string> _engineNameKeys;
    private readonly bool _installAllowed;

    private ModelInstallState _state = ModelInstallState.NotInstalled;
    private double _progress;
    private bool _isBusy;
    private bool _isExporting;
    private CancellationTokenSource? _cts;
    private readonly IReadOnlyList<RuntimeVariantOption> _allVariants;
    private IReadOnlyList<RuntimeVariantOption> _variants;
    private RuntimeVariantOption? _selectedVariant;
    private string? _installedVersion;
    private string? _installedBackend;
    private NativeCapabilities? _probed;

    public RuntimeItemViewModel(
        RuntimeComponentDescriptor descriptor,
        string rid,
        IReadOnlyList<string> engineNameKeys,
        IRuntimeInstallService install,
        INativeDependencyProbe capabilities,
        IDialogService dialogs,
        IShellService shell,
        IToastService toast,
        ITaskLogService log,
        IUiDispatcher dispatcher,
        ILocalizer localizer,
        bool installAllowed = true)
        : base(localizer)
    {
        Descriptor = descriptor;
        _rid = rid;
        _engineNameKeys = engineNameKeys;
        _installAllowed = installAllowed;
        _install = install;
        _capabilities = capabilities;
        _dialogs = dialogs;
        _shell = shell;
        _toast = toast;
        _log = log;
        _dispatcher = dispatcher;

        // 安装前的下拉选项：同一 RID 的所有后端变体；探测到驱动后再收敛（见 ApplyVariantFilter）。
        _allVariants = [.. descriptor.PackagesForRid(rid).Select(package => new RuntimeVariantOption(package))];
        _variants = _allVariants;
        _selectedVariant = _variants.FirstOrDefault();

        InstallCommand = new AsyncRelayCommand(InstallAsync);
        UninstallCommand = new AsyncRelayCommand(UninstallAsync);
        ExportCommand = new AsyncRelayCommand(ExportAsync);
        CancelCommand = new RelayCommand(Cancel);
    }

    public RuntimeComponentDescriptor Descriptor { get; }

    public string RuntimeId => Descriptor.Id;

    /// <summary>
    /// 已安装时显示的身份：<c>{kind} · {版本} · {后端}</c>，版本取本地 <c>runtime.json</c>
    /// （导入的包可能是别的构建号）。未安装时由界面隐藏。
    /// </summary>
    public string Name
    {
        get
        {
            var version = _installedVersion ?? Descriptor.Version;
            return string.IsNullOrWhiteSpace(_installedBackend)
                ? F("Engine.Runtime.Name", Descriptor.Kind, version)
                : F("Engine.Runtime.NameWithBackend", Descriptor.Kind, version,
                    UiFormat.BackendLabel(_installedBackend));
        }
    }

    /// <summary>安装后显示名称/版本；安装前不要露运行时字样。</summary>
    public bool ShowIdentity => IsInstalled;

    /// <summary>未安装且不在安装过程中时露出下拉：先选版本，再点安装。</summary>
    public bool ShowSelector => !IsInstalled && !IsBusy;

    public string SelectPlaceholder => L("Engine.Runtime.SelectVariant");

    /// <summary>安装前可选的后端变体（已按本机驱动过滤）。</summary>
    public IReadOnlyList<RuntimeVariantOption> Variants => _variants;

    /// <summary>下拉选中的变体：安装按它取包。</summary>
    public RuntimeVariantOption? SelectedVariant
    {
        get => _selectedVariant;
        set
        {
            if (SetProperty(ref _selectedVariant, value))
            {
                OnPropertyChanged(nameof(InstallLabel));
                OnPropertyChanged(nameof(CanInstall));
            }
        }
    }

    /// <summary>当前平台是否有可安装的包。</summary>
    public bool IsSupported => _variants.Count > 0;

    /// <summary>状态标签：安装前不显示「未安装」，只留下拉 + 安装按钮。</summary>
    public bool ShowStatusChip => IsInstalled || IsBusy || IsFailed;

    /// <summary>引用该运行时的引擎（安装一次，全部生效）。</summary>
    public string UsedByText => F("Engine.Runtime.UsedBy", string.Join(", ", _engineNameKeys.Select(L)));

    public IAsyncRelayCommand InstallCommand { get; }

    public IAsyncRelayCommand UninstallCommand { get; }

    /// <summary>把已安装的运行时导出成可分发 zip（同平台之间分享，包内记录 rid）。</summary>
    public IAsyncRelayCommand ExportCommand { get; }

    public IRelayCommand CancelCommand { get; }

    /// <summary>状态落定（已安装/未安装/失败）后触发：引用该运行时的引擎卡片要同步标签颜色。</summary>
    public event EventHandler? StateChanged;

    public ModelInstallState State
    {
        get => _state;
        private set
        {
            if (!SetProperty(ref _state, value))
            {
                return;
            }

            NotifyStateDependents();

            // 下载中途的状态变化不通知，避免引擎卡片反复查磁盘。
            if (value is not (ModelInstallState.Downloading
                or ModelInstallState.Verifying
                or ModelInstallState.Installing
                or ModelInstallState.Uninstalling))
            {
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public double Progress
    {
        get => _progress;
        private set
        {
            if (SetProperty(ref _progress, value))
            {
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(ShowProgress));
            }
        }
    }

    public string ProgressText => UiFormat.Percent(Progress);

    /// <summary>导出进行中：状态列显示“正在导出”，与安装/导入区分。</summary>
    public bool IsExporting
    {
        get => _isExporting;
        private set
        {
            if (SetProperty(ref _isExporting, value))
            {
                OnPropertyChanged(nameof(StateText));
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                NotifyStateDependents();
            }
        }
    }

    public bool IsInstalled => State == ModelInstallState.Installed;

    public bool IsFailed => State == ModelInstallState.Failed;

    /// <summary>未安装或上次安装失败：状态标签用危险色，提示需要处理。</summary>
    public bool IsMissing => State is ModelInstallState.NotInstalled or ModelInstallState.Failed;

    /// <summary>导入也要显示进度：不受 hideInstall 影响。</summary>
    public bool ShowProgress => IsBusy && Progress > 0 && Progress < 1;

    public string StateText => IsExporting ? L("Model.State.Exporting") : State switch
    {
        ModelInstallState.Installed => L("Engine.Runtime.State.Installed"),
        ModelInstallState.Downloading => L("Engine.Status.Downloading"),
        ModelInstallState.Verifying => L("Engine.Status.Verifying"),
        ModelInstallState.Installing => L("Engine.Status.Installing"),
        ModelInstallState.Uninstalling => L("Engine.Status.Uninstalling"),
        ModelInstallState.Failed => L("Engine.Status.Failed"),
        ModelInstallState.Unsupported => L("Engine.Runtime.State.Unsupported"),
        _ => L("Engine.Runtime.State.Missing")
    };

    /// <summary>全局配置隐藏安装时，运行时不再提供下载入口。</summary>
    public bool CanInstall => _installAllowed && !IsBusy && IsSupported &&
        State is ModelInstallState.NotInstalled or ModelInstallState.Failed or ModelInstallState.Unsupported;

    public bool CanUninstall => !IsBusy && IsInstalled;

    /// <summary>只有已安装的运行时能导出（导入/导出不受 hideInstall 限制）。</summary>
    public bool CanExport => !IsBusy && IsInstalled;

    public bool CanCancel => IsBusy;

    public string InstallLabel => State switch
    {
        ModelInstallState.Installed => L("Engine.Runtime.Reinstall"),
        ModelInstallState.Failed => L("Model.Action.Retry"),
        _ => L("Engine.Runtime.Install")
    };

    public string UninstallLabel => L("Engine.Runtime.Uninstall");

    public string ExportLabel => L("Engine.Runtime.Export");

    /// <summary>导出提示：包按平台区分，只能给同平台使用。</summary>
    public string ExportTooltip => L("Engine.Runtime.Export.Tooltip");

    public string CancelDownloadLabel => L("Model.Action.CancelDownload");

    public async Task RefreshStateAsync(CancellationToken token)
    {
        try
        {
            var capabilities = await ProbeAsync(token).ConfigureAwait(true);

            // 行级状态：同一 RID 的目录里有内容就算已安装（具体装的是哪个后端见 runtime.json）。
            var state = await _install.GetStateAsync(RuntimeId, token).ConfigureAwait(true);
            var installed = await _install.GetInstalledAsync(RuntimeId, token).ConfigureAwait(true);
            _dispatcher.Post(() =>
            {
                ApplyInstalled(installed);
                ApplyVariantFilter(capabilities);
                State = state;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(TaskLogLevel.Warning, "Log.Runtime.StateFailed", RuntimeId);
        }
    }

    /// <summary>本机能力探测（只做一次，进程内缓存）；探测失败返回 null，此时不做过滤。</summary>
    private async Task<NativeCapabilities?> ProbeAsync(CancellationToken token)
    {
        if (_probed is not null)
        {
            return _probed;
        }

        try
        {
            _probed = await _capabilities.ProbeAsync(token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _log.Write(TaskLogLevel.Warning, "Log.Runtime.StateFailed", RuntimeId);
        }

        return _probed;
    }

    /// <summary>
    /// 下拉只保留本机装得上的后端（CPU 恒保留；已装的后端即使驱动没了也保留，便于查看/卸载）。
    /// 探测未完成或判断不了的族一律保持可见。
    /// </summary>
    private void ApplyVariantFilter(NativeCapabilities? capabilities)
    {
        if (capabilities is null || _allVariants.Count <= 1)
        {
            return;
        }

        var visible = _allVariants
            .Where(variant => RuntimeBackendFilter.IsSupported(variant.Backend, capabilities)
                              || string.Equals(variant.Backend, _installedBackend, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (visible.Length == 0)
        {
            visible = [_allVariants[0]];
        }

        if (visible.Length == _variants.Count && visible.SequenceEqual(_variants))
        {
            return;
        }

        var previous = _selectedVariant?.Backend;
        _variants = visible;

        OnPropertyChanged(nameof(Variants));
        OnPropertyChanged(nameof(IsSupported));
        OnPropertyChanged(nameof(CanInstall));

        var next = _variants.FirstOrDefault(variant =>
                       string.Equals(variant.Backend, previous, StringComparison.OrdinalIgnoreCase))
                   ?? _variants[0];
        if (!ReferenceEquals(next, _selectedVariant))
        {
            _selectedVariant = next;
            OnPropertyChanged(nameof(SelectedVariant));
        }
    }

    /// <summary>记录本地实际安装的版本/后端：名称显示以它为准，而不是清单里的版本。</summary>
    private void ApplyInstalled(RuntimeInstallInfo? installed)
    {
        _installedVersion = string.IsNullOrWhiteSpace(installed?.Version)
            ? null
            : installed!.Version;
        _installedBackend = string.IsNullOrWhiteSpace(installed?.Backend)
            ? null
            : installed!.Backend;

        // 已装的是哪个后端，下拉就默认选中它（安装前/重装时语义一致）。
        if (_installedBackend is { Length: > 0 })
        {
            var match = _variants.FirstOrDefault(variant =>
                string.Equals(variant.Backend, _installedBackend, StringComparison.OrdinalIgnoreCase));
            if (match is not null && !ReferenceEquals(match, _selectedVariant))
            {
                _selectedVariant = match;
                OnPropertyChanged(nameof(SelectedVariant));
            }
        }

        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(InstallLabel));
    }

    private async Task InstallAsync()
    {
        if (!_installAllowed || IsBusy)
        {
            return;
        }

        IsBusy = true;
        State = ModelInstallState.Downloading;
        Progress = 0;
        _cts = new CancellationTokenSource();

        var progress = new Progress<ModelInstallProgress>(value =>
        {
            State = value.State;
            Progress = value.Progress;
        });

        try
        {
            await _install.InstallAsync(RuntimeId, SelectedVariant?.Backend, progress, _cts.Token)
                .ConfigureAwait(true);
            State = ModelInstallState.Installed;
            _toast.Show("Toast.InstallSucceeded", ToastLevel.Success, Name);
            _log.Write(TaskLogLevel.Success, "Log.Runtime.Installed", Name);
        }
        catch (OperationCanceledException)
        {
            State = ModelInstallState.NotInstalled;
            Progress = 0;
            _toast.Show("Toast.InstallCanceled", ToastLevel.Warning, Name);
            _log.Write(TaskLogLevel.Warning, "Log.Runtime.InstallCanceled", Name);
        }
        catch (ModelInstallException ex)
        {
            State = ModelInstallState.Failed;
            _toast.Show(ex.MessageKey, ToastLevel.Error);
            _log.Write(TaskLogLevel.Error, "Log.Runtime.InstallFailed", Name, L(ex.MessageKey));
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            IsBusy = false;
            await RefreshStateAsync(CancellationToken.None).ConfigureAwait(true);
        }
    }

    private async Task UninstallAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        State = ModelInstallState.Uninstalling;

        try
        {
            await _install.UninstallAsync(RuntimeId, CancellationToken.None).ConfigureAwait(true);
            State = ModelInstallState.NotInstalled;
            _toast.Show("Toast.UninstallSucceeded", ToastLevel.Success, Name);
            _log.Write(TaskLogLevel.Success, "Log.Runtime.Uninstalled", Name);
        }
        catch (ModelInstallException ex)
        {
            State = ModelInstallState.Failed;
            _toast.Show(ex.MessageKey, ToastLevel.Error);
            _log.Write(TaskLogLevel.Error, "Log.Runtime.InstallFailed", Name, L(ex.MessageKey));
        }
        finally
        {
            IsBusy = false;
            await RefreshStateAsync(CancellationToken.None).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// 导出为可分发 zip：只读已安装目录，不触发下载；打包期间沿用进度条并显示“正在导出”。
    /// 运行时包按平台区分，文件名带 rid，导入端会按自己平台的 rid 校验。
    /// </summary>
    private async Task ExportAsync()
    {
        if (IsBusy || !IsInstalled)
        {
            return;
        }

        var suggested =
            $"{RuntimeId}-{_installedBackend ?? "runtime"}-{_installedVersion ?? Descriptor.Version}-{_rid}.zip";
        var destination = await _dialogs
            .PickSaveFileAsync(suggested, ".zip", L("Package.FileType.Runtime"), CancellationToken.None)
            .ConfigureAwait(true);

        if (string.IsNullOrWhiteSpace(destination))
        {
            return;
        }

        var snapshot = State;
        IsBusy = true;
        IsExporting = true;
        Progress = 0;

        var progress = new Progress<ModelInstallProgress>(value => Progress = value.Progress);

        try
        {
            _log.Write(TaskLogLevel.Info, "Log.Runtime.ExportStarted", Name);
            var result = await _install
                .ExportAsync(RuntimeId, destination, progress, CancellationToken.None)
                .ConfigureAwait(true);

            if (!result.Success)
            {
                var key = result.ErrorMessageKey ?? "Runtime.Error.ExportFailed";
                _toast.Show(key, ToastLevel.Error);
                _log.Write(TaskLogLevel.Error, "Log.Runtime.ExportFailed", Name, L(key));
                return;
            }

            _toast.Show("Toast.RuntimeExported", ToastLevel.Success, Path.GetFileName(destination));
            _log.Write(TaskLogLevel.Success, "Log.Runtime.Exported", Name, destination);
            await _shell.RevealInFileManagerAsync(destination).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            _log.Write(TaskLogLevel.Warning, "Log.Runtime.ExportFailed", Name, "canceled");
        }
        finally
        {
            IsExporting = false;
            Progress = 0;
            IsBusy = false;
            State = snapshot;
            await RefreshStateAsync(CancellationToken.None).ConfigureAwait(true);
        }
    }

    private void Cancel() => _cts?.Cancel();

    private void NotifyStateDependents()
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(IsMissing));
        OnPropertyChanged(nameof(ShowIdentity));
        OnPropertyChanged(nameof(ShowSelector));
        OnPropertyChanged(nameof(ShowStatusChip));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(ShowProgress));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(CanUninstall));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(InstallLabel));
        OnPropertyChanged(nameof(UninstallLabel));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(ExportLabel));
        OnPropertyChanged(nameof(ExportTooltip));
    }

    protected override void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(SelectPlaceholder));
        OnPropertyChanged(nameof(UsedByText));
        OnPropertyChanged(nameof(InstallLabel));
        NotifyStateDependents();
    }

    protected override void DisposeCore()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}

/// <summary>
/// 安装前的版本下拉项：清单里同一 RID 的一个包（cpu / cuda-12.4 / vulkan …）。
/// 展示名由后端标识推导（<see cref="UiFormat.BackendLabel"/>），体积含 CUDA 运行库等附属包。
/// </summary>
public sealed class RuntimeVariantOption
{
    public RuntimeVariantOption(EngineRuntimePackage package)
    {
        Package = package;
    }

    public EngineRuntimePackage Package { get; }

    public string Backend => Package.Backend;

    public string Label => UiFormat.BackendLabel(Package.Backend);

    public string SizeText => UiFormat.Bytes(Package.TotalSize);

    public override string ToString() => Label;
}
