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

    public RuntimeItemViewModel(
        RuntimeComponentDescriptor descriptor,
        string rid,
        IReadOnlyList<string> engineNameKeys,
        IRuntimeInstallService install,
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
        _dialogs = dialogs;
        _shell = shell;
        _toast = toast;
        _log = log;
        _dispatcher = dispatcher;

        InstallCommand = new AsyncRelayCommand(InstallAsync);
        UninstallCommand = new AsyncRelayCommand(UninstallAsync);
        ExportCommand = new AsyncRelayCommand(ExportAsync);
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

        var suggested = $"{RuntimeId}-{Descriptor.Version}-{_rid}.zip";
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
