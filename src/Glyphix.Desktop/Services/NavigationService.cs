namespace Glyphix.Desktop.Services;

public static class NavigationPages
{
    public const string Engine = "engine";
    public const string Batch = "batch";
    public const string AiModels = "ai-models";
    public const string Log = "log";
    public const string Settings = "settings";
    public const string About = "about";
}

/// <summary>
/// 页面导航（设计文档 §8.1）：ViewModel 之间不互相持有，跳转经外壳实现。
/// </summary>
public interface INavigationService
{
    void NavigateTo(string page);

    void OpenResult(ResultRecord record);
}

public sealed class NavigationService : INavigationService
{
    /// <summary>由 MainViewModel 注册，避免循环依赖。</summary>
    public Action<string>? NavigateHandler { get; set; }

    public Action<ResultRecord>? OpenResultHandler { get; set; }

    public void NavigateTo(string page) => NavigateHandler?.Invoke(page);

    public void OpenResult(ResultRecord record) => OpenResultHandler?.Invoke(record);
}
