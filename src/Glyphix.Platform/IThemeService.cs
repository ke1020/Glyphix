namespace Glyphix.Platform;

/// <summary>主题三选项（设计文档 §6.8）。</summary>
public enum ThemeMode
{
    System,
    Light,
    Dark
}

public enum AppTheme
{
    Light,
    Dark
}

public interface IThemeService
{
    /// <summary>读取系统深浅色偏好；读取失败回退 Dark（原型为深色主题）。</summary>
    Task<AppTheme> GetSystemThemeAsync(CancellationToken token);

    /// <summary>系统主题变化通知；不支持时返回已取消订阅的空实现。</summary>
    event EventHandler<AppTheme>? SystemThemeChanged;
}
