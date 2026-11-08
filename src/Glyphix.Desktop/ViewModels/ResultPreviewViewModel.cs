using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Glyphix.Core.Domain;
using Glyphix.Core.Contracts;
using Glyphix.Core.Services;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;
using Glyphix.Media.PaddleOcrVl;
using Glyphix.Platform;
using Serilog;
using SkiaSharp;

namespace Glyphix.Desktop.ViewModels;

public sealed record PreviewLineViewModel(
    int Number,
    string Text,
    double Indent,
    string Meta,
    bool IsLowConfidence,
    bool IsActive = false,
    string Id = "");

public sealed record WarningItemViewModel(string Text, bool IsWarning);

public sealed record FormatOption(string Code, string DisplayName);

/// <summary>原图叠加视图里的一个框（坐标为页面像素，交由 Viewbox 等比缩放）。</summary>
public sealed record OverlayBlockViewModel(
    int Index,
    string Id,
    double X,
    double Y,
    double Width,
    double Height,
    bool IsLowConfidence,
    bool IsUncertain,
    bool IsActive,
    string Kind,
    string Tooltip);

/// <summary>分块视图的一行（规范 §5.3）：展示类型/置信度/坐标/来源，文本可编辑回写 IR。</summary>
public sealed class PreviewBlockViewModel : ObservableObject
{
    private readonly Action<PreviewBlockViewModel> _commit;
    private string _text;
    private string _sourceText;
    private bool _isAiSource;
    private bool _isActive;
    private bool _isDropBefore;
    private bool _isDropAfter;
    private string _positionInput = string.Empty;
    private string _positionText = string.Empty;
    private string _positionHint = string.Empty;
    private string _positionConfirmText = string.Empty;
    private int _positionTotal = 1;
    private int _positionCurrent = 1;

    public PreviewBlockViewModel(
        int index,
        string id,
        OcrBlock block,
        string kindText,
        string sourceText,
        string metaText,
        string uncertainText,
        bool isLowConfidence,
        bool isUncertain,
        bool isActive,
        Action<PreviewBlockViewModel> commit,
        Action<PreviewBlockViewModel> moveUp,
        Action<PreviewBlockViewModel> moveDown,
        Action<PreviewBlockViewModel> delete,
        string? originalTextTip = null,
        bool canMoveUp = true,
        bool canMoveDown = true,
        string? uncertainTip = null,
        string? deleteTip = null)
    {
        UncertainText = uncertainText;
        UncertainTip = uncertainTip;
        DeleteTip = deleteTip;
        OriginalTextTip = originalTextTip;
        MoveUpCommand = new RelayCommand(() => moveUp(this), () => canMoveUp);
        MoveDownCommand = new RelayCommand(() => moveDown(this), () => canMoveDown);
        DeleteCommand = new RelayCommand(() => delete(this));
        Index = index;
        Id = id;
        _text = block.Text;
        _sourceText = sourceText;
        _isAiSource = block.Source == OcrBlockSource.Ai;
        _commit = commit;
        KindText = kindText;
        MetaText = metaText;
        IsLowConfidence = isLowConfidence;
        IsUncertain = isUncertain;
        _isActive = isActive;
    }

    /// <summary>块在原始数组中的下标，回写时按它定位。</summary>
    public int Index { get; }

    public string Id { get; }

    public string KindText { get; }

    public string SourceText => _sourceText;

    /// <summary>来源徽标高亮（AI 改写用强调色，其他来源保持弱化灰）。</summary>
    public bool IsAiSource => _isAiSource;

    /// <summary>人工调整阅读顺序：只重编号 ReadingOrder，不改文本与来源。</summary>
    public IRelayCommand MoveUpCommand { get; }

    public IRelayCommand MoveDownCommand { get; }

    /// <summary>删除该块（Delete 键同效）：从结果中移除，Ctrl+Z 可还原。</summary>
    public IRelayCommand DeleteCommand { get; }

    /// <summary>删除按钮的说明：强调可撤销，避免误删后手足无措。</summary>
    public string? DeleteTip { get; }

    /// <summary>序号徽标（如 <c>3/17</c>）：点开可直接跳到第 n 位。</summary>
    public string PositionText => _positionText;

    public string PositionHint => _positionHint;

    public string PositionConfirmText => _positionConfirmText;

    /// <summary>可跳位的块才显示序号按钮；页眉页脚固定不动。</summary>
    public bool CanJump { get; private set; }

    /// <summary>目标位输入框的文本（1 起，含辅助块在内的显示位置）。</summary>
    public string PositionInput
    {
        get => _positionInput;
        set => SetProperty(ref _positionInput, value);
    }

    public IRelayCommand? JumpCommand { get; private set; }

    public IRelayCommand? DecreasePositionCommand { get; private set; }

    public IRelayCommand? IncreasePositionCommand { get; private set; }

    /// <summary>启用「跳到第 n 位」（页眉页脚不启用）。</summary>
    public void EnablePositionJump(
        string positionText,
        string hint,
        string confirmText,
        int position,
        int total,
        Action<PreviewBlockViewModel, int> moveToPosition)
    {
        _positionText = positionText;
        _positionHint = hint;
        _positionConfirmText = confirmText;
        _positionTotal = Math.Max(1, total);
        _positionCurrent = Math.Clamp(position, 1, _positionTotal);
        _positionInput = _positionCurrent.ToString(CultureInfo.CurrentCulture);
        CanJump = true;

        JumpCommand = new RelayCommand(() => moveToPosition(this, ParsePosition()));
        DecreasePositionCommand = new RelayCommand(() => StepPosition(-1));
        IncreasePositionCommand = new RelayCommand(() => StepPosition(1));

        OnPropertyChanged(nameof(PositionText));
        OnPropertyChanged(nameof(PositionHint));
        OnPropertyChanged(nameof(PositionConfirmText));
        OnPropertyChanged(nameof(PositionInput));
        OnPropertyChanged(nameof(CanJump));
        OnPropertyChanged(nameof(JumpCommand));
        OnPropertyChanged(nameof(DecreasePositionCommand));
        OnPropertyChanged(nameof(IncreasePositionCommand));
    }

    /// <summary>步进器：按当前输入值 ±1，越界收敛到 1..总数。</summary>
    private void StepPosition(int delta)
    {
        var next = Math.Clamp(ParsePosition() + delta, 1, _positionTotal);
        PositionInput = next.ToString(CultureInfo.CurrentCulture);
    }

    /// <summary>解析输入框：非法输入回退到原位置，避免把块丢到不存在的位置。</summary>
    private int ParsePosition() =>
        int.TryParse(_positionInput, NumberStyles.Integer, CultureInfo.CurrentCulture, out var value)
            ? Math.Clamp(value, 1, _positionTotal)
            : _positionCurrent;

    /// <summary>拖拽插入提示：显示在本项上方。</summary>
    public bool IsDropBefore
    {
        get => _isDropBefore;
        set => SetProperty(ref _isDropBefore, value);
    }

    /// <summary>拖拽插入提示：显示在本项下方。</summary>
    public bool IsDropAfter
    {
        get => _isDropAfter;
        set => SetProperty(ref _isDropAfter, value);
    }

    public string MetaText { get; }

    public bool IsLowConfidence { get; }

    public bool IsUncertain { get; }

    public string UncertainText { get; }

    /// <summary>「不确定」徽标的说明：它是 AI 标注的复核提示，不是按钮。</summary>
    public string? UncertainTip { get; }

    /// <summary>AI 改写前的原文（设计 §10.1）：仅内存供对照，作为来源徽标的悬浮提示。</summary>
    public string? OriginalTextTip { get; }

    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value))
            {
                _commit(this);
            }
        }
    }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    /// <summary>编辑回写后刷新来源标记（如 OCR → 人工），同步 AI 高亮状态。</summary>
    public void UpdateSource(string sourceText, bool isAiSource)
    {
        if (string.Equals(_sourceText, sourceText, StringComparison.Ordinal))
        {
            return;
        }

        _sourceText = sourceText;
        OnPropertyChanged(nameof(SourceText));

        if (_isAiSource != isAiSource)
        {
            _isAiSource = isAiSource;
            OnPropertyChanged(nameof(IsAiSource));
        }
    }
}

/// <summary>
/// 分块编辑的撤销快照：调整顺序只记当页每块的 ReadingOrder（数组下标不变，文本编辑不受影响），
/// 删除则记整页块快照——块数变了，只能整页还原。
/// </summary>
internal sealed record BlockEditSnapshot(
    int PageNumber,
    int?[]? ReadingOrder = null,
    IReadOnlyList<OcrBlock>? Blocks = null);

/// <summary>
/// 结果预览（设计文档 §11.4）：只读分页预览、低置信度标记、警告卡片与导出。
/// </summary>
public sealed class ResultPreviewViewModel : ViewModelBase
{
    /// <summary>低置信度阈值（规范 §4.4 建议 0.8）。</summary>
    private const double LowConfidenceThreshold = 0.8;

    /// <summary>分块编辑撤销栈深：够覆盖一段连续调整，又不至于无限增长。</summary>
    private const int MaxBlockUndo = 20;

