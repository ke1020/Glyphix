using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.ViewModels;
using Serilog;

namespace Glyphix.Desktop.Views.Pages;

public partial class ResultPreviewPage : UserControl
{
    private static readonly IBrush TitleBrush = Brush("#2F6FED");
    private static readonly IBrush TableBrush = Brush("#0E9F6E");
    private static readonly IBrush FormulaBrush = Brush("#B45309");
    private static readonly IBrush ListBrush = Brush("#7C3AED");
    private static readonly IBrush ImageBrush = Brush("#0EA5E9");
    private static readonly IBrush CodeBrush = Brush("#DB2777");
    private static readonly IBrush AuxBrush = Brush("#6B7280");
    private static readonly IBrush DefaultBrush = Brush("#64748B");
    private static readonly IBrush LowBrush = Brush("#DC2626");
    private static readonly IBrush ActiveBrush = Brush("#2F6FED");

    /// <summary>WebView2 <c>NavigateToString</c> 的内容上限约 2 MB，这里留出余量。</summary>
    private const int MaxNavigableHtmlLength = 1_600_000;

    /// <summary>拖到列表上下边缘多近开始自动滚动，以及每帧滚动的像素数。</summary>
    private const double AutoScrollEdge = 32;
    private const double AutoScrollStep = 14;

    private ResultPreviewViewModel? _viewModel;
    private NativeWebView? _webView;
    private Bitmap? _pageBitmap;
    private string? _loadedPageImage;

    private ScrollViewer? _markdownEditorScroll;
    private ScrollViewer? _markdownPreviewScroll;
    private bool _syncingMarkdownScroll;

    /// <summary>叠加层点选序号徽标，按块下标复用：点选只改编号，不重建整层控件。</summary>
    private readonly Dictionary<int, (Border Pill, TextBlock Text)> _pickBadges = [];

    private PreviewBlockViewModel? _dragSource;
    private PointerPressedEventArgs? _dragStartArgs;
    private IPointer? _dragPointer;
    private Point _dragStartPoint;
    private bool _isDragging;
    private DispatcherTimer? _dragLeaveTimer;
    private DispatcherTimer? _autoScrollTimer;
    private double _autoScrollStep;

    /// <summary>编辑区文本回灌 ViewModel 时置位，避免与 <c>MarkdownContent</c> 变化互相触发。</summary>
    private bool _syncingEditorText;

    public ResultPreviewPage()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;

        // 原生宿主创建失败（透明分层窗口限制等）时立即回退，不留下空白预览区。
        HtmlPreviewSupport.HostFailed += OnHostFailed;

        ConfigureMarkdownEditor();

        // ListBox/ListBoxItem 在冒泡阶段会自己处理 Ctrl+↑/↓（表现成焦点框上下移动），
        // 必须在隧道阶段先拦下来，分块排序快捷键才生效。
        BlockList.AddHandler(KeyDownEvent, OnBlockListKeyDown, RoutingStrategies.Tunnel);

