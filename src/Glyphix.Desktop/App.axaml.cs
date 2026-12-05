using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Glyphix.Core.Configuration;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;
using Glyphix.Desktop.Services.Logging;
using Glyphix.Desktop.ViewModels;
using Glyphix.Desktop.Views;
using Glyphix.Platform;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Glyphix.Desktop;

public partial class App : Application
{
    private ServiceProvider? _services;
    private MainWindow? _window;
    private ResourceDictionary? _localization;
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private bool _exitRequested;

    public override void OnFrameworkInitializationCompleted()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Fatal(e.ExceptionObject as Exception, "未处理异常");

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "未观察的任务异常");
            e.SetObserved();
        };

        // 原生控件宿主（WebView 子窗口）创建失败时，Avalonia 会把异常抛到调度器线程直接终止进程。
        // 这类失败降级为文本预览即可，其余界面异常仍保持原来的记录行为。
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            if (IsNativeHostFailure(e.Exception))
            {
                Log.Warning(e.Exception, "原生控件宿主创建失败，HTML 预览回退为文本模式");
                HtmlPreviewSupport.ReportHostFailure(e.Exception.Message);
                e.Handled = true;
                return;
            }

            Log.Fatal(e.Exception, "界面线程未处理异常");
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            StartupTrace.Mark("框架初始化入口");

            // 品牌图标（SVG 解析 + 栅格化约 100ms）先丢到后台：与建窗并行，
            // 窗口显示时通常已经就绪，任务栏 / 托盘 / 标题栏都不必等它。
            _ = AppIcon.WarmAsync();

            // UI 线程异常默认会让进程直接消失；至少先把堆栈落到日志里。
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Log.Fatal(e.Exception, "UI 线程未处理异常");
                Log.CloseAndFlush();
            };

            _services = CompositionRoot.Build();
            StartupTrace.Mark("组合根就绪");

            var localizer = _services.GetRequiredService<ILocalizer>();
            var settings = _services.GetRequiredService<ISettingsStore>();
            var themeManager = _services.GetRequiredService<ThemeManager>();

            // 未选过语言时跟随构建默认：国内版 zh-CN，国际版 en-US。
            localizer.SetLanguage(settings.Current.Language ?? LanguageRegistry.DefaultLanguage);
            ApplyLocalization(localizer);
            localizer.LanguageChanged += (_, _) => ApplyLocalization(localizer);
            themeManager.Apply(settings.Current.Theme);
            StartupTrace.Mark("语言与主题就绪");

            var accessor = _services.GetRequiredService<IAppWindowAccessor>();
            var viewModel = _services.GetRequiredService<MainViewModel>();
            StartupTrace.Mark("ViewModel 就绪");
            _window = new MainWindow(viewModel);
            StartupTrace.Mark("主窗口构建完成");

            accessor.SetWindow(_window);
            RestorePlacement(_window, settings.Current.MainWindowPlacement);

            _desktop = desktop;
            desktop.MainWindow = _window;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.Exit += HandleExit;

            _window.Closing += HandleClosing;
            StartupTrace.Mark("显示窗口前");
            _window.Show();
            StartupTrace.Mark("主窗口已显示");

            _ = InitializeAsync(_services, desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// 识别原生控件宿主创建失败：Avalonia 的 Win32 实现在分层窗口里建子 HWND 失败时
    /// 抛出带有该提示的 <see cref="InvalidOperationException"/>。
    /// </summary>
    private static bool IsNativeHostFailure(Exception? exception) =>
        exception is InvalidOperationException &&
        exception.Message.Contains("native control host", StringComparison.OrdinalIgnoreCase);

    private void ApplyLocalization(ILocalizer localizer)
    {
        if (_localization is not null)
        {
            Resources.MergedDictionaries.Remove(_localization);
        }

        _localization = localizer.CreateResourceDictionary();
        Resources.MergedDictionaries.Add(_localization);
    }

    private async Task InitializeAsync(ServiceProvider services, IClassicDesktopStyleApplicationLifetime desktop)
    {
        StartupTrace.Mark("启动后初始化开始");
        try
        {
            // 品牌图标（SVG → 位图，约 100ms）在窗口显示后才渲染：任务栏图标与托盘图标共用，
            // 首帧不再等它；标题栏图标由 MainWindow 在渲染完成后自行补上。
            await AppIcon.WarmAsync().ConfigureAwait(true);
            _window?.Icon = AppIcon.CreateWindowIcon();

            var tray = services.GetRequiredService<ITrayService>();
            var settings = services.GetRequiredService<ISettingsStore>();
            var shell = services.GetRequiredService<IShellService>();
            var paths = services.GetRequiredService<IAppPaths>();
            var localizer = services.GetRequiredService<ILocalizer>();
            var batch = services.GetRequiredService<BatchViewModel>();
            var log = services.GetRequiredService<ITaskLogService>();

            var trayReady = await tray.InitializeAsync(
                new TrayMenuActions(
                    localizer["App.Tray.ShowWindow"],
                    localizer["App.Tray.OpenModels"],
                    localizer["App.Tray.Exit"],
                    () =>
                    {
                        ShowMainWindow();
                        return Task.CompletedTask;
                    },
                    async () => await shell.OpenFolderAsync(paths.ModelDirectory).ConfigureAwait(true),
                    () =>
                    {
                        ExitApplication(desktop);
                        return Task.CompletedTask;
                    }),
                CancellationToken.None);

            if (!trayReady)
            {
                log.Write(TaskLogLevel.Warning, "Log.App.TrayUnavailable");
            }

            if (Program.InstanceChannel is { } channel)
            {
                channel.MessageReceived += (_, message) => Dispatcher.UIThread.Post(() =>
                {
                    ShowMainWindow();
                    if (message.Arguments.Count > 0)
                    {
                        batch.AddPaths(message.Arguments);
                    }
                });
            }

            tray.UpdateTooltip($"{localizer["App.Name"]} · {localizer["App.Subtitle"]}");
            StartupTrace.Mark("托盘就绪");

            var bootstrap = services.GetRequiredService<AppBootstrap>();
            await bootstrap.RunAsync(CancellationToken.None).ConfigureAwait(true);
            StartupTrace.Mark("启动编排完成");
            StartupTrace.Report();

            if (settings.Current.CloseToTray && tray.IsAvailable)
            {
                log.Write(TaskLogLevel.Info, "Log.App.TrayHint");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            Log.Error(ex, "应用初始化失败");
        }
    }

    private void HandleClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_exitRequested || _services is null || _window is null)
        {
            return;
        }

        var tray = _services.GetRequiredService<ITrayService>();
        var settings = _services.GetRequiredService<ISettingsStore>();

        if (tray.IsAvailable && settings.Current.CloseToTray)
        {
            e.Cancel = true;
            SavePlacement(_window, settings);
            _window.Hide();
            return;
        }

        SavePlacement(_window, settings);

        // 没有托盘可收时，关窗就是退出。这里必须显式 Shutdown：
        // ShutdownMode 是 OnExplicitShutdown，只关窗会让进程变成没有窗口的僵尸，
        // 之后托盘/第二实例再来 ShowMainWindow 就会撞上「Cannot re-show a closed window」。
        _exitRequested = true;
        if (_desktop is { } desktop)
        {
            // 在 Closing 事件里同步 Shutdown 会和窗口销毁竞争，交给下一轮调度。
            Dispatcher.UIThread.Post(() => desktop.Shutdown());
        }
    }

    private void ShowMainWindow()
    {
        if (_exitRequested || _window is null)
        {
            return;
        }

        try
        {
            _window.Show();
        }
        catch (InvalidOperationException ex)
        {
            // 窗口已被销毁（例如上一次退出没走完）：不再复用，避免把异常抛到 UI 线程。
            Log.Warning(ex, "主窗口已关闭，忽略显示请求");
            return;
        }

        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        _window.Activate();
    }

    private void ExitApplication(IClassicDesktopStyleApplicationLifetime desktop)
    {
        _exitRequested = true;
        desktop.Shutdown();
    }

    private void HandleExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        if (_services is { } services)
        {
            if (_window is not null)
            {
                SavePlacement(_window, services.GetRequiredService<ISettingsStore>());
            }

            services.Dispose();
            _services = null;
        }

        Log.Information("应用退出");
    }

    private static void RestorePlacement(Window window, WindowPlacement? placement)
    {
        if (placement is null)
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Width = Math.Max(window.MinWidth, placement.Width);
        window.Height = Math.Max(window.MinHeight, placement.Height);
        window.Position = new PixelPoint((int)placement.X, (int)placement.Y);

        if (placement.Maximized)
        {
            window.WindowState = WindowState.Maximized;
        }
    }

    private static void SavePlacement(Window window, ISettingsStore settings)
    {
        var bounds = window.WindowState == WindowState.Normal
            ? new WindowPlacement(window.Position.X, window.Position.Y, window.Width, window.Height)
            : new WindowPlacement(
                window.Position.X,
                window.Position.Y,
                double.IsNaN(window.Width) ? 1400 : window.Width,
                double.IsNaN(window.Height) ? 900 : window.Height);

        settings.Current.MainWindowPlacement = bounds with { Maximized = window.WindowState == WindowState.Maximized };
        settings.Save();
    }
}
