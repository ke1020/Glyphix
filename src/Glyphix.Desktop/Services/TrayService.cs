using Avalonia;
using Avalonia.Controls;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 托盘（设计文档 §6.9）：关闭主窗口后驻留；菜单支持显示主窗口 / 打开模型目录 / 退出。
/// 初始化失败不阻塞启动，应用降级为“关闭即退出”。
/// </summary>
public sealed class TrayService : ITrayService, IDisposable
{
    private readonly ILogger<TrayService> _logger;
    private TrayIcon? _tray;

    public TrayService(ILogger<TrayService> logger) => _logger = logger;

    public bool IsAvailable { get; private set; }

    public Task<bool> InitializeAsync(TrayMenuActions actions, CancellationToken token)
    {
        try
        {
            var menu = new NativeMenu();

            var showItem = new NativeMenuItem(actions.ShowWindowLabel);
            showItem.Click += (_, _) => _ = actions.ShowWindowAsync();
            menu.Add(showItem);

            var modelsItem = new NativeMenuItem(actions.OpenModelDirectoryLabel);
            modelsItem.Click += (_, _) => _ = actions.OpenModelDirectoryAsync();
            menu.Add(modelsItem);

            menu.Add(new NativeMenuItemSeparator());

            var exitItem = new NativeMenuItem(actions.ExitLabel);
            exitItem.Click += (_, _) => _ = actions.ExitAsync();
            menu.Add(exitItem);

            _tray = new TrayIcon
            {
                Icon = AppIcon.CreateWindowIcon(),
                ToolTipText = "Glyphix",
                Menu = menu
            };

            _tray.Clicked += (_, _) => _ = actions.ShowWindowAsync();

            if (Application.Current is not { } application)
            {
                return Task.FromResult(false);
            }

            TrayIcon.SetIcons(application, new TrayIcons { _tray });
            IsAvailable = true;
            _logger.LogInformation("托盘已初始化");
            return Task.FromResult(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or PlatformNotSupportedException)
        {
            _logger.LogWarning(ex, "托盘不可用，关闭窗口将直接退出");
            IsAvailable = false;
            return Task.FromResult(false);
        }
    }

    public void UpdateTooltip(string tooltip)
    {
        if (_tray is not null)
        {
            _tray.ToolTipText = tooltip;
        }
    }

    public void Dispose()
    {
        _tray?.Dispose();
        _tray = null;
    }
}
