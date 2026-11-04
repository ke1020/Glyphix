using System.ComponentModel;
using Glyphix.Core.Domain;
using Glyphix.Desktop.ViewModels;
using Glyphix.Desktop.Views;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 结果预览窗口服务：结果预览已并入任务队列，点击任务行的“查看结果”以独立窗口打开，
/// 复用同一个窗口实例（ViewModel 是单例，关闭后重新打开保留上次的选择）。
/// <para><see cref="IsOpen"/> 供主窗口显示遮罩，提示预览窗口处于打开状态。</para>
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
    private ResultPreviewWindow? _window;
    private bool _isOpen;

    public ResultWindowService(IAppWindowAccessor accessor, ResultPreviewViewModel viewModel)
    {
        _accessor = accessor;
        _viewModel = viewModel;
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
        _viewModel.Select(record);

        if (_window is { IsVisible: true })
        {
            _window.Activate();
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

        if (_accessor.Window is { IsVisible: true } owner)
        {
            // 模态打开：主窗口被遮罩压暗期间不可激活，预览窗口始终留在最上层
            _ = window.ShowDialog(owner);
        }
        else
        {
            window.Show();
        }

        IsOpen = true;
    }
}
