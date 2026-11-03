using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Glyphix.Core.Configuration;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;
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

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _services = CompositionRoot.Build();

            var localizer = _services.GetRequiredService<ILocalizer>();
            var settings = _services.GetRequiredService<ISettingsStore>();
            var themeManager = _services.GetRequiredService<ThemeManager>();

            localizer.SetLanguage(settings.Current.Language);
            ApplyLocalization(localizer);
            localizer.LanguageChanged += (_, _) => ApplyLocalization(localizer);
            themeManager.Apply(settings.Current.Theme);

            var accessor = _services.GetRequiredService<IAppWindowAccessor>();
            var viewModel = _services.GetRequiredService<MainViewModel>();
            _window = new MainWindow(viewModel)
            {
                Icon = AppIcon.CreateWindowIcon()
            };

            accessor.SetWindow(_window);
            RestorePlacement(_window, settings.Current.MainWindowPlacement);

            desktop.MainWindow = _window;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.Exit += HandleExit;

            _window.Closing += HandleClosing;
            _window.Show();

            _ = InitializeAsync(_services, desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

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
        try
        {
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

            var bootstrap = services.GetRequiredService<AppBootstrap>();
            await bootstrap.RunAsync(CancellationToken.None).ConfigureAwait(true);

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

        _exitRequested = true;
        SavePlacement(_window, settings);
    }

    private void ShowMainWindow()
    {
        if (_window is null)
        {
            return;
        }

        _window.Show();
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
