namespace Glyphix.Desktop.Services;

/// <summary>
/// 页面激活钩子：切到该页时刷新一次易变状态。
/// 例如批次页的引擎下拉只列已安装档位，用户在引擎中心装/卸模型后回来要立刻反映出来。
/// </summary>
public interface IPageActivation
{
    /// <summary>页面成为当前页时调用；实现方自行吞掉异常并记日志，不阻塞导航。</summary>
    Task OnNavigatedToAsync();
}
