using Glyphix.Desktop.Services.Localization;

namespace Glyphix.Desktop.ViewModels;

/// <summary>语言代码到本地化显示名（未知代码原样显示，不吞掉信息）。</summary>
public static class LanguageNames
{
    public static string Display(string code, ILocalizer localizer)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "—";
        }

        var key = "Language." + code;
        var text = localizer[key];
        return string.Equals(text, key, StringComparison.Ordinal) ? code : text;
    }

    public static string DisplayMany(IEnumerable<string> codes, ILocalizer localizer, int max = 2)
    {
        var list = codes.ToArray();
        var shown = string.Join("、", list.Take(max).Select(code => Display(code, localizer)));
        return list.Length > max ? $"{shown} +{list.Length - max}" : shown;
    }
}
