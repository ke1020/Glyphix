using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Glyphix.Desktop.ViewModels;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Glyphix.Desktop.Views;

/// <summary>
/// 外壳窗口（设计文档 §16）：自绘标题栏、侧栏、内容宿主与浮层。
/// 无系统标题栏、圆角、拖动与边缘 resize 由 <see cref="ChromeWindow"/> 统一提供。
/// </summary>
public partial class MainWindow : ChromeWindow
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;

        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>最大化/还原时切换标题栏图标；圆角与描边由基类处理。</summary>
    protected override void OnWindowStateChanged(bool maximized)
    {
        if (this.FindControl<ShapePath>("MaximizeIcon") is not { } icon)
        {
            return;
        }

        icon.Data = StreamGeometry.Parse(maximized
            ? "M4,6.5 H10 V12.5 H4 Z M6.5,6.5 V3.5 H12.5 V9.5 H10"
            : "M3.5,3.5 H12.5 V12.5 H3.5 Z");
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _viewModel.IsOverrideOpen)
        {
            _viewModel.Override.CancelCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.O && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (_viewModel.AddFilesCommand.CanExecute(null))
            {
                _viewModel.AddFilesCommand.Execute(null);
            }

            e.Handled = true;
        }
    }
}
