using Avalonia;
using Avalonia.Styling;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 主题（设计文档 §6.8、规范 §7）：令牌集中在 Styles/Tokens.axaml 的 ThemeDictionaries，
/// System 映射为 ThemeVariant.Default，由 Avalonia 跟随系统并自动切换深浅色。
/// </summary>
public sealed class ThemeManager
{
    public void Apply(string? theme)
    {
        if (Application.Current is not { } application)
        {
            return;
        }

        application.RequestedThemeVariant = theme switch
        {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }
}
