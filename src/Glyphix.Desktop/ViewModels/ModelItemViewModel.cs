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
    private readonly IToastService _toast;
    private readonly ITaskLogService _log;
    private readonly IUiDispatcher _dispatcher;

    private ModelInstallState _state = ModelInstallState.NotInstalled;
    private double _progress;
    private bool _isBusy;
    private CancellationTokenSource? _cts;
    private bool _isSupported = true;

    public ModelItemViewModel(
        ModelDescriptor descriptor,
        IModelInstallService install,
        IToastService toast,
        ITaskLogService log,
        IUiDispatcher dispatcher,
        ILocalizer localizer)
        : base(localizer)
    {
        Descriptor = descriptor;
        _install = install;
        _toast = toast;
        _log = log;
        _dispatcher = dispatcher;

        InstallCommand = new AsyncRelayCommand(InstallAsync);
        UninstallCommand = new AsyncRelayCommand(UninstallAsync);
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

    public string SizeText => UiFormat.Bytes(Descriptor.PackageSize);

    public string LanguagesText => LanguageNames.DisplayMany(Descriptor.Languages, Localizer);

    public IAsyncRelayCommand InstallCommand { get; }

    public IAsyncRelayCommand UninstallCommand { get; }

    public IRelayCommand CancelCommand { get; }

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

    public string StateText => State switch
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

    public bool ShowProgress => State is ModelInstallState.Downloading or ModelInstallState.Verifying or ModelInstallState.Installing;

    public bool CanInstall => !IsBusy && IsSupported &&
        State is ModelInstallState.NotInstalled or ModelInstallState.Failed or ModelInstallState.UpdateAvailable or ModelInstallState.Unsupported;

    public bool CanUninstall => !IsBusy && IsSupported &&
        State is ModelInstallState.Installed or ModelInstallState.UpdateAvailable;

    public bool CanCancel => IsBusy;

    public bool IsInstalled => State is ModelInstallState.Installed or ModelInstallState.UpdateAvailable;

    public bool IsFailed => State == ModelInstallState.Failed;

    public string InstallLabel => State switch
    {
        ModelInstallState.UpdateAvailable => L("Model.Action.Update"),
        ModelInstallState.Failed => L("Model.Action.Retry"),
        _ => L("Model.Action.Install")
    };

    public string UninstallLabel => L("Model.Action.Uninstall");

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
        if (IsBusy)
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
        OnPropertyChanged(nameof(CancelDownloadLabel));
    }

    protected override void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Description));
        NotifyStateDependents();
    }
}
