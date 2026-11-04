using System.ComponentModel;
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

    private ResultPreviewViewModel? _viewModel;
    private NativeWebView? _webView;
    private Bitmap? _pageBitmap;
    private string? _loadedPageImage;

    private ScrollViewer? _markdownEditorScroll;
    private ScrollViewer? _markdownPreviewScroll;
    private bool _syncingMarkdownScroll;

    /// <summary>编辑区文本回灌 ViewModel 时置位，避免与 <c>MarkdownContent</c> 变化互相触发。</summary>
    private bool _syncingEditorText;

    public ResultPreviewPage()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;

        // 原生宿主创建失败（透明分层窗口限制等）时立即回退，不留下空白预览区。
        HtmlPreviewSupport.HostFailed += OnHostFailed;

        ConfigureMarkdownEditor();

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

    /// <summary>按页面像素坐标重建框选叠加层（规范 §5.2），类型着色、低置信度红色虚线。</summary>
    private void RebuildOverlay()
    {
        OverlayCanvas.Children.Clear();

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
                Tag = block.Id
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
    }

    private void OnOverlayBlockPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Rectangle { Tag: string id })
        {
            _viewModel?.SelectBlock(id);
        }
    }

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

    /// <summary>页面图只对位图来源可用；PDF 等没有渲染图时只显示框选。</summary>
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
