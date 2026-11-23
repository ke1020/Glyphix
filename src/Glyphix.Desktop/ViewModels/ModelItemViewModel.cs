using System.Diagnostics;
using CommunityToolkit.Mvvm.Input;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;

namespace Glyphix.Desktop.ViewModels;

/// <summary>模型行：安装/更新/卸载/取消下载；状态来自磁盘而不是内存标记。</summary>
public sealed class ModelItemViewModel : ViewModelBase
{
    private readonly IModelInstallService _install;
    private readonly IModelPackageService _packages;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IToastService _toast;
    private readonly ITaskLogService _log;
    private readonly IUiDispatcher _dispatcher;

    private ModelInstallState _state = ModelInstallState.NotInstalled;
    private double _progress;
    private bool _isBusy;
    private bool _isExporting;
    private CancellationTokenSource? _cts;
    private bool _isSupported = true;
    private readonly bool _installAllowed;

    public ModelItemViewModel(
        ModelDescriptor descriptor,
        IModelInstallService install,
        IModelPackageService packages,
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
        _installAllowed = installAllowed;
        _install = install;
        _packages = packages;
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

    public ModelDescriptor Descriptor { get; }

    public string ModelId => Descriptor.ModelId;

    /// <summary>系列内的档位名（Tiny / Small / Medium）；未提供显示名键时回退模型 id。</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Descriptor.DisplayNameKey)
        ? Descriptor.ModelId
        : L(Descriptor.DisplayNameKey);

    public string Description => string.IsNullOrWhiteSpace(Descriptor.DescriptionKey)
        ? string.Empty
        : L(Descriptor.DescriptionKey);

    /// <summary>清单里 <c>recommended</c> 标记的档位：名称后显示「推荐」标签。</summary>
    public bool IsRecommended => Descriptor.Recommended;

    public string RecommendedLabel => L("Model.Badge.Recommended");

    public string SizeText => UiFormat.Bytes(Descriptor.PackageSize);

    public string LanguagesText => LanguageNames.DisplayMany(Descriptor.Languages, Localizer);

    public IAsyncRelayCommand InstallCommand { get; }

    public IAsyncRelayCommand UninstallCommand { get; }

    /// <summary>把已安装模型导出成可分发 zip（离线分享给他人）。</summary>
    public IAsyncRelayCommand ExportCommand { get; }

    public IRelayCommand CancelCommand { get; }

    /// <summary>导出进行中：状态列显示“正在导出”，与在线安装区分。</summary>
    public bool IsExporting
    {
        get => _isExporting;
        private set
        {
            if (SetProperty(ref _isExporting, value))
            {
                NotifyStateDependents();
            }
        }
    }

    public ModelInstallState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                NotifyStateDependents();
            }
        }
    }

    public bool IsSupported
    {
        get => _isSupported;
        set
        {
            if (SetProperty(ref _isSupported, value))
            {
                NotifyStateDependents();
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

    public string StateText => IsExporting
        ? L("Model.State.Exporting")
        : State switch
    {
        ModelInstallState.Installed => L("Engine.Status.Installed"),
        ModelInstallState.UpdateAvailable => L("Engine.Status.UpdateAvailable"),
        ModelInstallState.Downloading => L("Engine.Status.Downloading"),
        ModelInstallState.Verifying => L("Engine.Status.Verifying"),
        ModelInstallState.Installing => L("Engine.Status.Installing"),
        ModelInstallState.Uninstalling => L("Engine.Status.Uninstalling"),
        ModelInstallState.Failed => L("Engine.Status.Failed"),
        ModelInstallState.Unsupported => L("Engine.Status.Unsupported"),
        _ => L("Engine.Status.NotInstalled")
    };

    public bool ShowProgress => IsExporting ||
        (_installAllowed && State is ModelInstallState.Downloading or ModelInstallState.Verifying or ModelInstallState.Installing);

    /// <summary>全局配置隐藏安装时，只保留导入/导出，安装入口整体消失。</summary>
    public bool CanInstall => _installAllowed && !IsBusy && IsSupported &&
        State is ModelInstallState.NotInstalled or ModelInstallState.Failed or ModelInstallState.UpdateAvailable or ModelInstallState.Unsupported;

    /// <summary>
    /// 随包模型也可以卸载：安装服务会记下“用户主动卸载”，下次启动不再自动复制回来；
    /// 想恢复时点安装即可重新就位（标记随之清除）。
    /// </summary>
    public bool CanUninstall => !IsBusy && IsSupported &&
        State is ModelInstallState.Installed or ModelInstallState.UpdateAvailable;

    public bool CanCancel => _installAllowed && IsBusy && !IsExporting;

    /// <summary>只有已安装（含可更新）的模型能导出：导出源是本地权重目录。</summary>
    public bool CanExport => !IsBusy && IsInstalled;

    public bool IsInstalled => State is ModelInstallState.Installed or ModelInstallState.UpdateAvailable;

    public bool IsFailed => State == ModelInstallState.Failed;

    public string InstallLabel => State switch
    {
        ModelInstallState.UpdateAvailable => L("Model.Action.Update"),
        ModelInstallState.Failed => L("Model.Action.Retry"),
        _ => L("Model.Action.Install")
    };

    public string UninstallLabel => L("Model.Action.Uninstall");

    /// <summary>随包模型的卸载提示额外说明“下次启动不会再自动安装”。</summary>
    public string UninstallTooltip => Descriptor.Bundled
        ? L("Model.Action.Uninstall.BundledTip")
        : L("Model.Action.Uninstall");

    public string ExportLabel => L("Model.Action.Export");

    public string ExportTooltip => L("Model.Action.Export.Tooltip");

    public string CancelDownloadLabel => L("Model.Action.CancelDownload");

    public async Task RefreshStateAsync(CancellationToken token)
    {
        try
        {
            var state = await _install.GetStateAsync(ModelId, token).ConfigureAwait(true);
            _dispatcher.Post(() => State = IsSupported ? state : ModelInstallState.Unsupported);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(TaskLogLevel.Warning, "Log.Model.StateFailed", ModelId);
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
        var stopwatch = Stopwatch.StartNew();

        var progress = new Progress<ModelInstallProgress>(value =>
        {
            State = value.State;
            Progress = value.Progress;
        });

        try
        {
            _log.Write(TaskLogLevel.Info, "Log.Model.InstallStarted", ModelId);
            await _install.InstallAsync(ModelId, progress, _cts.Token).ConfigureAwait(true);
            State = ModelInstallState.Installed;
            _toast.Show("Toast.InstallSucceeded", ToastLevel.Success, ModelId);
            _log.Write(TaskLogLevel.Success, "Log.Model.Installed", ModelId, UiFormat.Duration(stopwatch.Elapsed));
        }
        catch (OperationCanceledException)
        {
            State = ModelInstallState.NotInstalled;
            Progress = 0;
            _toast.Show("Toast.InstallCanceled", ToastLevel.Warning, ModelId);
            _log.Write(TaskLogLevel.Warning, "Log.Model.InstallCanceled", ModelId);
        }
        catch (ModelInstallException ex)
        {
            State = ModelInstallState.Failed;
            _toast.Show(ex.MessageKey, ToastLevel.Error);
            _log.Write(TaskLogLevel.Error, "Log.Model.InstallFailed", ModelId, L(ex.MessageKey));
        }
        finally
        {
            stopwatch.Stop();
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
            await _install.UninstallAsync(ModelId, CancellationToken.None).ConfigureAwait(true);
            State = ModelInstallState.NotInstalled;
            _toast.Show("Toast.UninstallSucceeded", ToastLevel.Success, ModelId);
            _log.Write(TaskLogLevel.Success, "Log.Model.Uninstalled", ModelId);
        }
        catch (ModelInstallException ex)
        {
            _toast.Show(ex.MessageKey, ToastLevel.Error);
            _log.Write(TaskLogLevel.Error, "Log.Model.UninstallFailed", ModelId, L(ex.MessageKey));
        }
        finally
        {
            IsBusy = false;
            await RefreshStateAsync(CancellationToken.None).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// 导出为可分发 zip：只读本地已安装权重，不触发下载；打包期间沿用进度条并显示“正在导出”。
    /// </summary>
    private async Task ExportAsync()
    {
        if (IsBusy || !IsInstalled)
        {
            return;
        }

        var destination = await _dialogs
            .PickSaveFileAsync($"{ModelId}-{Descriptor.Version}.zip", ".zip", L("Package.FileType"), CancellationToken.None)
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
            _log.Write(TaskLogLevel.Info, "Log.Package.ExportStarted", ModelId);
            var result = await _packages
                .ExportAsync(ModelId, destination, progress, CancellationToken.None)
                .ConfigureAwait(true);

            if (!result.Success)
            {
                var key = result.ErrorMessageKey ?? "Package.Error.WriteFailed";
                _toast.Show(key, ToastLevel.Error);
                _log.Write(TaskLogLevel.Error, "Log.Package.ExportFailed", ModelId, L(key));
                return;
            }

            _toast.Show("Toast.ExportSucceeded", ToastLevel.Success, Path.GetFileName(destination));
            _log.Write(TaskLogLevel.Success, "Log.Package.Exported", ModelId, destination);
            await _shell.RevealInFileManagerAsync(destination).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            _log.Write(TaskLogLevel.Warning, "Log.Package.ExportCanceled", ModelId);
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

    private void Cancel()
    {
        _cts?.Cancel();
    }

    private void NotifyStateDependents()
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(ShowProgress));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(CanUninstall));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(InstallLabel));
        OnPropertyChanged(nameof(UninstallLabel));
        OnPropertyChanged(nameof(UninstallTooltip));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(ExportLabel));
        OnPropertyChanged(nameof(CancelDownloadLabel));
    }

    protected override void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(RecommendedLabel));
        NotifyStateDependents();
    }
}
