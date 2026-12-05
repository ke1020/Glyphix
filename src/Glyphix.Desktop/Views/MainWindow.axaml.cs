using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.ViewModels;
using Serilog;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Glyphix.Desktop.Views;

/// <summary>
/// 外壳窗口（设计文档 §16）：自绘标题栏、侧栏、内容宿主与浮层。
/// 无系统标题栏、圆角、拖动与边缘 resize 由 <see cref="ChromeWindow"/> 统一提供。
/// </summary>
public partial class MainWindow : ChromeWindow
{
    private readonly MainViewModel _viewModel;
    private DispatcherTimer? _dragLeaveTimer;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;

        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        InitializeFileDrop();
    }

    /// <summary>标题栏品牌图标：SVG 在后台渲染，窗口先出来，渲染完成后补上。</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = LoadBrandIconAsync();
    }

    private async Task LoadBrandIconAsync()
    {
        await AppIcon.WarmAsync().ConfigureAwait(true);

        if (this.FindControl<Image>("TitleLogo") is { } logo)
        {
            logo.Source = AppIcon.Logo;
        }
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

    /// <summary>
    /// 窗口级文件拖放。列表、按钮等子控件都不处理文件，统一在窗口兜住；
    /// handledEventsToo 保证子控件先处理过也不会漏掉。
    /// </summary>
    private void InitializeFileDrop()
    {
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnWindowDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragLeaveEvent, OnWindowDragLeave, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnWindowDrop, RoutingStrategies.Bubble, handledEventsToo: true);

        // 拖拽被取消（Esc）或窗口失焦时不会补发 DragLeave，这里兜底收起提示层。
        Deactivated += (_, _) => EndDragOver();
        Closed += (_, _) => _dragLeaveTimer?.Stop();
    }

    private void OnWindowDragOver(object? sender, DragEventArgs e)
    {
        _dragLeaveTimer?.Stop();
        _dragLeaveTimer = null;

        if (!HasLocalFiles(e))
        {
            // 预览窗口内的分块排序走 Text 格式，不能当成文件拖入。
            return;
        }

        _viewModel.BeginDragOver();
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnWindowDragLeave(object? sender, RoutedEventArgs e)
    {
        // 指针在子控件之间移动也会冒泡出 DragLeave：延迟确认，期间收到 DragOver 就取消。
        _dragLeaveTimer?.Stop();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _dragLeaveTimer = null;
            _viewModel.EndDragOver();
        };

        _dragLeaveTimer = timer;
        timer.Start();
    }

    private async void OnWindowDrop(object? sender, DragEventArgs e)
    {
        if (!HasLocalFiles(e))
        {
            return;
        }

        e.Handled = true;
        EndDragOver();

        var paths = GetLocalPaths(e);
        if (paths.Count == 0)
        {
            return;
        }

        try
        {
            await _viewModel.HandleDroppedPathsAsync(paths);
        }
        catch (Exception ex)
        {
            // 拖放只是便利入口：异常不能把窗口带崩。
            Log.Error(ex, "拖入文件处理失败");
        }
    }

    private void EndDragOver()
    {
        _dragLeaveTimer?.Stop();
        _dragLeaveTimer = null;
        _viewModel.EndDragOver();
    }

    private static bool HasLocalFiles(DragEventArgs e) =>
        e.DataTransfer is { } transfer && transfer.Contains(DataFormat.File);

    private static IReadOnlyList<string> GetLocalPaths(DragEventArgs e)
    {
        var files = e.DataTransfer?.TryGetFiles()?.ToList();
        if (files is null || files.Count == 0)
        {
            return Array.Empty<string>();
        }

        var paths = new List<string>(files.Count);
        foreach (var item in files)
        {
            var path = item.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
            {
                paths.Add(path);
            }
        }

        return paths;
    }
}