    private static readonly HashSet<string> RasterExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".tif", ".tiff"
    };

    /// <summary>Markdown 图片引用：<c>![alt](path)</c>，alt 可能为空（图片块渲染结果）。</summary>
    private static readonly Regex MarkdownImageRegex = new(
        @"!\[[^\]\r\n]*\]\(([^)\r\n]+)\)",
        RegexOptions.Compiled);

    private readonly IResultStore _store;
    private readonly IExportService _export;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IClipboardService _clipboard;
    private readonly IToastChannel _toasts;
    private readonly ITaskLogService _log;
    private readonly ISettingsStore _settings;
    private readonly IAppPaths _paths;

    private ResultItemViewModel? _selected;
    private int _pageIndex;
    private string _viewMode = "markdown";
    private string _markdownPane = MarkdownPaneModes.Split;
    private string _markdownContent = string.Empty;
    private string _markdownPreviewContent = string.Empty;
    private string _htmlContent = string.Empty;
    private IReadOnlyList<OverlayBlockViewModel> _overlayBlocks = [];
    private bool _isHtmlUnavailable;
    private string _htmlUnavailableText = string.Empty;
    private string? _activeBlockId;
    private PreviewBlockViewModel? _dropTarget;
    private bool _dropAfter;
    private List<BlockEditSnapshot> _blockUndo = [];
    private string? _pageImagePath;
    private string _pageImageHint = string.Empty;
    private string _overlayHint = string.Empty;
    private bool _isOverlayPickMode;

    /// <summary>叠加视图点选排序的暂存序列：存原始数组下标，按点击先后排列，确认后才写回 IR。</summary>
    private readonly List<int> _pickSequence = [];
    private string? _markdownAssetPath;
    private bool _isEstimatedLayout;
    private double _pagePixelWidth = 1000;
    private double _pagePixelHeight = 1414;
    private string _engineText = "—";
    private string _languageText = "—";
    private string _pageCountText = "—";
    private string _durationText = "—";
    private string _confidenceText = "—";
    private string _completedText = "—";
    private FormatOption _selectedFormat;
    private bool _includeCoordinates;
    private bool _includeConfidence = true;
    private bool _mergePages = true;
    private bool _isExporting;

    public ResultPreviewViewModel(
        IResultStore store,
        IExportService export,
        IDialogService dialogs,
        IShellService shell,
        IClipboardService clipboard,
        IToastService toast,
        ITaskLogService log,
        ISettingsStore settings,
        IAppPaths paths,
        ILocalizer localizer)
        : base(localizer)
    {
        _store = store;
        _export = export;
        _dialogs = dialogs;
        _shell = shell;
        _clipboard = clipboard;
        _toasts = toast.CreateChannel();
        _log = log;
        _settings = settings;
        _paths = paths;

        Formats =
        [
            new FormatOption("txt", "TXT"),
            new FormatOption("json", "JSON"),
            new FormatOption("csv", "CSV"),
            new FormatOption("markdown", "Markdown"),
            new FormatOption("html", "HTML"),
            new FormatOption("docx", "Word"),
            new FormatOption("xlsx", "Excel")
        ];

        _selectedFormat = Formats.FirstOrDefault(item =>
            string.Equals(item.Code, settings.Current.LastExportFormat, StringComparison.OrdinalIgnoreCase)) ?? Formats[0];
        _includeCoordinates = settings.Current.ExportIncludeCoordinates;
        _includeConfidence = settings.Current.ExportIncludeConfidence;
        _mergePages = settings.Current.ExportMergePages;

        ExportCommand = new AsyncRelayCommand(ExportAsync);
        CopyCommand = new AsyncRelayCommand(CopyAsync);
        PreviousPageCommand = new RelayCommand(() => PageIndex--);
        NextPageCommand = new RelayCommand(() => PageIndex++);
        OpenResultDirectoryCommand = new AsyncRelayCommand(OpenResultDirectoryAsync);
        ResetExportOptionsCommand = new RelayCommand(ResetExportOptions);
        ResetBlockOrderCommand = new RelayCommand(ResetBlockOrder);
        UndoBlockEditCommand = new RelayCommand(UndoBlockEdit);
        ApplyOverlayPicksCommand = new RelayCommand(ApplyOverlayPicks);
        ClearOverlayPicksCommand = new RelayCommand(ClearPicks);

        store.Added += HandleResultAdded;
        foreach (var item in store.Items)
        {
            Results.Add(new ResultItemViewModel(item, localizer));
        }

        SelectedResult = Results.FirstOrDefault();
    }

    public string Title => L("Result.PageTitle");

    public string Description => L("Result.PageDescription");

    public ObservableCollection<ResultItemViewModel> Results { get; } = [];

    public ObservableCollection<PreviewLineViewModel> Lines { get; } = [];

    /// <summary>
    /// 原图叠加视图的框（当前页）。
    /// 刻意不用 <see cref="ObservableCollection{T}"/>：逐项事件会让视图按 O(n²) 重建
    /// （PaddleOCR-VL 单页可达数百个块，预览会卡死数秒），这里整体替换后只通知一次。
    /// </summary>
    public IReadOnlyList<OverlayBlockViewModel> OverlayBlocks => _overlayBlocks;

    /// <summary>分块视图的行（当前页），可编辑回写 IR。</summary>
    public ObservableCollection<PreviewBlockViewModel> BlockItems { get; } = [];

    public ObservableCollection<WarningItemViewModel> Warnings { get; } = [];

    /// <summary>预览窗口自己的瞬时反馈通道：提示只在本窗口弹出，主窗口不重复显示。</summary>
    public ObservableCollection<ToastMessage> Toasts => _toasts.Messages;

    public IReadOnlyList<FormatOption> Formats { get; }

    public IAsyncRelayCommand ExportCommand { get; }

    /// <summary>复制当前视图（当前页文本或原始 JSON）到剪贴板。</summary>
    public IAsyncRelayCommand CopyCommand { get; }

    public IRelayCommand PreviousPageCommand { get; }

    public IRelayCommand NextPageCommand { get; }

    public IAsyncRelayCommand OpenResultDirectoryCommand { get; }

    /// <summary>把导出选项恢复为默认值（不含坐标、含置信度、合并多页）。</summary>
    public IRelayCommand ResetExportOptionsCommand { get; }

    /// <summary>按 bbox 重排本页顺序（撤销人工调整）。</summary>
    public IRelayCommand ResetBlockOrderCommand { get; }

    /// <summary>撤销上一次分块编辑（Ctrl+Z）：顺序调整只回退顺序，删除则整页还原。</summary>
    public IRelayCommand UndoBlockEditCommand { get; }

    /// <summary>确认点选顺序：把暂存的点击序列一次性写回阅读顺序。</summary>
    public IRelayCommand ApplyOverlayPicksCommand { get; }

    /// <summary>清空本次点选（未确认前可反复重来）。</summary>
    public IRelayCommand ClearOverlayPicksCommand { get; }

    public bool CanUndoBlockEdit => _blockUndo.Count > 0;

    /// <summary>点选序号变化时通知视图刷新框上的徽标（不重建整层控件）。</summary>
    public event EventHandler? OverlayPicksChanged;

    public ResultItemViewModel? SelectedResult
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                _pageIndex = 0;
                ClearBlockUndo();
                RefreshPreview();
            }
        }
    }

    public bool HasSelection => SelectedResult is not null;

    public bool IsEmpty => Results.Count == 0;

    /// <summary>当前预览的文件名；窗口标题栏与页头用它标识“这一条结果”。</summary>
    public string CurrentFileName => SelectedResult?.FileName ?? string.Empty;

    /// <summary>当前预览的摘要（引擎 · 耗时 · 完成时间）。</summary>
    public string CurrentSummary => SelectedResult?.Subtitle ?? string.Empty;

    public int PageIndex
    {
        get => _pageIndex;
        set
        {
            if (!HasSelection)
            {
                return;
            }

            var clamped = Math.Clamp(value, 0, Math.Max(0, SelectedResult!.Record.Result.Pages.Count - 1));
            if (SetProperty(ref _pageIndex, clamped))
            {
                ClearBlockUndo();
                OnPropertyChanged(nameof(PageLabel));
                OnPropertyChanged(nameof(CanPrevious));
                OnPropertyChanged(nameof(CanNext));
                RefreshPageViews();
            }
        }
    }

    public string PageLabel => F("Result.PageNav", PageIndex + 1, SelectedResult?.Record.Result.Pages.Count ?? 0);

    public string PreviousPageLabel => L("Result.PagePrev");

    public string NextPageLabel => L("Result.PageNext");

    /// <summary>
    /// 多页结果（PDF 逐页识别、多帧 TIFF）才显示页码切换：单页结果不占标题栏位置。
    /// HTML 视图整篇合排，也不需要翻页。
    /// </summary>
    public bool ShowPageNavigation =>
        ShowPageNav && (SelectedResult?.Record.Result.Pages.Count ?? 0) > 1;

    public bool CanPrevious => PageIndex > 0 && HasSelection;

    public bool CanNext => HasSelection && PageIndex < (SelectedResult?.Record.Result.Pages.Count ?? 0) - 1;

    /// <summary>结构化 Markdown（默认视图，可编辑；规范 §5.1.1）。</summary>
    public bool IsMarkdownMode
    {
        get => _viewMode == "markdown";
        set
        {
            if (value)
            {
                SetViewMode("markdown");
            }
        }
    }

    /// <summary>Markdown 视图只看编辑区（左栏铺满）。</summary>
    public bool IsMarkdownEditPane
    {
        get => _markdownPane == MarkdownPaneModes.Edit;
        set
        {
            if (value)
            {
                SetMarkdownPane(MarkdownPaneModes.Edit);
            }
        }
    }

    /// <summary>Markdown 视图只看渲染结果（右栏铺满）。</summary>
    public bool IsMarkdownPreviewPane
    {
        get => _markdownPane == MarkdownPaneModes.Preview;
        set
        {
            if (value)
            {
                SetMarkdownPane(MarkdownPaneModes.Preview);
            }
        }
    }

    /// <summary>Markdown 视图编辑 / 预览分栏同显（默认）。</summary>
    public bool IsMarkdownSplitPane
    {
        get => _markdownPane == MarkdownPaneModes.Split;
        set
        {
            if (value)
            {
                SetMarkdownPane(MarkdownPaneModes.Split);
            }
        }
    }

    public bool ShowsMarkdownEditor => _markdownPane != MarkdownPaneModes.Preview;

    public bool ShowsMarkdownPreview => _markdownPane != MarkdownPaneModes.Edit;

    public bool ShowsMarkdownSplitDivider => _markdownPane == MarkdownPaneModes.Split;

    /// <summary>编辑区占 5 列还是 1 列（仅编辑时铺满）。</summary>
    public int MarkdownEditorColumnSpan => _markdownPane == MarkdownPaneModes.Edit ? 5 : 1;

    /// <summary>预览区起始列：仅预览时从第 0 列开始铺满，分栏时落在右侧第 4 列。</summary>
    public int MarkdownPreviewColumn => _markdownPane == MarkdownPaneModes.Preview ? 0 : 4;

    public int MarkdownPreviewColumnSpan => _markdownPane == MarkdownPaneModes.Preview ? 5 : 1;

    /// <summary>结构化 HTML（只读，由 Markdown 渲染；规范 §5.1.2）。</summary>
    public bool IsHtmlMode
    {
        get => _viewMode == "html";
        set
        {
            if (value)
            {
                SetViewMode("html");
            }
        }
    }

    /// <summary>文本/原文共用行列表；HTML 走 WebView，叠加与分块各有专用视图。</summary>
    public bool IsLineMode => _viewMode is "text" or "raw";

    /// <summary>原图 + 框选叠加（规范 §5.2）。</summary>
    public bool IsOverlayMode
    {
        get => _viewMode == "overlay";
        set
        {
            if (value)
            {
                SetViewMode("overlay");
            }
        }
    }

    /// <summary>分块文本（规范 §5.3），可编辑回写 IR。</summary>
    public bool IsBlocksMode
    {
        get => _viewMode == "blocks";
        set
        {
            if (value)
            {
                SetViewMode("blocks");
            }
        }
    }

    /// <summary>HTML 预览是整篇文档视图，翻页按钮对其余视图（含按页编辑的 Markdown）才有意义。</summary>
    public bool ShowPageNav => !IsHtmlMode;

    /// <summary>叠加视图的画布宽（页面像素坐标），由 Viewbox 等比缩放。</summary>
    public double PagePixelWidth
    {
        get => _pagePixelWidth;
        private set => SetProperty(ref _pagePixelWidth, value);
    }

    public double PagePixelHeight
    {
        get => _pagePixelHeight;
        private set => SetProperty(ref _pagePixelHeight, value);
    }

    /// <summary>可用的页面图路径；PDF 等无位图来源时为 null，此时只显示框选。</summary>
    public string? PageImagePath
    {
        get => _pageImagePath;
        private set
        {
            if (SetProperty(ref _pageImagePath, value))
            {
                OnPropertyChanged(nameof(HasPageImage));
            }
        }
    }

    public bool HasPageImage => !string.IsNullOrEmpty(_pageImagePath);

    /// <summary>图片块裁图目录：作为 Markdown 预览的 <c>AssetPathRoot</c>，HTML 渲染时同目录转 data URI。</summary>
    public string? MarkdownAssetPath
    {
        get => _markdownAssetPath;
        private set => SetProperty(ref _markdownAssetPath, value);
    }

    /// <summary>页面图缺失的原因（文件缺失 / 非位图 / 解码失败），用于叠加视图提示。</summary>
    public string PageImageHint
    {
        get => _pageImageHint;
        private set
        {
            if (SetProperty(ref _pageImageHint, value))
            {
                UpdateOverlayHint();
            }
        }
    }

    /// <summary>该引擎不返回真实坐标时，框按阅读顺序估算。</summary>
    public bool IsEstimatedLayout
    {
        get => _isEstimatedLayout;
        private set
        {
            if (SetProperty(ref _isEstimatedLayout, value))
            {
                UpdateOverlayHint();
            }
        }
    }

    /// <summary>叠加视图顶部的说明（缺图原因 / 估算版面提示）。</summary>
    public string OverlayHint
    {
        get => _overlayHint;
        private set
        {
            if (SetProperty(ref _overlayHint, value))
            {
                OnPropertyChanged(nameof(HasOverlayHint));
            }
        }
    }

    public bool HasOverlayHint => _overlayHint.Length > 0;

    /// <summary>
    /// 叠加视图「点选排序」：依次点击原图上的正文块，按点击先后暂存编号，点完一次性确认。
    /// 暂存期不写回 IR——逐次写回会让分块列表在每点一下时整体重建。
    /// </summary>
    public bool IsOverlayPickMode
    {
        get => _isOverlayPickMode;
        set
        {
            if (!SetProperty(ref _isOverlayPickMode, value))
            {
                return;
            }

            if (value)
            {
                OnPropertyChanged(nameof(OverlayPickCountText));
            }
            else
            {
                // 关闭开关即放弃未确认的点选：不留下“看不见但还生效”的编号。
                ClearPicks();
            }
        }
    }

    public string OverlayPickModeText => L("Result.Overlay.PickMode");

    public string OverlayPickHint => L("Result.Overlay.PickHint");

    public string OverlayPickCountText =>
        F("Result.Overlay.PickCount", _pickSequence.Count, PickableBlockCount);

    public string OverlayPickApplyText => L("Result.Overlay.PickApply");

    public string OverlayPickClearText => L("Result.Overlay.PickClear");

    public bool HasOverlayPicks => _pickSequence.Count > 0;

    /// <summary>本页可点选的正文块数（页眉页脚脚注固定首尾，不参与点选）。</summary>
    private int PickableBlockCount =>
        CurrentPage?.Blocks.Count(block => !OcrBlockOrdering.IsAuxiliary(block)) ?? 0;

    /// <summary>块在本次点选序列中的序号（1 起）；未点选时为 null。</summary>
    public int? PickNumber(int blockIndex)
    {
        var position = _pickSequence.IndexOf(blockIndex);
        return position < 0 ? null : position + 1;
    }

    /// <summary>点击叠加框：加入/取消点选。辅助块固定首尾，点了不产生编号。</summary>
    public void TogglePick(int blockIndex)
    {
        var page = CurrentPage;
        if (page is null
            || blockIndex < 0
            || blockIndex >= page.Blocks.Count
            || OcrBlockOrdering.IsAuxiliary(page.Blocks[blockIndex]))
        {
            return;
        }

        var position = _pickSequence.IndexOf(blockIndex);
        if (position >= 0)
        {
            _pickSequence.RemoveAt(position);
        }
        else
        {
            _pickSequence.Add(blockIndex);
        }

        RaisePicksChanged();
    }

    /// <summary>确认点选：按点击顺序一次性重排（可 Ctrl+Z 撤销）。</summary>
    private void ApplyOverlayPicks()
    {
        var record = SelectedResult?.Record;
        var page = CurrentPage;
        if (record is null || page is null || _pickSequence.Count == 0)
        {
            return;
        }

        var blocks = OcrBlockOrdering.SetSequence(page.Blocks, _pickSequence);
        ClearPicks();
        if (ReferenceEquals(blocks, page.Blocks))
        {
            return;
        }

        ApplyBlockOrder(record, page, blocks, "点选调整", 0);
    }

    private void ClearPicks()
    {
        if (_pickSequence.Count == 0)
        {
            return;
        }

        _pickSequence.Clear();
        RaisePicksChanged();
    }

    private void RaisePicksChanged()
    {
        OnPropertyChanged(nameof(HasOverlayPicks));
        OnPropertyChanged(nameof(OverlayPickCountText));
        OverlayPicksChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>视图层解码页面图失败时回报原因。</summary>
    public void ReportPageImageFailed(string detail)
    {
        PageImageHint = F("Result.Overlay.NoImageLoadFailed", detail);
        PageImagePath = null;
    }

    private void UpdateOverlayHint()
    {
        var parts = new List<string>(2);
        if (!string.IsNullOrEmpty(_pageImageHint))
        {
            parts.Add(_pageImageHint);
        }

        if (_isEstimatedLayout)
        {
            parts.Add(L("Result.Overlay.EstimatedHint"));
        }

        OverlayHint = string.Join('\n', parts);
    }

    /// <summary>当前页的结构化 Markdown（默认视图的编辑源；规范 §5.1.1）。</summary>
    public string MarkdownContent
    {
        get => _markdownContent;
        set
        {
            if (SetProperty(ref _markdownContent, value))
            {
                RefreshMarkdownPreview();
            }
        }
    }

    /// <summary>
    /// 渲染区专用 Markdown：图片引用替换成裁图的绝对路径。
    /// 相对文件名只能配 <c>AssetPathRoot</c> 解析，而控件按原始 URL 缓存解析结果，
    /// 一旦根目录尚未就绪（或不同页出现同名裁图）就会长期停留在占位图上，
    /// 因此渲染侧直接给绝对路径；编辑区与导出仍保持相对文件名。
    /// </summary>
    public string MarkdownPreviewContent
    {
        get => _markdownPreviewContent;
        private set => SetProperty(ref _markdownPreviewContent, value);
    }

    /// <summary>当前结果的 HTML 预览文档：由 Markdown 渲染，只读（规范 §5.1.2）。</summary>
    public string HtmlContent
    {
        get => _htmlContent;
        private set => SetProperty(ref _htmlContent, value);
    }

    /// <summary>正文里的图片引用换成裁图的绝对路径；找不到文件的引用保持原样。</summary>
    private void RefreshMarkdownPreview()
    {
        var page = CurrentPage;
        MarkdownPreviewContent = page is null
            ? _markdownContent
            : ReplaceImageReferences(_markdownContent, page.Blocks, MarkdownAssetPath);
    }

    /// <summary>
    /// 把 <c>![](文件名)</c> 换成裁图绝对路径：渲染区不依赖 <c>AssetPathRoot</c> 的时序，
    /// 不同页面出现同名裁图时也不会命中控件按 URL 建立的图片缓存。
    /// </summary>
    internal static string ReplaceImageReferences(
        string markdown,
        IReadOnlyList<OcrBlock> blocks,
        string? assetRoot)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            return markdown;
        }

        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var block in blocks)
        {
            if (block.Kind != OcrBlockKind.Image || string.IsNullOrWhiteSpace(block.ImagePath))
            {
                continue;
            }

            var full = block.ImagePath;
            if (!Path.IsPathRooted(full))
            {
                if (string.IsNullOrWhiteSpace(assetRoot))
                {
                    continue;
                }

                full = Path.Combine(assetRoot, full);
            }

            if (File.Exists(full))
            {
                byName[Path.GetFileName(full)] = full.Replace('\\', '/');
            }
        }

        if (byName.Count == 0)
        {
            return markdown;
        }

        return MarkdownImageRegex.Replace(markdown, match =>
        {
            var reference = match.Groups[1].Value.Trim();
            if (reference.Length == 0
                || reference.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                || reference.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                || reference.StartsWith("avares://", StringComparison.OrdinalIgnoreCase))
            {
                return match.Value;
            }

            return byName.TryGetValue(Path.GetFileName(reference), out var absolute)
                ? $"![]({absolute})"
                : match.Value;
        });
    }

    public bool IsHtmlUnavailable
    {
        get => _isHtmlUnavailable;
        private set => SetProperty(ref _isHtmlUnavailable, value);
    }

    public string HtmlUnavailableText
    {
        get => _htmlUnavailableText;
        private set => SetProperty(ref _htmlUnavailableText, value);
    }

    public bool IsTextMode
    {
        get => _viewMode == "text";
        set
        {
            if (value)
            {
                SetViewMode("text");
            }
        }
    }

    public bool IsRawMode
    {
        get => _viewMode == "raw";
        set
        {
            if (value)
            {
                SetViewMode("raw");
            }
        }
    }

    public string EngineText
    {
        get => _engineText;
        private set => SetProperty(ref _engineText, value);
    }

    public string LanguageText
    {
        get => _languageText;
        private set => SetProperty(ref _languageText, value);
    }

    public string PageCountText
    {
        get => _pageCountText;
        private set => SetProperty(ref _pageCountText, value);
    }

    public string DurationText
    {
        get => _durationText;
        private set => SetProperty(ref _durationText, value);
    }

    public string ConfidenceText
    {
        get => _confidenceText;
        private set => SetProperty(ref _confidenceText, value);
    }

    public string CompletedText
    {
        get => _completedText;
        private set => SetProperty(ref _completedText, value);
    }

    public FormatOption SelectedFormat
    {
        get => _selectedFormat;
        set
        {
            // 格式下拉只负责选择并记住，导出由标题栏的导出按钮触发（避免选错格式就弹保存框）。
            if (value is null || ReferenceEquals(value, _selectedFormat))
            {
                return;
            }

            if (SetProperty(ref _selectedFormat, value))
            {
                _settings.Current.LastExportFormat = value.Code;
                _settings.Save();
            }
        }
    }

    public bool IncludeCoordinates
    {
        get => _includeCoordinates;
        set
        {
            if (SetProperty(ref _includeCoordinates, value))
            {
                PersistExportOptions();
            }
        }
    }

    public bool IncludeConfidence
    {
        get => _includeConfidence;
        set
        {
            if (SetProperty(ref _includeConfidence, value))
            {
                PersistExportOptions();
            }
        }
    }

    public bool MergePages
    {
        get => _mergePages;
        set
        {
            if (SetProperty(ref _mergePages, value))
            {
                PersistExportOptions();
            }
        }
    }

    public bool IsExporting
    {
        get => _isExporting;
        private set
        {
            if (SetProperty(ref _isExporting, value))
            {
                OnPropertyChanged(nameof(CanExport));
            }
        }
    }

    public bool CanExport => HasSelection && !IsExporting;

    public bool CanCopy => HasSelection;

    public string EmptyHint => L("Result.Empty");

    public bool HasWarnings => Warnings.Count > 0;

    public string ListTitle => L("Result.List.Title");

    public string MarkdownModeLabel => L("Result.Mode.Markdown");

    /// <summary>编辑区提示：分栏时提右侧实时预览，单栏编辑时只提写回规则。</summary>
    public string MarkdownEditHint => _markdownPane == MarkdownPaneModes.Edit
        ? L("Result.Markdown.EditHint.Only")
        : L("Result.Markdown.EditHint");

    public string MarkdownEditPaneLabel => L("Result.Markdown.Pane.Edit");

    public string MarkdownPreviewPaneLabel => L("Result.Markdown.Pane.Preview");

    public string MarkdownSplitPaneLabel => L("Result.Markdown.Pane.Split");

    public string HtmlModeLabel => L("Result.Mode.Html");

    public string OverlayModeLabel => L("Result.Mode.Overlay");

    public string TextModeLabel => L("Result.Mode.Text");

    public string BlocksModeLabel => L("Result.Mode.Blocks");

    public string RawModeLabel => L("Result.Mode.Raw");

    public string BlockEditHint => L("Result.Block.EditHint");

    /// <summary>按 bbox 重排本页顺序，撤销人工调整。</summary>
    public string ResetBlockOrderText => L("Result.Block.ResetOrder");

    public string UndoBlockEditText => L("Result.Block.Undo");

    /// <summary>删除按钮/快捷键的说明：删除后可用 Ctrl+Z 还原。</summary>
    public string DeleteBlockTip => L("Result.Block.DeleteTip");

    public string InfoTitle => L("Result.Info.Title");

    public string InfoEngineLabel => L("Result.Info.Engine");

    public string InfoLanguageLabel => L("Result.Info.Language");

    public string InfoPagesLabel => L("Result.Info.Pages");

    public string InfoDurationLabel => L("Result.Info.Duration");

    public string InfoConfidenceLabel => L("Result.Info.Confidence");

    public string InfoCompletedLabel => L("Result.Info.Completed");

    public string WarningsTitle => F("Result.Warnings", Warnings.Count);

    public string ExportTitle => L("Result.Export.Title");

    public string ExportLabel => L("Result.Action.Export");

    public string CopyLabel => L("Result.Action.Copy");

    public string OpenOutputLabel => L("Result.Action.OpenOutputDirectory");

    public string CoordinatesLabel => L("Result.Export.Coordinates");

    public string ConfidenceLabel => L("Result.Export.Confidence");

    public string MergePagesLabel => L("Result.Export.MergePages");

    public string FormatLabel => L("Result.Export.Format");

    public string ExportOptionsTitle => L("Result.Export.Options");

    public string ExportOptionsResetLabel => L("Result.Export.Options.Reset");

    /// <summary>选项按钮提示：把当前三项状态汇总成一句话，避免选项藏在浮层里被遗忘。</summary>
    public string ExportOptionsTooltip => F("Result.Export.Options.Tooltip", BuildExportOptionsSummary());

    /// <summary>选项偏离默认值时在按钮上显示小圆点。</summary>
    public bool HasCustomExportOptions => _includeCoordinates || !_includeConfidence || !_mergePages;

    public void Select(ResultRecord record)
    {
        var item = Results.FirstOrDefault(result => ReferenceEquals(result.Record, record));
        if (item is null)
        {
            item = new ResultItemViewModel(record, Localizer);
            Results.Insert(0, item);
        }

        if (ReferenceEquals(_selected, item))
        {
            // 复用窗口打开同一条结果时 SetProperty 不会触发刷新，这里强制重算。
            RefreshPreview();
            return;
        }

        SelectedResult = item;
    }

    private void HandleResultAdded(object? sender, ResultRecord record)
    {
        if (Results.Any(item => ReferenceEquals(item.Record, record)))
        {
            return;
        }

        var item = new ResultItemViewModel(record, Localizer);
        Results.Insert(0, item);
        OnPropertyChanged(nameof(IsEmpty));

        if (SelectedResult is null)
        {
            SelectedResult = item;
        }
    }

    private void SetViewMode(string mode)
    {
        if (string.Equals(_viewMode, mode, StringComparison.Ordinal))
        {
            return;
        }

        _viewMode = mode;
        OnPropertyChanged(nameof(IsMarkdownMode));
        OnPropertyChanged(nameof(IsHtmlMode));
        OnPropertyChanged(nameof(IsOverlayMode));
        OnPropertyChanged(nameof(IsTextMode));
        OnPropertyChanged(nameof(IsBlocksMode));
        OnPropertyChanged(nameof(IsRawMode));
        OnPropertyChanged(nameof(IsLineMode));
        OnPropertyChanged(nameof(ShowPageNav));
        OnPropertyChanged(nameof(ShowPageNavigation));
        RefreshPageViews();
    }

    /// <summary>Markdown 视图的三种显示方式。</summary>
    private static class MarkdownPaneModes
    {
        public const string Edit = "edit";
        public const string Preview = "preview";
        public const string Split = "split";
    }

    /// <summary>切换编辑 / 预览 / 分栏；只改布局可见性与列跨度，不动编辑内容。</summary>
    private void SetMarkdownPane(string mode)
    {
        if (string.Equals(_markdownPane, mode, StringComparison.Ordinal))
        {
            return;
        }

        _markdownPane = mode;
        OnPropertyChanged(nameof(IsMarkdownEditPane));
        OnPropertyChanged(nameof(IsMarkdownPreviewPane));
        OnPropertyChanged(nameof(IsMarkdownSplitPane));
        OnPropertyChanged(nameof(ShowsMarkdownEditor));
        OnPropertyChanged(nameof(ShowsMarkdownPreview));
        OnPropertyChanged(nameof(ShowsMarkdownSplitDivider));
        OnPropertyChanged(nameof(MarkdownEditHint));
        OnPropertyChanged(nameof(MarkdownEditorColumnSpan));
        OnPropertyChanged(nameof(MarkdownPreviewColumn));
        OnPropertyChanged(nameof(MarkdownPreviewColumnSpan));
    }

    /// <summary>HTML 超出 WebView 的 <c>NavigateToString</c> 上限时调用：跳过预览并给出提示。</summary>
    public void ReportHtmlTooLarge() => MarkHtmlUnavailable(L("Result.Html.TooLarge"));

    /// <summary>视图层探测到原生 WebView 不可用时调用：给出提示并回退到文本预览。</summary>
    public void ReportHtmlUnavailable(string? reason) =>
        MarkHtmlUnavailable(string.IsNullOrWhiteSpace(reason)
            ? L("Result.Html.Unavailable")
            : F("Result.Html.UnavailableReason", reason));

    /// <summary>HTML 视图不可用：换用给定的提示文案，并从 HTML 视图回退到文本预览。</summary>
    private void MarkHtmlUnavailable(string text)
    {
        IsHtmlUnavailable = true;
        HtmlUnavailableText = text;

        if (IsHtmlMode)
        {
            SetViewMode("text");
        }
    }

    private void RefreshPreview()
    {
        var record = SelectedResult?.Record;
        Lines.Clear();
        Warnings.Clear();
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CurrentFileName));
        OnPropertyChanged(nameof(CurrentSummary));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanPrevious));
        OnPropertyChanged(nameof(CanNext));
        OnPropertyChanged(nameof(PageLabel));
        OnPropertyChanged(nameof(ShowPageNavigation));

        if (record is null)
        {
            EngineText = "—";
            LanguageText = "—";
            PageCountText = "—";
            DurationText = "—";
            ConfidenceText = "—";
            CompletedText = "—";
            MarkdownContent = string.Empty;
            HtmlContent = string.Empty;
            ClearPicks();
            SetOverlayBlocks([]);
            BlockItems.Clear();
            PageImagePath = null;
            _activeBlockId = null;
            return;
        }

        EngineText = record.EngineName;
        LanguageText = LanguageNames.Display(record.Language, Localizer);
        PageCountText = record.Result.Pages.Count.ToString(CultureInfo.InvariantCulture);
        DurationText = UiFormat.Duration(record.Result.Duration);
        ConfidenceText = record.Result.AverageConfidence is { } confidence
            ? confidence.ToString("P1", CultureInfo.CurrentCulture)
            : "—";
        CompletedText = record.CompletedAt.ToString("HH:mm:ss", CultureInfo.CurrentCulture);

        // 换结果时清空联动选中态，随后统一刷新各视图（含 Markdown 与 HTML）。
        _activeBlockId = null;
        UpdatePageMetrics(record);

        foreach (var warning in record.Result.Warnings)
        {
            Warnings.Add(new WarningItemViewModel(
                warning.PageNumber is { } page
                    ? F(warning.MessageKey, page)
                    : L(warning.MessageKey),
                warning.Level >= OcrWarningLevel.Warning));
        }

        // 引擎已按页报过低置信度时不再重复提示（演示引擎的 DEMO_0002 即属此类）。
        var reportedPages = record.Result.Warnings
            .Where(warning => warning.PageNumber is { } page
                              && string.Equals(warning.MessageKey, "Result.Warning.LowConfidence", StringComparison.Ordinal))
            .Select(warning => warning.PageNumber!.Value)
            .ToHashSet();

        foreach (var pageNumber in record.Result.Pages
                     .Where(page => page.Blocks.Any(block => block.Confidence is { } value && value < LowConfidenceThreshold))
                     .Select(page => page.PageNumber)
                     .Where(pageNumber => !reportedPages.Contains(pageNumber))
                     .Distinct())
        {
            Warnings.Add(new WarningItemViewModel(F("Result.Warning.LowConfidence", pageNumber), true));
        }

        RefreshPageViews();
        OnPropertyChanged(nameof(WarningsTitle));
        OnPropertyChanged(nameof(HasWarnings));
    }

    /// <summary>
    /// 结构化 HTML 只读视图（规范 §5.1.2）：整篇 Markdown 经统一渲染器转成 HTML，
    /// 与 HTML 导出共用 <see cref="MarkdownHtmlRenderer.RenderDocument"/>。
    /// </summary>
    private string BuildHtml(ResultRecord record)
    {
        // 本地存在 KaTeX 资源时注入公式渲染脚本；脚本与内联图片共享 WebView 的 HTML 大小上限，
        // 因此按脚本长度扣减图片预算，避免超限后 HTML 视图整块回退。
        var mathScript = KaTeXAssets.Script;
        return MarkdownHtmlRenderer.RenderDocument(
            ResultMarkdownRenderer.Render(record.Result, MarkdownOptions()),
            new HtmlRenderOptions
            {
                // 预览窗标题栏已经显示文件名，正文不再重复一遍文档头（导出仍带标题）。
                Title = string.Empty,
                // 应用内强制主题时覆盖系统的 prefers-color-scheme，避免预览与应用配色不一致。
                Theme = _settings.Current.Theme switch
                {
                    "Dark" => HtmlPreviewTheme.Dark,
                    "Light" => HtmlPreviewTheme.Light,
                    _ => HtmlPreviewTheme.System
                },
                BodyScriptHtml = mathScript,
                InlineImageBudget = Math.Max(
                    0,
                    MarkdownHtmlRenderer.DefaultInlineImageBudget - (mathScript?.Length ?? 0))
            },
            MarkdownAssetPath);
    }

    private MarkdownRenderOptions MarkdownOptions() => new()
    {
        PageHeadingFormat = L("Result.Html.PageHeading"),
        // 预览用相对文件名 + AssetPathRoot；导出仍可传 null 走绝对路径。
        ImagePathFormatter = path => Path.GetFileName(path)
    };

    /// <summary>当前页的 Markdown（默认视图内容）；无选中结果时为空。</summary>
    private string BuildMarkdownPage() =>
        CurrentPage is { } page ? ResultMarkdownRenderer.RenderPage(page, MarkdownOptions()) : string.Empty;

    /// <summary>当前页；页码越界或未选中结果时为 null。</summary>
    private OcrPage? CurrentPage => SelectedResult?.Record.Result.Pages.ElementAtOrDefault(PageIndex);

    /// <summary>刷新预览视图（规范 §5）：Markdown 编辑区、行列表、分块、叠加与 HTML。</summary>
    private void RefreshPageViews()
    {
        if (SelectedResult is { } record)
        {
            UpdatePageMetrics(record.Record);
            EnsureBlockCrops(record.Record);
        }

        // 换页/换结果时放弃未确认的点选：暂存的是本页的数组下标，跨页即失效。
        ClearPicks();

        MarkdownContent = BuildMarkdownPage();
        RefreshLines();
        RefreshBlocks();
        RefreshOverlay();

        // HTML 是全量文档渲染（含图片 base64 内联），只在真正查看 HTML 视图时才构建：
        // 几百个块的结果打开预览时，这一步是纯浪费。
        if (IsHtmlMode && SelectedResult is { } item)
        {
            HtmlContent = BuildHtml(item.Record);
        }

        OnPropertyChanged(nameof(PageLabel));
        OnPropertyChanged(nameof(CanPrevious));
        OnPropertyChanged(nameof(CanNext));
        OnPropertyChanged(nameof(CanCopy));
    }

    /// <summary>页面像素尺寸与来源图；没有位图时只显示框选。</summary>
    private void UpdatePageMetrics(ResultRecord record)
    {
        var page = record.Result.Pages.ElementAtOrDefault(PageIndex);
        PagePixelWidth = page is { Width: > 0 } ? page.Width : 1000;
        PagePixelHeight = page is { Height: > 0 } ? page.Height : 1414;
        PageImagePath = ResolvePageImage(record, page);

        PageImageHint = PageImagePath is not null
            ? string.Empty
            : File.Exists(record.SourcePath)
                ? F("Result.Overlay.NoImageFormat", Path.GetExtension(record.SourcePath).TrimStart('.').ToLowerInvariant())
                : L("Result.Overlay.NoImageMissing");

        Log.Information(
            "结果页度量：第 {Page} 页，页面 {Width}×{Height}，块数 {Blocks}，原图 {Image}，来源 {Source}",
            PageIndex + 1,
            PagePixelWidth,
            PagePixelHeight,
            page?.Blocks.Count ?? 0,
            PageImagePath ?? "(无)",
            record.SourcePath);
    }

    /// <summary>
    /// 当前页的位图：PDF 用逐页渲染出的 PNG（<see cref="OcrPage.ImagePath"/>），
    /// 位图来源直接用源文件；两者都没有时返回 null，叠加视图只画框。
    /// </summary>
    private static string? ResolvePageImage(ResultRecord record, OcrPage? page)
    {
        if (page?.ImagePath is { Length: > 0 } rendered && File.Exists(rendered))
        {
            return rendered;
        }

        return File.Exists(record.SourcePath) && RasterExtensions.Contains(Path.GetExtension(record.SourcePath))
            ? record.SourcePath
            : null;
    }

    /// <summary>
    /// 为图片块生成裁图（规范 §3.3 <c>imagePath</c>）：按 bbox 从页面原图裁剪到缓存目录并回填 IR，
    /// 让 Markdown / HTML 预览显示真实图片，而不是「[图片]」占位。
    /// </summary>
    private void EnsureBlockCrops(ResultRecord record)
    {
        var page = record.Result.Pages.ElementAtOrDefault(PageIndex);
        if (page is null)
        {
            MarkdownAssetPath = null;
            return;
        }

        var directory = CropDirectory(record);
        MarkdownAssetPath = directory;

        var source = ResolvePageImage(record, page);
        var pending = page.Blocks
            .Select((block, index) => (Block: block, Index: index))
            .Where(pair => pair.Block.Kind == OcrBlockKind.Image)
            .Where(pair => string.IsNullOrWhiteSpace(pair.Block.ImagePath) || !File.Exists(pair.Block.ImagePath))
            .ToList();

        if (source is null || pending.Count == 0)
        {
            return;
        }

        using var bitmap = SKBitmap.Decode(source);
        if (bitmap is null)
        {
            Log.Warning("图片块裁图失败：无法解码页面图 {Source}", source);
            return;
        }

        Directory.CreateDirectory(directory);
        var scaleX = bitmap.Width / (double)Math.Max(1, page.Width);
        var scaleY = bitmap.Height / (double)Math.Max(1, page.Height);

        var blocks = page.Blocks.ToList();
        var saved = 0;
        foreach (var (block, index) in pending)
        {
            var path = Path.Combine(directory, $"p{page.PageNumber}-{index}.jpg");
            if (!File.Exists(path) && !TrySaveCrop(bitmap, block, scaleX, scaleY, path))
            {
                continue;
            }

            blocks[index] = block with { ImagePath = path };
            saved++;
        }

        if (saved == 0)
        {
            return;
        }

        PersistPageBlocks(record, page, blocks);
        Log.Information("图片块裁图：第 {Page} 页，{Count} 张", page.PageNumber, saved);
    }

    /// <summary>
    /// 按 bbox 从页面原图裁剪一块并另存为 JPEG；最长边限制到 1200px，
    /// 既保证预览/HTML 内联的体积可控（WebView2 对 HTML 大小有硬限制），也够看清插图。
    /// </summary>
    private static bool TrySaveCrop(SKBitmap bitmap, OcrBlock block, double scaleX, double scaleY, string path)
    {
        const int maxEdge = 1200;

        var left = (int)Math.Floor(block.X * scaleX);
        var top = (int)Math.Floor(block.Y * scaleY);
        var right = (int)Math.Ceiling(block.Right * scaleX);
        var bottom = (int)Math.Ceiling(block.Bottom * scaleY);

        left = Math.Clamp(left, 0, bitmap.Width - 1);
        top = Math.Clamp(top, 0, bitmap.Height - 1);
        right = Math.Clamp(right, left + 1, bitmap.Width);
        bottom = Math.Clamp(bottom, top + 1, bitmap.Height);

        var width = right - left;
        var height = bottom - top;
        if (width < 8 || height < 8)
        {
            return false;
        }

        var shrink = Math.Min(1d, maxEdge / (double)Math.Max(width, height));
        var targetWidth = Math.Max(1, (int)Math.Round(width * shrink));
        var targetHeight = Math.Max(1, (int)Math.Round(height * shrink));

        try
        {
            using var target = new SKBitmap(new SKImageInfo(targetWidth, targetHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(target))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(
                    bitmap,
                    new SKRect(left, top, right, bottom),
                    new SKRect(0, 0, targetWidth, targetHeight),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            }

            using var image = SKImage.FromBitmap(target);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 85);
            if (data is null)
            {
                return false;
            }

            using var stream = File.Create(path);
            data.SaveTo(stream);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warning(ex, "图片块裁图写入失败：{Path}", path);
            return false;
        }
    }

    private string CropDirectory(ResultRecord record)
    {
        var name = new string(record.Result.TaskId
            .Where(char.IsLetterOrDigit)
            .ToArray());
        if (name.Length > 40)
        {
            name = name[^40..];
        }

        if (name.Length == 0)
        {
            name = "result";
        }

        return Path.Combine(_paths.CacheDirectory, "crops", $"{name}_{record.CompletedAt:yyyyMMddHHmmss}");
    }

    /// <summary>纯文本/原文视图：按阅读顺序输出（规范 §5.3）。</summary>
    private void RefreshLines()
    {
        Lines.Clear();
        OnPropertyChanged(nameof(CanCopy));

        var record = SelectedResult?.Record;
        if (record is null || !IsLineMode)
        {
            return;
        }

        if (string.Equals(_viewMode, "raw", StringComparison.Ordinal))
        {
            var index = 1;

            // 模型原始输出：排障时可直接对照引擎实际拿到的内容
            if (!string.IsNullOrWhiteSpace(record.Result.RawOutput))
            {
                Lines.Add(new PreviewLineViewModel(index++, "──── 模型原始输出 ────", 0, string.Empty, false));
                foreach (var line in record.Result.RawOutput.Replace("\r\n", "\n").Split('\n'))
                {
                    Lines.Add(new PreviewLineViewModel(index++, line.TrimEnd('\r'), 0, string.Empty, false));
                }
            }

            var json = ExportFormatter.Format(
                record.Result,
                new ExportOptions(IncludeCoordinates: true, IncludeConfidence: true, MergePages: true),
                "json");

            Lines.Add(new PreviewLineViewModel(index++, "──── 结构化结果（IR JSON）────", 0, string.Empty, false));
            foreach (var line in json.Split('\n'))
            {
                Lines.Add(new PreviewLineViewModel(index++, line.TrimEnd('\r'), 0, string.Empty, false));
            }

            return;
        }

        var page = CurrentPage;
        if (page is null)
        {
            return;
        }

        foreach (var (block, index) in OcrBlockOrdering.OrderWithIndex(page.Blocks))
        {
            var id = ResultHtmlRenderer.BlockId(page.PageNumber, index);
            var meta = block.Confidence is { } confidence
                ? confidence.ToString("P0", CultureInfo.CurrentCulture)
                : string.Empty;

            Lines.Add(new PreviewLineViewModel(
                index + 1,
                block.Text,
                0,
                meta,
                IsLowConfidence(block),
                string.Equals(_activeBlockId, id, StringComparison.Ordinal),
                id));
        }
    }

    /// <summary>分块视图：展示类型/置信度/坐标/来源，文本可编辑回写 IR（规范 §5.3）。</summary>
    private void RefreshBlocks()
    {
        // 重建列表会让旧项失效：插入提示必须先清掉，避免指向已脱离列表的对象。
        ClearDropIndicatorCore();
        BlockItems.Clear();

        var page = CurrentPage;
        if (page is null)
        {
            return;
        }

        var ordered = OcrBlockOrdering.OrderWithIndex(page.Blocks);
        for (var position = 0; position < ordered.Count; position++)
        {
            var (block, index) = ordered[position];
            var id = ResultHtmlRenderer.BlockId(page.PageNumber, index);

            // 页眉页脚脚注固定首尾，自身不可移动；正文只在正文序列内上下移动，
            // 相邻是页脚时也能继续上移（移动后页脚会被重新归位到最后）。
            var movable = !OcrBlockOrdering.IsAuxiliary(block);
            var bodyPosition = ordered.Take(position).Count(item => !OcrBlockOrdering.IsAuxiliary(item.Block));
            var bodyCount = ordered.Count(item => !OcrBlockOrdering.IsAuxiliary(item.Block));
            var canMoveUp = movable && bodyPosition > 0;
            var canMoveDown = movable && bodyPosition < bodyCount - 1;

            var item = new PreviewBlockViewModel(
                index,
                id,
                block,
                KindText(block),
                SourceText(block),
                F(
                    "Result.Block.Meta",
                    block.X.ToString("0", CultureInfo.InvariantCulture),
                    block.Y.ToString("0", CultureInfo.InvariantCulture),
                    block.Width.ToString("0", CultureInfo.InvariantCulture),
                    block.Height.ToString("0", CultureInfo.InvariantCulture),
                    block.Confidence is { } confidence
                        ? confidence.ToString("P0", CultureInfo.CurrentCulture)
                        : "—"),
                L("Result.Block.Uncertain"),
                IsLowConfidence(block),
                block.Uncertain,
                string.Equals(_activeBlockId, id, StringComparison.Ordinal),
                CommitBlockEdit,
                MoveBlockUp,
                MoveBlockDown,
                DeleteBlock,
                // 只在 AI 实际改写过文本时才给对照提示：未改写时 OriginalText 为空；
                // 历史记录里存在「原文与正文完全一致」的脏数据，这里一并滤掉。
                block.OriginalText is { Length: > 0 } original
                    && !string.Equals(original, block.Text, StringComparison.Ordinal)
                    ? F("Result.Block.Original", original)
                    : null,
                canMoveUp,
                canMoveDown,
                L("Result.Block.UncertainTip"),
                L("Result.Block.DeleteTip"));

            // 页眉页脚固定不动，不提供跳位入口；其余块给出「第 n/总数」徽标，点开可直接跳位。
            if (movable)
            {
                item.EnablePositionJump(
                    F("Result.Block.Position", position + 1, ordered.Count),
                    F("Result.Block.PositionHint", ordered.Count),
                    L("Result.Block.PositionConfirm"),
                    position + 1,
                    ordered.Count,
                    MoveBlockToPosition);
            }

            BlockItems.Add(item);
        }
    }

    /// <summary>叠加视图：按页面像素坐标出框，由视图用 Viewbox 等比缩放（规范 §5.2）。</summary>
    private void RefreshOverlay()
    {
        var page = CurrentPage;
        if (page is null)
        {
            SetOverlayBlocks([]);
            IsEstimatedLayout = false;
            UpdateOverlayHint();
            return;
        }

        var blocks = new List<OverlayBlockViewModel>(page.Blocks.Count);
        foreach (var (block, index) in OcrBlockOrdering.OrderWithIndex(page.Blocks))
        {
            // 只有一个整页块时画出来只是个巨大的空框，反而不如直接看原图 + 提示。
            if (page.Blocks.Count == 1 && IsFullPageBlock(block, page))
            {
                Log.Information("叠加视图：结果只有 1 个整页块，按规则不画框");
                continue;
            }

            var id = ResultHtmlRenderer.BlockId(page.PageNumber, index);
            blocks.Add(new OverlayBlockViewModel(
                index,
                id,
                block.X,
                block.Y,
                Math.Max(block.Width, 1),
                Math.Max(block.Height, 1),
                IsLowConfidence(block),
                block.Uncertain,
                string.Equals(_activeBlockId, id, StringComparison.Ordinal),
                block.Kind.ToString().ToLowerInvariant(),
                KindText(block) + (block.Confidence is { } confidence
                    ? " · " + confidence.ToString("P0", CultureInfo.CurrentCulture)
                    : string.Empty)));
        }

        // 一次替换 + 一次通知：视图只重建一遍（逐项 Add 会让视图按 O(n²) 重建）。
        SetOverlayBlocks(blocks);

        // 这批引擎只返回阅读顺序、不返回真实坐标：整页宽、x=0 的块即为估算版面。
        IsEstimatedLayout = page.Blocks.Count > 0
                            && page.Width > 0
                            && page.Blocks.All(block => block.X <= 0.5 && Math.Abs(block.Width - page.Width) <= 1);

        Log.Information(
            "叠加视图刷新：{Count} 个框，估算版面 {Estimated}，页面 {Width}×{Height}",
            blocks.Count,
            IsEstimatedLayout,
            PagePixelWidth,
            PagePixelHeight);

        UpdateOverlayHint();
    }

    private void SetOverlayBlocks(IReadOnlyList<OverlayBlockViewModel> blocks)
    {
        _overlayBlocks = blocks;
        OnPropertyChanged(nameof(OverlayBlocks));
    }

    private static bool IsFullPageBlock(OcrBlock block, OcrPage page) =>
        page.Width > 0 && page.Height > 0
        && block.X <= 1 && block.Y <= 1
        && block.Width >= page.Width * 0.98 && block.Height >= page.Height * 0.98;

    /// <summary>任一视图选中块后，其余视图同步高亮（规范 §5.5）。</summary>
    public void SelectBlock(string? blockId)
    {
        if (string.Equals(_activeBlockId, blockId, StringComparison.Ordinal))
        {
            return;
        }

        _activeBlockId = blockId;

        // 分块视图只更新选中态，不重建列表，避免正在编辑的输入框被替换。
        foreach (var item in BlockItems)
        {
            item.IsActive = string.Equals(item.Id, blockId, StringComparison.Ordinal);
        }

        RefreshOverlay();
        RefreshLines();

        // HTML 只读视图由 Markdown 渲染，不含块级锚点，选中态不驱动 WebView 重导航。
    }

    /// <summary>
    /// 拖拽插入提示。DragOver 会随指针高频触发，这里只在「目标或前后侧真的变了」时才动属性，
    /// 否则每帧切换 IsVisible 会让目标区域反复重绘（表现为闪烁）。
    /// </summary>
    public void UpdateDropIndicator(PreviewBlockViewModel? target, bool after)
    {
        if (ReferenceEquals(_dropTarget, target) && _dropAfter == after)
        {
            return;
        }

        ClearDropIndicatorCore();

        if (target is null)
        {
            return;
        }

        _dropTarget = target;
        _dropAfter = after;
        target.IsDropBefore = !after;
        target.IsDropAfter = after;
    }

    public void ClearDropIndicator() => ClearDropIndicatorCore();

    private void ClearDropIndicatorCore()
    {
        if (_dropTarget is null)
        {
            return;
        }

        _dropTarget.IsDropBefore = false;
        _dropTarget.IsDropAfter = false;
        _dropTarget = null;
        _dropAfter = false;
    }

    /// <summary>
    /// 拖拽落点：把 <paramref name="source"/> 插到 <paramref name="target"/> 前/后。
    /// 与按钮调整共用同一套重编号逻辑，只改 <c>ReadingOrder</c>。
    /// </summary>
    public void MoveBlockTo(PreviewBlockViewModel? source, PreviewBlockViewModel? target, bool after)
    {
        ClearDropIndicator();

        if (source is null || target is null || ReferenceEquals(source, target))
        {
            return;
        }

        var record = SelectedResult?.Record;
        var page = CurrentPage;
        if (record is null || page is null)
        {
            return;
        }

        var blocks = OcrBlockOrdering.MoveTo(page.Blocks, source.Index, target.Index, after);
        if (ReferenceEquals(blocks, page.Blocks))
        {
            return;
        }

        ApplyBlockOrder(record, page, blocks, "拖拽调整", after ? 1 : -1);
    }

    /// <summary>
    /// 人工调整顺序：只重编号 <c>ReadingOrder</c>，数组顺序与 <c>Source</c> 都不动——
    /// <c>Source</c> 表示文本来源，挪动顺序没改文本，改了会让 AI 徽标无故消失。
    /// </summary>
    private void MoveBlock(PreviewBlockViewModel item, int offset)
    {
        var record = SelectedResult?.Record;
        var page = CurrentPage;
        if (record is null || page is null)
        {
            return;
        }

        var blocks = OcrBlockOrdering.Move(page.Blocks, item.Index, offset);
        if (ReferenceEquals(blocks, page.Blocks))
        {
            return;
        }

        ApplyBlockOrder(record, page, blocks, "调整顺序", offset);
    }

    private void MoveBlockUp(PreviewBlockViewModel item) => MoveBlock(item, -1);

    private void MoveBlockDown(PreviewBlockViewModel item) => MoveBlock(item, 1);

    /// <summary>
    /// 多选批量移动（Ctrl+↑/↓）：组内相对顺序不变，页眉页脚固定不参与。
    /// 单选时走 <see cref="OcrBlockOrdering.Move"/>，多选走 <see cref="OcrBlockOrdering.MoveMany"/>。
    /// 返回是否真的移动了：已经到顶/到底时返回 false，视图据此避免无谓地重建选中项与焦点。
    /// </summary>
    public bool MoveBlocks(IReadOnlyCollection<PreviewBlockViewModel> items, int offset)
    {
        if (items.Count == 0 || offset == 0)
        {
            return false;
        }

        var record = SelectedResult?.Record;
        var page = CurrentPage;
        if (record is null || page is null)
        {
            return false;
        }

        var indices = items.Select(item => item.Index).ToArray();
        var blocks = indices.Length == 1
            ? OcrBlockOrdering.Move(page.Blocks, indices[0], offset)
            : OcrBlockOrdering.MoveMany(page.Blocks, indices, offset);
        if (ReferenceEquals(blocks, page.Blocks))
        {
            return false;
        }

        ApplyBlockOrder(record, page, blocks, indices.Length > 1 ? "批量调整顺序" : "调整顺序", offset);
        return true;
    }

    /// <summary>Ctrl+Shift+↑/↓：整组移到最前/最后；返回是否真的移动了。</summary>
    public bool MoveBlocksToEdge(IReadOnlyCollection<PreviewBlockViewModel> items, bool toTop)
    {
        if (items.Count == 0)
        {
            return false;
        }

        var page = CurrentPage;
        if (page is null)
        {
            return false;
        }

        return MoveBlocks(items, toTop ? -page.Blocks.Count : page.Blocks.Count);
    }

    /// <summary>最近点击的块（焦点在卡片上时快捷键用它兜底，不必先选中列表项）。</summary>
    public PreviewBlockViewModel? ActiveBlockItem => BlockItems.FirstOrDefault(
        item => string.Equals(item.Id, _activeBlockId, StringComparison.Ordinal));

    /// <summary>按序号跳位（序号含页眉页脚在内的显示位置）。</summary>
    public void MoveBlockToPosition(PreviewBlockViewModel item, int position)
    {
        var record = SelectedResult?.Record;
        var page = CurrentPage;
        if (record is null || page is null)
        {
            return;
        }

        var blocks = OcrBlockOrdering.MoveToPosition(page.Blocks, item.Index, position);
        if (ReferenceEquals(blocks, page.Blocks))
        {
            return;
        }

        ApplyBlockOrder(record, page, blocks, "跳转顺序", 0);
    }

    /// <summary>
    /// 撤销上一次分块编辑：顺序调整把当页 ReadingOrder 恢复成快照，
    /// 删除则还原整页块（含文本与被删掉的块）。
    /// </summary>
    private void UndoBlockEdit()
    {
        var record = SelectedResult?.Record;
        var page = CurrentPage;
        if (record is null || page is null || _blockUndo.Count == 0)
        {
            return;
        }

        var snapshot = _blockUndo[^1];
        _blockUndo.RemoveAt(_blockUndo.Count - 1);
        OnPropertyChanged(nameof(CanUndoBlockEdit));

        if (snapshot.PageNumber != page.PageNumber)
        {
            return;
        }

        SavePageBlocks(record, page, RestoreSnapshot(snapshot, page));
        RefreshBlocks();
        Log.Information("撤销分块编辑：第 {Page} 页，剩余 {Steps} 步", PageIndex + 1, _blockUndo.Count);
    }

    /// <summary>整页快照优先；只有 ReadingOrder 的顺序快照按数组下标逐块还原，文本保持当前值。</summary>
    private static IReadOnlyList<OcrBlock> RestoreSnapshot(BlockEditSnapshot snapshot, OcrPage page)
    {
        if (snapshot.Blocks is { } full)
        {
            return full;
        }

        var order = snapshot.ReadingOrder ?? [];
        var blocks = new OcrBlock[page.Blocks.Count];
        for (var i = 0; i < blocks.Length; i++)
        {
            blocks[i] = i < order.Length
                ? page.Blocks[i] with { ReadingOrder = order[i] }
                : page.Blocks[i];
        }

        return blocks;
    }

    /// <summary>记录调整前的顺序快照（只存 ReadingOrder，文本/来源不受影响）。</summary>
    private void PushOrderUndo(OcrPage page) =>
        PushBlockUndo(new BlockEditSnapshot(
            page.PageNumber,
            [.. page.Blocks.Select(block => block.ReadingOrder)]));

    /// <summary>记录删除前的整页块快照：块数变了，无法只靠 ReadingOrder 还原。</summary>
    private void PushDeleteUndo(OcrPage page) =>
        PushBlockUndo(new BlockEditSnapshot(page.PageNumber, Blocks: [.. page.Blocks]));

    private void PushBlockUndo(BlockEditSnapshot snapshot)
    {
        _blockUndo.Add(snapshot);

        if (_blockUndo.Count > MaxBlockUndo)
        {
            _blockUndo.RemoveAt(0);
        }

        OnPropertyChanged(nameof(CanUndoBlockEdit));
    }

    private void ClearBlockUndo()
    {
        if (_blockUndo.Count == 0)
        {
            return;
        }

        _blockUndo = [];
        OnPropertyChanged(nameof(CanUndoBlockEdit));
    }

    /// <summary>撤销人工调整：按 bbox 的 XY-cut 重排（与版面检测同一套算法）。</summary>
    private void ResetBlockOrder()
    {
        var record = SelectedResult?.Record;
        var page = CurrentPage;
        if (record is null || page is null)
        {
            return;
        }

        var blocks = OcrBlockOrdering.ResetToLayoutOrder(page.Blocks);
        if (ReferenceEquals(blocks, page.Blocks) || SameOrder(page.Blocks, blocks))
        {
            return;
        }

        ApplyBlockOrder(record, page, blocks, "重置顺序", 0);
    }

    private static bool SameOrder(IReadOnlyList<OcrBlock> before, IReadOnlyList<OcrBlock> after) =>
        before.Select(block => block.ReadingOrder).SequenceEqual(after.Select(block => block.ReadingOrder));

    private void ApplyBlockOrder(
        ResultRecord record,
        OcrPage page,
        IReadOnlyList<OcrBlock> blocks,
        string action,
        int offset)
    {
        PushOrderUndo(page);
        SavePageBlocks(record, page, blocks);
        RefreshBlocks();
        Log.Information(
            "分块{Action}：第 {Page} 页，偏移 {Offset}，块数 {Count}",
            action,
            PageIndex + 1,
            offset,
            blocks.Count);
    }

    /// <summary>
    /// 删除分块（多选批量，Delete 键/卡片删除按钮共用）：从 IR 移除后连续重编号阅读顺序，
    /// 并把删除前的整页块压入撤销栈——误删可以用 Ctrl+Z 整页还原。
    /// </summary>
    public void DeleteBlocks(IReadOnlyCollection<PreviewBlockViewModel> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        var record = SelectedResult?.Record;
        var page = CurrentPage;
        if (record is null || page is null)
        {
            return;
        }

        var blocks = OcrBlockOrdering.Remove(page.Blocks, [.. items.Select(item => item.Index)]);
        if (ReferenceEquals(blocks, page.Blocks))
        {
            return;
        }

        PushDeleteUndo(page);
        SavePageBlocks(record, page, blocks);
        RefreshBlocks();
        Log.Information(
            "删除分块：第 {Page} 页，删除 {Removed} 块，剩余 {Remaining} 块",
            PageIndex + 1,
            page.Blocks.Count - blocks.Count,
            blocks.Count);
    }

    /// <summary>删除单个块（卡片上的删除按钮）：一次只删这一块，不受多选影响。</summary>
    private void DeleteBlock(PreviewBlockViewModel item) => DeleteBlocks([item]);

    /// <summary>分块视图编辑提交：写回 IR 并把来源标为人工（规范 §5.3 / §3.3）。</summary>
    private void CommitBlockEdit(PreviewBlockViewModel item)
    {
        var record = SelectedResult?.Record;
        var page = CurrentPage;
        if (record is null || page is null || item.Index < 0 || item.Index >= page.Blocks.Count)
        {
            return;
        }

        var original = page.Blocks[item.Index];
        if (string.Equals(original.Text, item.Text, StringComparison.Ordinal))
        {
            return;
        }

        var blocks = page.Blocks.ToList();
        blocks[item.Index] = original with { Text = item.Text, Source = OcrBlockSource.Human };

        SavePageBlocks(record, page, blocks);
        item.UpdateSource(
            SourceText(blocks[item.Index]),
            blocks[item.Index].Source == OcrBlockSource.Ai);
    }

    /// <summary>
    /// Markdown 视图编辑提交（规范 §5.1.1）：解析当前页 Markdown 回写 IR。
    /// 能对应上的块继承原 bbox / 置信度 / 阅读顺序，块数变化时多出的块沿用解析器的估算位置。
    /// </summary>
    public void CommitMarkdown()
    {
        if (!IsMarkdownMode)
        {
            return;
        }

        var record = SelectedResult?.Record;
        var page = CurrentPage;
        if (record is null || page is null)
        {
            return;
        }

        var markdown = MarkdownContent;
        if (string.Equals(markdown, ResultMarkdownRenderer.RenderPage(page, MarkdownOptions()), StringComparison.Ordinal))
        {
            return;
        }

        var width = page.Width > 0 ? page.Width : 1000;
        var height = page.Height > 0 ? page.Height : 1414;
        var parsed = PaddleOcrVlOutputParser.Parse(markdown, width, height);
        if (parsed.Count == 0)
        {
            return;
        }

        var originals = OcrBlockOrdering.OrderWithIndex(page.Blocks)
            .Select(pair => pair.Block)
            .ToList();

        // 图片块在 Markdown 中是 ![](文件)，解析器会当普通段落：按出现顺序还原成 Image 并恢复裁图与坐标。
        var imageOrigins = originals
            .Where(origin => origin.Kind == OcrBlockKind.Image && !string.IsNullOrWhiteSpace(origin.ImagePath))
            .ToList();
        var imageCursor = 0;

        var blocks = new List<OcrBlock>(parsed.Count);
        for (var index = 0; index < parsed.Count; index++)
        {
            var block = parsed[index];

            if (IsImageMarkdown(block.Text) && imageCursor < imageOrigins.Count)
            {
                var image = imageOrigins[imageCursor++];
                blocks.Add(block with
                {
                    Kind = OcrBlockKind.Image,
                    Text = string.Empty,
                    ImagePath = image.ImagePath,
                    X = image.X,
                    Y = image.Y,
                    Width = image.Width,
                    Height = image.Height,
                    Confidence = image.Confidence,
                    ReadingOrder = image.ReadingOrder,
                    Source = OcrBlockSource.Human
                });
                continue;
            }

            if (index < originals.Count)
            {
                var origin = originals[index];
                block = block with
                {
                    X = origin.X,
                    Y = origin.Y,
                    Width = origin.Width,
                    Height = origin.Height,
                    Confidence = origin.Confidence,
                    ReadingOrder = origin.ReadingOrder
                };
            }

            blocks.Add(block with { Source = OcrBlockSource.Human });
        }

        SavePageBlocks(record, page, blocks);
        Log.Information(
            "Markdown 编辑提交：第 {Page} 页，块数 {Before} → {After}",
            PageIndex + 1,
            page.Blocks.Count,
            blocks.Count);
    }

    /// <summary>把一页的新块写回结果仓库，并刷新其余视图（Markdown / HTML 一并重算）。</summary>
    private void SavePageBlocks(ResultRecord record, OcrPage page, IReadOnlyList<OcrBlock> blocks)
    {
        PersistPageBlocks(record, page, blocks);

        MarkdownContent = BuildMarkdownPage();

        // HTML 是全量文档渲染（含图片 base64），只在 HTML 视图开着时重算；
        // 切到 HTML 视图时 RefreshPageViews 会重新构建。
        if (IsHtmlMode)
        {
            HtmlContent = BuildHtml(SelectedResult?.Record ?? record);
        }

        RefreshOverlay();
        RefreshLines();
    }

    /// <summary>只写回仓库，不触发视图刷新（供裁图回填等内部更新使用，避免刷新递归）。</summary>
    private void PersistPageBlocks(ResultRecord record, OcrPage page, IReadOnlyList<OcrBlock> blocks)
    {
        var pages = record.Result.Pages.ToList();
        pages[PageIndex] = page with { Blocks = blocks };
        var updated = record with { Result = record.Result with { Pages = pages } };

        SelectedResult!.UpdateRecord(updated);
        var storeIndex = _store.Items.IndexOf(record);
        if (storeIndex >= 0)
        {
            _store.Items[storeIndex] = updated;
        }
    }

    private static bool IsImageMarkdown(string? text) =>
        text is not null && text.TrimStart().StartsWith("![", StringComparison.Ordinal);

    private bool IsLowConfidence(OcrBlock block) =>
        block.Confidence is { } value && value < LowConfidenceThreshold;

    private string KindText(OcrBlock block) => L($"Result.Kind.{block.Kind}");

    private string SourceText(OcrBlock block) => L($"Result.Source.{block.Source}");

    /// <summary>复制当前视图内容；预览是只读的，复制不改变结果。</summary>
    private async Task CopyAsync()
    {
        // Markdown 视图复制当前编辑内容；行视图复制当前行；其余视图复制整篇纯文本。
        var text = IsMarkdownMode
            ? MarkdownContent
            : IsLineMode
                ? string.Join(Environment.NewLine, Lines.Select(line => line.Text))
                : SelectedResult is null
                    ? string.Empty
                    : ExportFormatter.Format(
                        SelectedResult.Record.Result,
                        new ExportOptions(IncludeCoordinates: false, IncludeConfidence: false, MergePages: true),
                        "txt");

        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var copied = await _clipboard.CopyAsync(text).ConfigureAwait(true);
        _toasts.Show(copied ? "Toast.Copied" : "Toast.CopyFailed", copied ? ToastLevel.Success : ToastLevel.Error);
    }

    /// <summary>清空预览窗口尚未消失的提示（窗口关闭时调用）。</summary>
    public void ClearToasts() => _toasts.Clear();

    private string BuildExportOptionsSummary()
    {
        var parts = new List<string>(3);
        if (_includeCoordinates)
        {
            parts.Add(CoordinatesLabel);
        }

        if (_includeConfidence)
        {
            parts.Add(ConfidenceLabel);
        }

        if (_mergePages)
        {
            parts.Add(MergePagesLabel);
        }

        return parts.Count == 0 ? L("Result.Export.Options.None") : string.Join("、", parts);
    }

    private void PersistExportOptions()
    {
        _settings.Current.ExportIncludeCoordinates = _includeCoordinates;
        _settings.Current.ExportIncludeConfidence = _includeConfidence;
        _settings.Current.ExportMergePages = _mergePages;
        _settings.Save();
        NotifyExportOptionsChanged();
    }

    private void ResetExportOptions()
    {
        if (_includeCoordinates)
        {
            _includeCoordinates = false;
            OnPropertyChanged(nameof(IncludeCoordinates));
        }

        if (!_includeConfidence)
        {
            _includeConfidence = true;
            OnPropertyChanged(nameof(IncludeConfidence));
        }

        if (!_mergePages)
        {
            _mergePages = true;
            OnPropertyChanged(nameof(MergePages));
        }

        PersistExportOptions();
    }

    private void NotifyExportOptionsChanged()
    {
        OnPropertyChanged(nameof(HasCustomExportOptions));
        OnPropertyChanged(nameof(ExportOptionsTooltip));
    }

    private async Task ExportAsync()
    {
        if (SelectedResult is null || IsExporting)
        {
            return;
        }

        var record = SelectedResult.Record;
        var extension = ExportFormatter.FileExtension(SelectedFormat.Code);
        var suggested = FileNameSanitizer.Sanitize(
            Path.GetFileNameWithoutExtension(record.SourcePath) + extension,
            OperatingSystem.IsWindows() ? FileNamePlatform.Windows : FileNamePlatform.Linux);

        IsExporting = true;
        try
        {
            var path = await _dialogs.PickSaveFileAsync(suggested, extension, SelectedFormat.DisplayName, CancellationToken.None)
                .ConfigureAwait(true);

            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var result = await _export.ExportAsync(
                record.Result,
                new ExportRequest(
                    SelectedFormat.Code,
                    path,
                    new ExportOptions(IncludeCoordinates, IncludeConfidence, MergePages)),
                CancellationToken.None).ConfigureAwait(true);

            if (result.Success)
            {
                _settings.Current.LastExportFormat = SelectedFormat.Code;
                _settings.Current.LastExportDirectory = Path.GetDirectoryName(result.DestinationPath);
                _settings.Save();
                _toasts.Show("Toast.ExportSucceeded", ToastLevel.Success, Path.GetFileName(result.DestinationPath));
                _log.Write(TaskLogLevel.Success, "Log.Export.Succeeded", result.DestinationPath);
            }
            else
            {
                _toasts.Show(result.ErrorMessageKey ?? "Toast.ExportFailed", ToastLevel.Error);
                _log.Write(TaskLogLevel.Error, "Log.Export.Failed", L(result.ErrorMessageKey ?? "Toast.ExportFailed"));
            }
        }
        finally
        {
            IsExporting = false;
        }
    }

    private async Task OpenResultDirectoryAsync()
    {
        var directory = _settings.Current.LastExportDirectory;
        var target = !string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory)
            ? directory
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        if (!await _shell.OpenFolderAsync(target).ConfigureAwait(true))
        {
            _toasts.Show("Toast.OpenFolderFailed", ToastLevel.Error);
        }
    }

    protected override void OnLanguageChanged()
    {
        RefreshPreview();
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(ListTitle));
        OnPropertyChanged(nameof(MarkdownModeLabel));
        OnPropertyChanged(nameof(MarkdownEditHint));
        OnPropertyChanged(nameof(MarkdownEditPaneLabel));
        OnPropertyChanged(nameof(MarkdownPreviewPaneLabel));
        OnPropertyChanged(nameof(MarkdownSplitPaneLabel));
        OnPropertyChanged(nameof(HtmlModeLabel));
        OnPropertyChanged(nameof(OverlayModeLabel));
        OnPropertyChanged(nameof(TextModeLabel));
        OnPropertyChanged(nameof(BlocksModeLabel));
        OnPropertyChanged(nameof(RawModeLabel));
        OnPropertyChanged(nameof(OverlayHint));
        OnPropertyChanged(nameof(HasOverlayHint));
        OnPropertyChanged(nameof(OverlayPickModeText));
        OnPropertyChanged(nameof(OverlayPickHint));
        OnPropertyChanged(nameof(OverlayPickCountText));
        OnPropertyChanged(nameof(OverlayPickApplyText));
        OnPropertyChanged(nameof(OverlayPickClearText));
        OnPropertyChanged(nameof(BlockEditHint));
        OnPropertyChanged(nameof(ResetBlockOrderText));
        OnPropertyChanged(nameof(UndoBlockEditText));
        OnPropertyChanged(nameof(DeleteBlockTip));
        OnPropertyChanged(nameof(InfoTitle));
        OnPropertyChanged(nameof(InfoEngineLabel));
        OnPropertyChanged(nameof(InfoLanguageLabel));
        OnPropertyChanged(nameof(InfoPagesLabel));
        OnPropertyChanged(nameof(InfoDurationLabel));
        OnPropertyChanged(nameof(InfoConfidenceLabel));
        OnPropertyChanged(nameof(InfoCompletedLabel));
        OnPropertyChanged(nameof(WarningsTitle));
        OnPropertyChanged(nameof(ExportTitle));
        OnPropertyChanged(nameof(ExportLabel));
        OnPropertyChanged(nameof(OpenOutputLabel));
        OnPropertyChanged(nameof(CoordinatesLabel));
        OnPropertyChanged(nameof(ConfidenceLabel));
        OnPropertyChanged(nameof(MergePagesLabel));
        OnPropertyChanged(nameof(FormatLabel));
        OnPropertyChanged(nameof(ExportOptionsTitle));
        OnPropertyChanged(nameof(ExportOptionsResetLabel));
        OnPropertyChanged(nameof(ExportOptionsTooltip));
        OnPropertyChanged(nameof(PageLabel));
        OnPropertyChanged(nameof(PreviousPageLabel));
        OnPropertyChanged(nameof(NextPageLabel));
    }

    protected override void DisposeCore()
    {
        _store.Added -= HandleResultAdded;
    }
}
