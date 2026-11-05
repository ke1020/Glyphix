using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Glyphix.Core.Domain;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.ViewModels;
using Glyphix.Desktop.Views;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 结果预览窗口服务：结果预览已并入任务队列，点击任务行的“查看结果”以独立窗口打开，
/// 复用同一个窗口实例（ViewModel 是单例，关闭后重新打开保留上次的选择）。
/// <para><see cref="IsOpen"/> 反映预览窗口是否打开，供窗口/页面状态展示。</para>
/// </summary>
public interface IResultWindowService : INotifyPropertyChanged
{
    /// <summary>预览窗口当前是否可见。</summary>
    bool IsOpen { get; }

    void Show(ResultRecord record);
}

public sealed class ResultWindowService : IResultWindowService
{
    private readonly IAppWindowAccessor _accessor;
    private readonly ResultPreviewViewModel _viewModel;
    private readonly IToastService _toasts;
    private readonly ILogger<ResultWindowService> _logger;
    private ResultPreviewWindow? _window;
    private bool _isOpen;

    public ResultWindowService(
        IAppWindowAccessor accessor,
        ResultPreviewViewModel viewModel,
        IToastService toasts,
        ILogger<ResultWindowService> logger)
    {
        _accessor = accessor;
        _viewModel = viewModel;
        _toasts = toasts;
        _logger = logger;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsOpen
    {
        get => _isOpen;
        private set
        {
            if (_isOpen == value)
            {
                return;
            }

            _isOpen = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOpen)));
        }
    }

    public void Show(ResultRecord record)
    {
        try
        {
            ShowCore(record);
        }
        catch (Exception ex)
        {
            // 预览窗口的构造/XAML 加载失败不能终止进程：记日志 + 提示，主窗口继续可用。
            _logger.LogError(ex, "打开结果预览窗口失败");
            _window = null;
            IsOpen = false;
            _toasts.Show("Toast.ResultOpenFailed", ToastLevel.Error);
        }
    }

    private void ShowCore(ResultRecord record)
    {
        _viewModel.Select(record);

        if (_window is { IsVisible: true } existing)
        {
            // 预览窗可以最小化：再次打开同一条结果时先还原，否则 Activate 对它无效。
            if (existing.WindowState == WindowState.Minimized)
            {
                existing.WindowState = WindowState.Normal;
            }

            existing.Activate();
            return;
        }

        var window = new ResultPreviewWindow { DataContext = _viewModel };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_window, window))
            {
                _window = null;
                IsOpen = false;
                _viewModel.ClearToasts();
            }
        };

        _window = window;

        // 独立窗口（不设 Owner、不走 ShowDialog）：
        // 1) 模态会禁用主窗口，主窗口无法拖动；
        // 2) 带 Owner 时主窗口最小化会把它一起隐藏，子窗口也无法再拖动/还原。
        // 这里只借用主窗口的位置做一个「居中打开」，之后两个窗口互不影响。
        if (_accessor.Window is { IsVisible: true } owner)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = CenterOver(owner, window);
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        window.Show();
        IsOpen = true;
    }

    /// <summary>让窗口居中到主窗口；<see cref="Window.Position"/> 是物理像素，需按缩放换算。</summary>
    private static PixelPoint CenterOver(Window owner, Window window)
    {
        var scaling = owner.RenderScaling;
        var width = (int)Math.Round(window.Width * scaling);
        var height = (int)Math.Round(window.Height * scaling);
        var ownerWidth = (int)Math.Round(owner.Bounds.Width * scaling);
        var ownerHeight = (int)Math.Round(owner.Bounds.Height * scaling);

        return new PixelPoint(
            owner.Position.X + Math.Max(0, (ownerWidth - width) / 2),
            owner.Position.Y + Math.Max(0, (ownerHeight - height) / 2));
    }
}
