namespace Glyphix.Desktop.Views;

/// <summary>
/// 结果预览窗口（任务队列行内“查看结果”打开，设计文档 §11.4）。
/// 自绘标题栏、圆角、拖动与边缘 resize 由 <see cref="ChromeWindow"/> 统一提供。
/// </summary>
public partial class ResultPreviewWindow : ChromeWindow
{
    public ResultPreviewWindow() => InitializeComponent();
}
