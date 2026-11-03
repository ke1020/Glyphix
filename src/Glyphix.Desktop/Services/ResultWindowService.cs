using Glyphix.Core.Domain;
using Glyphix.Desktop.ViewModels;
using Glyphix.Desktop.Views;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 结果预览窗口服务：结果预览已并入任务队列，点击任务行的“查看结果”以独立窗口打开，
/// 复用同一个窗口实例（ViewModel 是单例，关闭后重新打开保留上次的选择）。
/// </summary>
public interface IResultWindowService
{
    void Show(ResultRecord record);
}

public sealed class ResultWindowService : IResultWindowService
{
    private readonly IAppWindowAccessor _accessor;
    private readonly ResultPreviewViewModel _viewModel;
    private ResultPreviewWindow? _window;

    public ResultWindowService(IAppWindowAccessor accessor, ResultPreviewViewModel viewModel)
    {
        _accessor = accessor;
        _viewModel = viewModel;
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
            }
        };

        _window = window;

        if (_accessor.Window is { } owner)
        {
            window.Show(owner);
        }
        else
        {
            window.Show();
        }
    }
}
