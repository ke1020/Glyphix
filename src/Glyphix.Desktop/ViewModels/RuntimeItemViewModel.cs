using CommunityToolkit.Mvvm.Input;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;

namespace Glyphix.Desktop.ViewModels;

/// <summary>
/// 共享运行时行（如 llama.cpp）：来自 <c>runtimes.json</c>，独立于模型单独安装维护；
/// 引擎只通过 <c>runtimeId</c> 引用它，因此同一运行时只装一份、升级一次。
/// </summary>
public sealed class RuntimeItemViewModel : ViewModelBase
{
    private readonly IRuntimeInstallService _install;
    private readonly IToastService _toast;
    private readonly ITaskLogService _log;
    private readonly IUiDispatcher _dispatcher;
    private readonly string _rid;
    private readonly IReadOnlyList<string> _engineNameKeys;
    private readonly bool _installAllowed;

    private ModelInstallState _state = ModelInstallState.NotInstalled;
    private double _progress;
    private bool _isBusy;
    private CancellationTokenSource? _cts;

    public RuntimeItemViewModel(
        RuntimeComponentDescriptor descriptor,
        string rid,
        IReadOnlyList<string> engineNameKeys,
        IRuntimeInstallService install,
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
        _toast = toast;
        _log = log;
        _dispatcher = dispatcher;

        InstallCommand = new AsyncRelayCommand(InstallAsync);
        UninstallCommand = new AsyncRelayCommand(UninstallAsync);
        CancelCommand = new RelayCommand(Cancel);
    }

    public RuntimeComponentDescriptor Descriptor { get; }

    public string RuntimeId => Descriptor.Id;

    /// <summary>展示名：<c>{kind} · {version}</c>，如 <c>llama.cpp · b11960</c>。</summary>
    public string Name => F("Engine.Runtime.Name", Descriptor.Kind, Descriptor.Version);

    /// <summary>当前平台是否有对应的运行时包。</summary>
    public bool IsSupported => Descriptor.ForRid(_rid) is not null;

    /// <summary>当前平台包的下载大小（无包时显示占位符）。</summary>
    public string SizeText => Descriptor.ForRid(_rid) is { } package ? UiFormat.Bytes(package.Size) : "—";

    /// <summary>引用该运行时的引擎（安装一次，全部生效）。</summary>
    public string UsedByText => F("Engine.Runtime.UsedBy", string.Join(", ", _engineNameKeys.Select(L)));

    public IAsyncRelayCommand InstallCommand { get; }

    public IAsyncRelayCommand UninstallCommand { get; }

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

    public bool ShowProgress => _installAllowed && IsBusy && Progress > 0 && Progress < 1;

    public string StateText => State switch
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

    public bool CanCancel => _installAllowed && IsBusy;

    public string InstallLabel => State switch
    {
        ModelInstallState.Installed => L("Engine.Runtime.Reinstall"),
        ModelInstallState.Failed => L("Model.Action.Retry"),
        _ => L("Engine.Runtime.Install")
    };

    public string UninstallLabel => L("Engine.Runtime.Uninstall");

    public string CancelDownloadLabel => L("Model.Action.CancelDownload");

    public async Task RefreshStateAsync(CancellationToken token)
    {
        try
        {
            var state = await _install.GetStateAsync(RuntimeId, token).ConfigureAwait(true);
            _dispatcher.Post(() => State = state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(TaskLogLevel.Warning, "Log.Runtime.StateFailed", RuntimeId);
        }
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
            await _install.InstallAsync(RuntimeId, progress, _cts.Token).ConfigureAwait(true);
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

    private void Cancel() => _cts?.Cancel();

    private void NotifyStateDependents()
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(IsMissing));
        OnPropertyChanged(nameof(ShowProgress));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(CanUninstall));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(InstallLabel));
        OnPropertyChanged(nameof(UninstallLabel));
    }

    protected override void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(UsedByText));
        NotifyStateDependents();
    }

    protected override void DisposeCore()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}
