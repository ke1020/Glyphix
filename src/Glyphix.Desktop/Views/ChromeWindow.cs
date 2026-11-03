using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Glyphix.Platform;

namespace Glyphix.Desktop.Views;

/// <summary>
/// 自绘窗口基类（规范 §16.1）。统一收敛无系统标题栏的全部样板：
/// <list type="bullet">
/// <item>三件套：<c>WindowDecorations=None</c>、<c>ExtendClientAreaToDecorationsHint</c>、<c>ExtendClientAreaTitleBarHeightHint=-1</c>；</item>
/// <item>透明背景 + <c>RootFrame</c>/<c>RootBorder</c> 圆角与描边（最大化归零）；</item>
/// <item>标题栏拖动、双击最大化、最小化/最大化/关闭；</item>
/// <item>无边框下的边缘 resize 与光标反馈（6px 隧道拦截）。</item>
/// </list>
/// <para>
/// 约束：项目内所有 <see cref="Window"/> 子类 <b>MUST</b> 直接或间接继承本类，
/// <b>MUST NOT</b> 再各自复制三件套或 resize 逻辑；由架构测试
/// <c>ArchitectureTests.AllWindowsDeriveFromChromeWindow</c> 强制校验。
/// </para>
/// </summary>
public abstract class ChromeWindow : Window
{
    /// <summary>无边框窗口的边缘拖拽热区内边距（与规范 §16.1 一致）。</summary>
    private const double ResizeMargin = 6;

    protected ChromeWindow()
    {
        WindowDecorations = WindowDecorations.None;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = -1;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;

        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnWindowPointerMoved, RoutingStrategies.Tunnel);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        UpdateChromeVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == WindowStateProperty)
        {
            UpdateChromeVisual();
        }
    }

    /// <summary>最大化状态变化后的扩展点（如切换最大化/还原图标）。</summary>
    protected virtual void OnWindowStateChanged(bool maximized)
    {
    }

    protected void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    protected void OnMaximizeClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    protected void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    protected void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (WindowState == WindowState.Maximized)
        {
            return;
        }

        BeginMoveDrag(e);
    }

    protected void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void UpdateChromeVisual()
    {
        var maximized = WindowState == WindowState.Maximized;
        var radius = maximized
            ? new CornerRadius(0)
            : (CornerRadius)(this.FindResource("RadiusWindow") ?? new CornerRadius(12));

        if (this.FindControl<Border>("RootFrame") is { } frame)
        {
            frame.CornerRadius = radius;
        }

        // 描边层与内容层同步：最大化时圆角归零、描边隐藏，避免边缘出现一条悬空线。
        if (this.FindControl<Border>("RootBorder") is { } border)
        {
            border.CornerRadius = radius;
            border.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
        }

        OnWindowStateChanged(maximized);
    }

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!CanResize || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (DetectEdge(e.GetPosition(this)) is not { } edge)
        {
            return;
        }

        BeginResizeDrag(edge, e);
        e.Handled = true;
    }

    private void OnWindowPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!CanResize)
        {
            return;
        }

        var edge = DetectEdge(e.GetPosition(this));
        Cursor = edge switch
        {
            WindowEdge.North or WindowEdge.South => new Cursor(StandardCursorType.SizeNorthSouth),
            WindowEdge.West or WindowEdge.East => new Cursor(StandardCursorType.SizeWestEast),
            WindowEdge.NorthWest or WindowEdge.SouthEast => new Cursor(StandardCursorType.TopLeftCorner),
            WindowEdge.NorthEast or WindowEdge.SouthWest => new Cursor(StandardCursorType.TopRightCorner),
            _ => Cursor.Default
        };
    }

    private WindowEdge? DetectEdge(Point position)
    {
        if (PlatformRuntime.Kind == PlatformKind.Linux && PlatformRuntime.IsWaylandSession)
        {
            return null;
        }

        if (WindowState != WindowState.Normal || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return null;
        }

        var left = position.X <= ResizeMargin;
        var right = position.X >= Bounds.Width - ResizeMargin;
        var top = position.Y <= ResizeMargin;
        var bottom = position.Y >= Bounds.Height - ResizeMargin;

        if (top && left)
        {
            return WindowEdge.NorthWest;
        }

        if (top && right)
        {
            return WindowEdge.NorthEast;
        }

        if (bottom && left)
        {
            return WindowEdge.SouthWest;
        }

        if (bottom && right)
        {
            return WindowEdge.SouthEast;
        }

        if (top)
        {
            return WindowEdge.North;
        }

        if (bottom)
        {
            return WindowEdge.South;
        }

        if (left)
        {
            return WindowEdge.West;
        }

        return right ? WindowEdge.East : null;
    }
}