        // 分栏两侧的 ScrollViewer 在模板应用后才存在，挂载后延一帧再接管滚动同步。
        AttachedToVisualTree += (_, _) =>
            Dispatcher.UIThread.Post(EnsureMarkdownScrollSync, DispatcherPriority.Loaded);
        DetachedFromVisualTree += (_, _) => DetachMarkdownScrollSync();
    }

    private static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color));

    private void OnHostFailed(object? sender, string reason) =>
        Dispatcher.UIThread.Post(() =>
        {
            DiscardWebView();
            _viewModel?.ReportHtmlUnavailable(reason);
        });

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        DetachViewModel();

        _viewModel = DataContext as ResultPreviewViewModel;
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.OverlayPicksChanged += OnOverlayPicksChanged;

        UpdatePageImage();
        UpdateMarkdownAssetRoot();
        SyncEditorText();
        RebuildOverlay();
        NavigateHtml();
    }

    private void DetachViewModel()
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.OverlayPicksChanged -= OnOverlayPicksChanged;
        _viewModel = null;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ResultPreviewViewModel.HtmlContent):
            case nameof(ResultPreviewViewModel.IsHtmlMode):
                NavigateHtml();
                break;
            case nameof(ResultPreviewViewModel.PageImagePath):
                UpdatePageImage();
                break;
            case nameof(ResultPreviewViewModel.MarkdownAssetPath):
                UpdateMarkdownAssetRoot();
                break;
            case nameof(ResultPreviewViewModel.OverlayBlocks):
                RebuildOverlay();
                break;
            case nameof(ResultPreviewViewModel.MarkdownContent):
                SyncEditorText();
                Dispatcher.UIThread.Post(EnsureMarkdownScrollSync, DispatcherPriority.Loaded);
                break;
        }
    }

    /// <summary>
    /// 编辑区接入：AvaloniaEdit 的 <c>Document</c> 不支持绑定，文本双向同步与语法配色都在这里完成。
    /// </summary>
    private void ConfigureMarkdownEditor()
    {
        MarkdownEditor.TextChanged += OnMarkdownEditorTextChanged;
        MarkdownEditor.Options.ConvertTabsToSpaces = false;
        MarkdownEditor.Options.IndentationSize = 2;
        MarkdownEditor.Options.EnableHyperlinks = false;
        MarkdownEditor.Options.EnableEmailHyperlinks = false;

        ApplyMarkdownHighlighting();
        ActualThemeVariantChanged += (_, _) => ApplyMarkdownHighlighting();
    }

    /// <summary>按当前主题装载 Markdown 语法配色；配色定义加载失败时降级为纯文本，不影响编辑。</summary>
    private void ApplyMarkdownHighlighting()
    {
        try
        {
            MarkdownEditor.SyntaxHighlighting = MarkdownHighlighting.Create(ActualThemeVariant);
        }
        catch (Exception ex)
        {
            // 配色只是显示增强：定义不合法（XSHD 解析失败）时退回纯文本，不能影响编辑。
            Log.Warning(ex, "Markdown 语法配色加载失败，编辑区降级为纯文本");
            MarkdownEditor.SyntaxHighlighting = null;
        }
    }

    private void OnMarkdownEditorTextChanged(object? sender, EventArgs e)
    {
        if (_syncingEditorText || _viewModel is null)
        {
            return;
        }

        _viewModel.MarkdownContent = MarkdownEditor.Document.Text;
    }

    /// <summary>换页或提交后重新生成正文时，把文本灌回编辑区并尽量保持光标位置。</summary>
    private void SyncEditorText()
    {
        if (_viewModel is null)
        {
            return;
        }

        var text = _viewModel.MarkdownContent ?? string.Empty;
        if (string.Equals(MarkdownEditor.Document.Text, text, StringComparison.Ordinal))
        {
            return;
        }

        var caret = MarkdownEditor.CaretOffset;
        _syncingEditorText = true;
        try
        {
            MarkdownEditor.Document.Text = text;
            MarkdownEditor.CaretOffset = Math.Clamp(caret, 0, text.Length);
        }
        finally
        {
            _syncingEditorText = false;
        }
    }

    /// <summary>图片块裁图目录变化时同步给 Markdown 的本地图片解析器。</summary>
    private void UpdateMarkdownAssetRoot()
    {
        if (MarkdownPreview.Plugins?.PathResolver is LocalImagePathResolver resolver)
        {
            resolver.AssetPathRoot = _viewModel?.MarkdownAssetPath ?? string.Empty;
        }
    }

    /// <summary>
    /// Markdown 分栏同步滚动：编辑区与渲染区行高、图片高度都不同，
    /// 因此按各自「可滚动范围」的比例对齐，而不是逐像素同增同减。
    /// </summary>
    private void EnsureMarkdownScrollSync()
    {
        // 模板重建后旧 ScrollViewer 可能已脱离视觉树（Avalonia 12 无 GetVisualRoot 扩展），
        // 用「仍是当前控件后代」作为存活判据，失效则解绑重建。
        if (_markdownEditorScroll is not null &&
            !MarkdownEditor.GetVisualDescendants().Contains(_markdownEditorScroll))
        {
            _markdownEditorScroll.ScrollChanged -= OnMarkdownEditorScrollChanged;
            _markdownEditorScroll = null;
        }

        if (_markdownPreviewScroll is not null &&
            !MarkdownPreview.GetVisualDescendants().Contains(_markdownPreviewScroll))
        {
            _markdownPreviewScroll.ScrollChanged -= OnMarkdownPreviewScrollChanged;
            _markdownPreviewScroll = null;
        }

        if (_markdownEditorScroll is null)
        {
            _markdownEditorScroll = MarkdownEditor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (_markdownEditorScroll is not null)
            {
                _markdownEditorScroll.ScrollChanged += OnMarkdownEditorScrollChanged;
            }
        }

        if (_markdownPreviewScroll is null)
        {
            _markdownPreviewScroll = MarkdownPreview.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (_markdownPreviewScroll is not null)
            {
                _markdownPreviewScroll.ScrollChanged += OnMarkdownPreviewScrollChanged;
            }
        }
    }

    private void DetachMarkdownScrollSync()
    {
        if (_markdownEditorScroll is not null)
        {
            _markdownEditorScroll.ScrollChanged -= OnMarkdownEditorScrollChanged;
            _markdownEditorScroll = null;
        }

        if (_markdownPreviewScroll is not null)
        {
            _markdownPreviewScroll.ScrollChanged -= OnMarkdownPreviewScrollChanged;
            _markdownPreviewScroll = null;
        }
    }

    private void OnMarkdownEditorScrollChanged(object? sender, ScrollChangedEventArgs e) =>
        SyncMarkdownScroll(_markdownEditorScroll, _markdownPreviewScroll);

    private void OnMarkdownPreviewScrollChanged(object? sender, ScrollChangedEventArgs e) =>
        SyncMarkdownScroll(_markdownPreviewScroll, _markdownEditorScroll);

    private void SyncMarkdownScroll(ScrollViewer? source, ScrollViewer? target)
    {
        if (_syncingMarkdownScroll || source is null || target is null)
        {
            return;
        }

        var sourceRange = Math.Max(0, source.Extent.Height - source.Viewport.Height);
        var targetRange = Math.Max(0, target.Extent.Height - target.Viewport.Height);
        if (sourceRange <= 0 || targetRange <= 0)
        {
            return;
        }

        var ratio = Math.Clamp(source.Offset.Y / sourceRange, 0, 1);
        var offset = ratio * targetRange;
        if (Math.Abs(target.Offset.Y - offset) < 0.5)
        {
            return;
        }

        _syncingMarkdownScroll = true;
        try
        {
            target.Offset = new Vector(target.Offset.X, offset);
        }
        finally
        {
            _syncingMarkdownScroll = false;
        }
    }

    /// <summary>分块/文本行被点击：走 VM 的联动选中，四个视图同步高亮。</summary>
    private void OnBlockPressed(object? sender, PointerPressedEventArgs e)
    {
        var id = sender switch
        {
            Control { DataContext: PreviewBlockViewModel block } => block.Id,
            Control { DataContext: PreviewLineViewModel line } => line.Id,
            _ => null
        };

        if (!string.IsNullOrEmpty(id))
        {
            _viewModel?.SelectBlock(id);
        }
    }

    /// <summary>分块拖拽排序：只在头部按下时记录起点，避免和文本框选词抢指针。</summary>
    private void OnBlockHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: PreviewBlockViewModel block }
            || !e.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
        {
            return;
        }

        // 捕获指针：否则快速划出头部区域后收不到 PointerMoved，拖拽起不来。
        if (sender is Control header)
        {
            e.Pointer.Capture(header);
            _dragPointer = e.Pointer;
        }

        _dragSource = block;
        _dragStartArgs = e;
        _dragStartPoint = e.GetPosition(this);
        _isDragging = false;
    }

    private async void OnBlockHeaderMoved(object? sender, PointerEventArgs e)
    {
        if (_isDragging || _dragSource is null || _dragStartArgs is null)
        {
            return;
        }

        if (!e.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
        {
            ResetDrag();
            return;
        }

        var delta = e.GetPosition(this) - _dragStartPoint;
        if (Math.Abs(delta.X) < 6 && Math.Abs(delta.Y) < 6)
        {
            return;
        }

        _isDragging = true;

        // 用标准 Text 格式承载块 id：自定义 application format 在 Avalonia 12 有标识符校验，
        // 不合法会在静态/首次调用时抛 ArgumentException（曾导致打开预览即崩溃）。
        // 落点是否接受只看内部的 _dragSource，外部拖入的文本一律忽略。
        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.CreateText(_dragSource.Id));

        try
        {
            await DragDrop.DoDragDropAsync(_dragStartArgs, transfer, DragDropEffects.Move);
        }
        catch (Exception ex)
        {
            // 拖拽只是便利功能：任何平台异常都只记日志，按钮调整顺序仍然可用。
            Log.Warning(ex, "分块拖拽不可用，已回退到按钮调整顺序");
        }
        finally
        {
            ResetDrag();
            _viewModel?.ClearDropIndicator();
        }
    }

    /// <summary>只是点了一下（没达到拖拽阈值）时释放指针捕获，避免捕获一直挂在这个控件上。</summary>
    private void OnBlockHeaderReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDragging)
        {
            ResetDrag();
        }
    }

    private void OnBlockDragOver(object? sender, DragEventArgs e)
    {
        _dragLeaveTimer?.Stop();
        _dragLeaveTimer = null;

        if (_dragSource is null || sender is not Control control
            || control.DataContext is not PreviewBlockViewModel target)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        // 拖到列表上下边缘时自动滚动：长列表里不用先滚到目标位置再拖。
        UpdateAutoScroll(e.GetPosition(BlockList));

        if (ReferenceEquals(target, _dragSource))
        {
            // 拖到自己身上不显示插入线，也不接受投放。
            _viewModel?.UpdateDropIndicator(null, false);
            e.DragEffects = DragDropEffects.None;
            return;
        }

        var after = e.GetPosition(control).Y > control.Bounds.Height / 2;
        _viewModel?.UpdateDropIndicator(target, after);
        e.DragEffects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void OnBlockDragLeave(object? sender, RoutedEventArgs e)
    {
        // DragLeave 在指针同一卡片内部换子控件时也可能触发。这里延迟一小段时间再清提示，
        // 期间只要收到新的 DragOver 就会取消——否则插入线会随鼠标移动反复显隐（闪烁主因）。
        _dragLeaveTimer?.Stop();
        StopAutoScroll();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _dragLeaveTimer = null;
            _viewModel?.UpdateDropIndicator(null, false);
        };

        _dragLeaveTimer = timer;
        timer.Start();
    }

    private void OnBlockDrop(object? sender, DragEventArgs e)
    {
        var source = _dragSource;
        var target = (sender as Control)?.DataContext as PreviewBlockViewModel;
        var after = sender is Control control
                    && e.GetPosition(control).Y > control.Bounds.Height / 2;

        ResetDrag();

        if (source is not null && target is not null)
        {
            // 拖拽结束会重建列表：同样先把焦点锚到列表，避免焦点随卡片容器一起消失。
            AnchorListFocus();
            PreserveScroll(() => _viewModel?.MoveBlockTo(source, target, after));
        }

        e.Handled = true;
    }

    private void ResetDrag()
    {
        _dragPointer?.Capture(null);
        _dragPointer = null;
        _dragSource = null;
        _dragStartArgs = null;
        _isDragging = false;
        StopAutoScroll();
    }

    /// <summary>指针贴近列表上下边缘时按固定步长滚动，离开边缘即停。</summary>
    private void UpdateAutoScroll(Point positionInList)
    {
        var height = BlockList.Bounds.Height;
        if (height <= 0)
        {
            StopAutoScroll();
            return;
        }

        if (positionInList.Y < AutoScrollEdge)
        {
            StartAutoScroll(-AutoScrollStep);
        }
        else if (positionInList.Y > height - AutoScrollEdge)
        {
            StartAutoScroll(AutoScrollStep);
        }
        else
        {
            StopAutoScroll();
        }
    }

    private void StartAutoScroll(double step)
    {
        _autoScrollStep = step;
        if (_autoScrollTimer is { IsEnabled: true })
        {
            return;
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        timer.Tick += (_, _) =>
        {
            var scroll = BlockList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (scroll is null)
            {
                return;
            }

            var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
            var next = Math.Clamp(scroll.Offset.Y + _autoScrollStep, 0, max);
            if (Math.Abs(next - scroll.Offset.Y) < 0.5)
            {
                return;
            }

            scroll.Offset = new Vector(scroll.Offset.X, next);
        };

        _autoScrollTimer = timer;
        timer.Start();
    }

    private void StopAutoScroll()
    {
        _autoScrollTimer?.Stop();
        _autoScrollTimer = null;
    }

    /// <summary>当前选中块；列表项没选中时用最近点击的卡片兜底（焦点可能在卡片上）。</summary>
    private PreviewBlockViewModel[] SelectedBlocks()
    {
        var selected = BlockList.SelectedItems?.OfType<PreviewBlockViewModel>().ToArray() ?? [];
        if (selected.Length > 0)
        {
            return selected;
        }

        return _viewModel?.ActiveBlockItem is { } active ? [active] : [];
    }

    /// <summary>
    /// 删除选中块（多选批量）。列表重建后把选中项交给最近的剩余块，
    /// 这样连续按 Delete 可以一路清理相邻的错误块。
    /// </summary>
    private bool DeleteSelectedBlocks()
    {
        if (_viewModel is null)
        {
            return false;
        }

        var selected = SelectedBlocks();
        if (selected.Length == 0)
        {
            return false;
        }

        var ordered = BlockList.Items.OfType<PreviewBlockViewModel>().ToList();
        var anchor = ordered.FindIndex(item =>
            selected.Any(target => string.Equals(target.Id, item.Id, StringComparison.Ordinal)));

        // 焦点先锚到列表本身，再删：卡片容器会随重建销毁，事后就收不回焦点了。
        AnchorListFocus();
        PreserveScroll(() => _viewModel.DeleteBlocks(selected));

        var remaining = BlockList.Items.OfType<PreviewBlockViewModel>().ToArray();
        string[] nextIds = remaining.Length == 0
            ? []
            : [remaining[Math.Clamp(anchor, 0, remaining.Length - 1)].Id];

        ReselectBlocks(nextIds);
        return true;
    }

    /// <summary>
    /// 分块列表快捷键：Delete 删除选中块，Ctrl+↑/↓ 移动一位（多选则整组移动，组内顺序不变），
    /// Ctrl+Shift+↑/↓ 移到最前/最后，Ctrl+Z 撤销上一次编辑（顺序调整或删除）。
    /// 焦点在文本框里时一律让给文本框（文本删除、撤销、光标移动优先）。
    /// </summary>
    private void OnBlockListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null || e.Source is TextBox)
        {
            return;
        }

        if (e.Key == Key.Delete && !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (DeleteSelectedBlocks())
            {
                e.Handled = true;
            }

            return;
        }

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            return;
        }

        if (e.Key == Key.Z)
        {
            if (!_viewModel.CanUndoBlockEdit)
            {
                return;
            }

            AnchorListFocus();
            PreserveScroll(() => _viewModel.UndoBlockEditCommand.Execute(null));
            e.Handled = true;
            return;
        }

        if (e.Key is not (Key.Up or Key.Down))
        {
            return;
        }

        var selected = SelectedBlocks();
        if (selected.Length == 0)
        {
            return;
        }

        var ids = selected.Select(item => item.Id).ToArray();
        var moved = false;

        // 先锚定焦点再动列表：卡片容器随后会被重建销毁，焦点挂在容器上就再也收不回来。
        AnchorListFocus();
        PreserveScroll(() => moved = e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            ? _viewModel.MoveBlocksToEdge(selected, e.Key == Key.Up)
            : _viewModel.MoveBlocks(selected, e.Key == Key.Up ? -1 : 1));

        // 列表重建后选中项是新的对象：按 block id 重新选回来（焦点已经锚在列表上，不用再管）。
        if (moved)
        {
            ReselectBlocks(ids);
        }

        e.Handled = true;
    }

    /// <summary>
    /// 把焦点锚在列表控件本身，而不是卡片容器上。
    ///
    /// 卡片容器会随 <c>BlockItems</c> 重建被销毁，焦点一旦挂在容器上就会掉到窗口；
    /// 之后 Ctrl+↑/↓ 不再经过列表的隧道处理，而是被顶层焦点导航接管——表现为焦点跳到标签栏。
    /// 所以必须在触发重建之前调用（容器销毁后收不回来），布局完成后再兜底确认一次。
    /// </summary>
    private void AnchorListFocus()
    {
        BlockList.Focus();

        Dispatcher.UIThread.Post(
            () =>
            {
                // 焦点落在重建后的某个卡片里也算正常：方向键会让列表主动聚焦容器。
                if (!BlockList.IsKeyboardFocusWithin)
                {
                    BlockList.Focus();
                }
            },
            DispatcherPriority.Loaded);
    }

    /// <summary>
    /// 卡片上的顺序/删除按钮：点击会触发列表重建，先把焦点锚到列表本身，
    /// 避免按钮随卡片容器销毁时焦点掉到窗口（随后 Ctrl+↑/↓ 就会跳到标签栏）。
    /// </summary>
    private void OnBlockActionClick(object? sender, RoutedEventArgs e) => AnchorListFocus();

    /// <summary>
    /// 调整顺序会整体重建分块列表，滚动条随之回到顶部；这里在操作前后保存/恢复偏移，
    /// 连续调整时视野不会乱跳。
    /// </summary>
    private void PreserveScroll(Action action)
    {
        var scroll = BlockList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        var offset = scroll?.Offset ?? default;
        action();

        if (scroll is null || offset.Y <= 0)
        {
            return;
        }

        scroll.Offset = offset;

        // 重建后 extent 要等一帧才更新，布局完成后再补一次。
        Dispatcher.UIThread.Post(
            () => scroll.Offset = new Vector(scroll.Offset.X, offset.Y),
            DispatcherPriority.Loaded);
    }

    private void ReselectBlocks(IReadOnlyCollection<string> ids)
    {
        var selection = BlockList.SelectedItems;
        if (selection is null || ids.Count == 0)
        {
            return;
        }

        var wanted = ids.ToHashSet(StringComparer.Ordinal);
        var current = selection.OfType<PreviewBlockViewModel>()
            .Select(item => item.Id)
            .ToHashSet(StringComparer.Ordinal);

        // 列表没重建时选中项本来就是这些：再 Clear/Add 一次会让焦点离开列表项。
        if (wanted.SetEquals(current))
        {
            return;
        }

        selection.Clear();
        foreach (var item in BlockList.Items.OfType<PreviewBlockViewModel>())
        {
            if (wanted.Contains(item.Id))
            {
                selection.Add(item);
            }
        }
    }

    /// <summary>按页面像素坐标重建框选叠加层（规范 §5.2），类型着色、低置信度红色虚线。</summary>
    private void RebuildOverlay()
    {
        OverlayCanvas.Children.Clear();
        _pickBadges.Clear();

        // 叠加层不可见时不建控件：几百个块每次页面切换都重建一遍纯属浪费（切回时 OverlayBlocks 会再通知）。
        if (_viewModel is not { IsOverlayMode: true })
        {
            return;
        }

        foreach (var block in _viewModel.OverlayBlocks)
        {
            var shape = new Rectangle
            {
                Width = block.Width,
                Height = block.Height,
                RadiusX = 3,
                RadiusY = 3,
                StrokeThickness = block.IsActive ? 4 : 2,
                Stroke = block.IsActive ? ActiveBrush : block.IsLowConfidence ? LowBrush : BrushFor(block.Kind),
                Fill = new SolidColorBrush(((SolidColorBrush)BrushFor(block.Kind)).Color, block.IsActive ? 0.16 : 0.06),
                Cursor = new Cursor(StandardCursorType.Hand),
                Tag = block
            };

            if (block.IsLowConfidence)
            {
                shape.StrokeDashArray = [5, 3];
            }
            else if (block.IsUncertain)
            {
                shape.StrokeDashArray = [1, 3];
            }

            ToolTip.SetTip(shape, block.Tooltip);
            shape.PointerPressed += OnOverlayBlockPressed;
            Canvas.SetLeft(shape, block.X);
            Canvas.SetTop(shape, block.Y);
            OverlayCanvas.Children.Add(shape);
        }

        UpdatePickBadges();
    }

    /// <summary>
    /// 刷新点选序号徽标：点选只改编号不改版面，重建整层会让几百个框白闪一次，
    /// 因此按块下标复用已建好的徽标，只改文本与可见性。
    /// </summary>
    private void UpdatePickBadges()
    {
        if (_viewModel is null)
        {
            return;
        }

        foreach (var block in _viewModel.OverlayBlocks)
        {
            var number = _viewModel.PickNumber(block.Index);
            if (_pickBadges.TryGetValue(block.Index, out var badge))
            {
                badge.Text.Text = number?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
                badge.Pill.IsVisible = number is not null;
                continue;
            }

            if (number is null)
            {
                continue;
            }

            badge = CreatePickBadge();
            badge.Text.Text = number.Value.ToString(CultureInfo.CurrentCulture);
            Canvas.SetLeft(badge.Pill, block.X);
            Canvas.SetTop(badge.Pill, block.Y);
            OverlayCanvas.Children.Add(badge.Pill);
            _pickBadges[block.Index] = badge;
        }
    }

    /// <summary>序号徽标：实心强调色小胶囊，压在框左上角，缩放后仍可辨认。</summary>
    private static (Border Pill, TextBlock Text) CreatePickBadge()
    {
        var text = new TextBlock
        {
            // 徽标和框一样落在页面像素坐标系里，会随 Viewbox 缩放；字号偏大些缩小后仍可读。
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Foreground = Brushes.White
        };

        var pill = new Border
        {
            // 叠加层配色本来就是固定调色板（不随主题），徽标沿用同一套强调色。
            Background = ActiveBrush,
            CornerRadius = new CornerRadius(9),
            MinWidth = 18,
            Height = 18,
            Padding = new Thickness(4, 0),
            Child = text
        };

        return (pill, text);
    }

    private void OnOverlayBlockPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Rectangle { Tag: OverlayBlockViewModel block })
        {
            return;
        }

        // 点选模式下点击只排队编号，不改变选中态，避免高亮跟着每次点击跳。
        if (_viewModel is { IsOverlayPickMode: true })
        {
            _viewModel.TogglePick(block.Index);
            return;
        }

        _viewModel?.SelectBlock(block.Id);
    }

    /// <summary>点选序列变化：只刷新徽标，不重建叠加层。</summary>
    private void OnOverlayPicksChanged(object? sender, EventArgs e) => UpdatePickBadges();

    /// <summary>Markdown 编辑失焦即提交（规范 §5.1.1）：解析回写 IR 并重渲染 HTML。</summary>
    private void OnMarkdownLostFocus(object? sender, RoutedEventArgs e) => _viewModel?.CommitMarkdown();

    private static IBrush BrushFor(string kind) => kind switch
    {
        "title" => TitleBrush,
        "table" => TableBrush,
        "formula" => FormulaBrush,
        "list" or "keyvalue" => ListBrush,
        "image" => ImageBrush,
        "code" => CodeBrush,
        "header" or "footer" or "footnote" => AuxBrush,
        _ => DefaultBrush
    };

    /// <summary>加载当前页的位图：图片用源文件、PDF 用逐页渲染的 PNG；两者都没有时只画框选。</summary>
    private void UpdatePageImage()
    {
        var path = _viewModel?.PageImagePath;

        // 空路径不参与去重，否则首次（null == null）会跳过加载状态初始化。
        if (!string.IsNullOrEmpty(path) && string.Equals(_loadedPageImage, path, StringComparison.Ordinal))
        {
            return;
        }

        _loadedPageImage = path;
        _pageBitmap?.Dispose();
        _pageBitmap = null;
        PageImageView.Source = null;
        PageImageView.IsVisible = false;

        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            Log.Information("叠加视图未加载原图：路径 {Path}（为空或文件不存在）", path ?? "(空)");
            return;
        }

        try
        {
            using var stream = File.OpenRead(path);
            _pageBitmap = new Bitmap(stream);
            PageImageView.Source = _pageBitmap;
            PageImageView.IsVisible = true;
            Log.Information(
                "叠加视图已加载原图：{Path}（{Width}×{Height}）",
                path,
                _pageBitmap.PixelSize.Width,
                _pageBitmap.PixelSize.Height);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _pageBitmap = null;
            Log.Error(ex, "叠加视图加载原图失败：{Path}", path);
            _viewModel?.ReportPageImageFailed(ex.Message);
        }
    }

    /// <summary>
    /// 把 HTML 文档送进平台原生 WebView（Windows=WebView2、macOS/iOS=WKWebView、
    /// Linux=WebKitGTK、Android=Android WebView）。控件按需创建，缺失或失败时回退文本预览。
    /// </summary>
    private void NavigateHtml()
    {
        if (_viewModel is null || !_viewModel.IsHtmlMode || string.IsNullOrEmpty(_viewModel.HtmlContent))
        {
            return;
        }

        if (HtmlPreviewSupport.TryGetUnavailableReason(out var reason))
        {
            _viewModel.ReportHtmlUnavailable(reason);
            return;
        }

        var html = _viewModel.HtmlContent;
        if (html.Length > MaxNavigableHtmlLength)
        {
            // WebView2 的 NavigateToString 对内容大小有硬限制，超限会抛 E_INVALIDARG 直接终止进程。
            DiscardWebView();
            _viewModel.ReportHtmlTooLarge();
            return;
        }

        try
        {
            var webView = _webView ?? CreateWebView();
            webView.NavigateToString(html, null);
        }
        catch (Exception ex) when (IsPreviewFailure(ex))
        {
            DiscardWebView();
            _viewModel.ReportHtmlUnavailable(ex.Message);
        }
    }

    private NativeWebView CreateWebView()
    {
        var webView = new NativeWebView();

        // 适配器是异步创建的：创建完成后再送一次 HTML，避免首次导航早于适配器就绪。
        webView.AdapterCreated += (_, _) => NavigateHtml();

        _webView = webView;
        HtmlHost.Content = webView;
        return webView;
    }

    private void DiscardWebView()
    {
        _webView = null;
        HtmlHost.Content = null;
    }

    /// <summary>
    /// 原生 WebView 的可恢复失败：适配器不可用、HTML 超出 <c>NavigateToString</c> 上限（ArgumentException/E_INVALIDARG）等。
    /// 这类异常必须在此吞掉，否则会从适配器创建回调冒到 UI 线程直接终止应用。
    /// </summary>
    private static bool IsPreviewFailure(Exception ex) =>
        ex is InvalidOperationException or PlatformNotSupportedException or NotSupportedException
            or DllNotFoundException or EntryPointNotFoundException or TypeInitializationException
            or ArgumentException or System.Runtime.InteropServices.COMException or AggregateException;
}
