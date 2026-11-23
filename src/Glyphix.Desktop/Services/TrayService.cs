using Avalonia;
using Avalonia.Controls;
using Glyphix.Desktop.Services.Platform;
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
        // Linux 上先确认有托盘宿主：GNOME 缺 AppIndicator 扩展时图标能建但看不见，
        // 继续按「关闭收进托盘」处理会把用户关在一个没有恢复入口的进程里。
        if (!TrayHostProbe.IsAvailable())
        {
            _logger.LogWarning("没有可用的托盘宿主（GNOME 需安装 AppIndicator 扩展），关闭窗口将直接退出");
            IsAvailable = false;
            return Task.FromResult(false);
        }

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
        if (_tray is null)
        {
            return;
        }

        // 先移出集合再释放，否则进程退出后托盘区会残留「幽灵图标」。
        try
        {
            if (Application.Current is { } application && TrayIcon.GetIcons(application) is { } icons)
            {
                icons.Remove(_tray);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _logger.LogWarning(ex, "从托盘集合移除图标失败");
        }

        _tray.Dispose();
        _tray = null;
    }
}
