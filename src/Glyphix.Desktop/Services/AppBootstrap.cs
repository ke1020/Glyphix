using Glyphix.Core.Contracts;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.ViewModels;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 启动编排（设计文档 §8.3）：本地能力先就绪，网络相关在后台进行且失败降级。
/// 顺序：平台探测 → 随包模型 → 清单 → 设置初始化（含更新检查）。
/// </summary>
public sealed class AppBootstrap
{
    private readonly EngineCenterViewModel _engineCenter;
    private readonly SettingsViewModel _settings;
    private readonly IModelInstallService _install;
    private readonly INativeDependencyProbe _probe;
    private readonly ITaskLogService _log;
    private readonly IToastService _toast;
    private readonly IPlatformService _platform;
    private readonly ILogger<AppBootstrap> _logger;

    public AppBootstrap(
        EngineCenterViewModel engineCenter,
        SettingsViewModel settings,
        IModelInstallService install,
        INativeDependencyProbe probe,
        ITaskLogService log,
        IToastService toast,
        IPlatformService platform,
        ILogger<AppBootstrap> logger)
    {
        _engineCenter = engineCenter;
        _settings = settings;
        _install = install;
        _probe = probe;
        _log = log;
        _toast = toast;
        _platform = platform;
        _logger = logger;
    }

    public async Task RunAsync(CancellationToken token)
    {
        _log.Write(TaskLogLevel.Info, "Log.App.Started", AppInfo.Version, _platform.RuntimeIdentifier);

        try
        {
            var native = await _probe.ProbeAsync(token).ConfigureAwait(true);
            _log.Write(
                TaskLogLevel.Info,
                "Log.App.PlatformProbed",
                _platform.Kind.ToString(),
                native.GpuBackend,
                _platform.Capabilities.ToString());

            await _install.EnsureBundledModelsAsync(token).ConfigureAwait(true);
            await _engineCenter.LoadAsync(forceRefresh: false, token).ConfigureAwait(true);
            await _settings.InitializeAsync(token).ConfigureAwait(true);

            _log.Write(TaskLogLevel.Success, "Log.App.Ready");
        }
        catch (OperationCanceledException)
        {
            // 启动过程中关闭窗口，正常退出路径。
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogError(ex, "启动初始化失败");
            _toast.Show("Toast.StartupDegraded", ToastLevel.Warning);
            _log.Write(TaskLogLevel.Error, "Log.App.StartupFailed", ex.Message);
        }
    }
}
