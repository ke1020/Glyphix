namespace Glyphix.Platform;

/// <summary>托盘菜单动作与文案；由外壳注入（文案已本地化），托盘实现只负责触发。</summary>
public sealed record TrayMenuActions(
    string ShowWindowLabel,
    string OpenModelDirectoryLabel,
    string ExitLabel,
    Func<Task> ShowWindowAsync,
    Func<Task> OpenModelDirectoryAsync,
    Func<Task> ExitAsync);

/// <summary>托盘（设计文档 §6.9）；不可用时 IsAvailable=false，应用降级为关闭即退出。</summary>
public interface ITrayService
{
    bool IsAvailable { get; }

    Task<bool> InitializeAsync(TrayMenuActions actions, CancellationToken token);

    void UpdateTooltip(string tooltip);
}
