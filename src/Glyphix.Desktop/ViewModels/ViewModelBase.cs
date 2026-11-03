using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using Glyphix.Desktop.Services.Localization;

namespace Glyphix.Desktop.ViewModels;

/// <summary>
/// ViewModel 基类：持有本地化器，语言切换时统一刷新属性（文案不在 XAML 里硬编码）。
/// 实现 IDisposable，避免单例 VM 因事件订阅而泄漏。
/// </summary>
public abstract class ViewModelBase : ObservableObject, IDisposable
{
    private bool _disposed;

    protected ViewModelBase(ILocalizer localizer)
    {
        Localizer = localizer;
        Localizer.LanguageChanged += HandleLanguageChanged;
    }

    protected ILocalizer Localizer { get; }

    protected string L(string key) => Localizer[key];

    protected string F(string key, params object?[] args) => Localizer.Format(key, args);

    /// <summary>派生类可在此重算依赖文案的字段。</summary>
    protected virtual void OnLanguageChanged()
    {
    }

    private void HandleLanguageChanged(object? sender, EventArgs e)
    {
        OnLanguageChanged();

        foreach (var property in GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.CanRead && property.GetIndexParameters().Length == 0)
            {
                OnPropertyChanged(property.Name);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Localizer.LanguageChanged -= HandleLanguageChanged;
        DisposeCore();
        GC.SuppressFinalize(this);
    }

    protected virtual void DisposeCore()
    {
    }
}

/// <summary>UI 文案格式化（大小/耗时/百分比）；不放在 Core，避免领域层依赖展示规则。</summary>
public static class UiFormat
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public static string Bytes(long bytes)
    {
        if (bytes <= 0)
        {
            return "—";
        }

        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{value:0} {Units[unit]}"
            : $"{value:0.#} {Units[unit]}";
    }

    public static string Duration(TimeSpan duration) =>
        duration.TotalSeconds >= 1
            ? $"{duration.TotalSeconds:0.0} s"
            : $"{duration.TotalMilliseconds:0} ms";

    public static string Percent(double value) => $"{Math.Clamp(value, 0, 1) * 100:0}%";
}
