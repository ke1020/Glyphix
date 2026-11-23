using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;

namespace Glyphix.Desktop.Services.Localization;

public sealed record LanguageDescriptor(string Code, string DisplayNameKey);

/// <summary>语言清单单一来源（设计文档 §15.3）。</summary>
public static class LanguageRegistry
{
    public static IReadOnlyList<LanguageDescriptor> Supported { get; } =
    [
        new("zh-CN", "Language.zh-CN"),
        new("en-US", "Language.en-US"),
        new("ja-JP", "Language.ja-JP")
    ];

    /// <summary>构建默认语言：国内版 zh-CN、国际版 en-US（见 <see cref="AppEdition"/>）。</summary>
    public static string DefaultLanguage => AppEdition.DefaultLanguage;

    public static bool IsSupported(string? code) =>
        Supported.Any(item => string.Equals(item.Code, code, StringComparison.OrdinalIgnoreCase));

    public static string Normalize(string? code) =>
        IsSupported(code) ? code! : DefaultLanguage;
}

public interface ILocalizer
{
    event EventHandler? LanguageChanged;

    string CurrentLanguage { get; }

    IReadOnlyList<LanguageDescriptor> Languages { get; }

    string this[string key] { get; }

    string Format(string key, params object?[] args);

    ResourceDictionary CreateResourceDictionary();

    void SetLanguage(string language);
}

/// <summary>
/// JSON 文案（EmbeddedResource：Localization/Strings.*.json）。
/// 缺键回退到 zh-CN，再回退到键名；缺失不是崩溃点，但会以键名形式暴露。
/// </summary>
public sealed class JsonLocalizer : ILocalizer
{
    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _catalogs = new(StringComparer.OrdinalIgnoreCase);

    public JsonLocalizer()
    {
        foreach (var language in LanguageRegistry.Supported)
        {
            _catalogs[language.Code] = LoadCatalog(language.Code);
        }

        CurrentLanguage = LanguageRegistry.DefaultLanguage;
    }

    public event EventHandler? LanguageChanged;

    public string CurrentLanguage { get; private set; }

    public IReadOnlyList<LanguageDescriptor> Languages => LanguageRegistry.Supported;

    public string this[string key] => Resolve(key);

    public string Format(string key, params object?[] args)
    {
        var template = Resolve(key);
        try
        {
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    public void SetLanguage(string language)
    {
        var normalized = LanguageRegistry.Normalize(language);
        if (string.Equals(normalized, CurrentLanguage, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        CurrentLanguage = normalized;
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>生成 "L.{key}" 资源字典，供 XAML 使用 DynamicResource。</summary>
    public ResourceDictionary CreateResourceDictionary()
    {
        var dictionary = new ResourceDictionary();
        var fallback = _catalogs[LanguageRegistry.DefaultLanguage];
        var current = _catalogs[CurrentLanguage];

        foreach (var (key, value) in fallback)
        {
            dictionary["L." + key] = current.TryGetValue(key, out var localized) ? localized : value;
        }

        foreach (var (key, value) in current)
        {
            dictionary["L." + key] = value;
        }

        return dictionary;
    }

    private string Resolve(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return string.Empty;
        }

        if (_catalogs[CurrentLanguage].TryGetValue(key, out var value))
        {
            return value;
        }

        return _catalogs[LanguageRegistry.DefaultLanguage].TryGetValue(key, out var fallback) ? fallback : key;
    }

    private static IReadOnlyDictionary<string, string> LoadCatalog(string language)
    {
        var resourceName = $"Glyphix.Desktop.Localization.Strings.{language}.json";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            using var reader = new StreamReader(stream);
            var json = reader.ReadToEnd();
            var catalog = JsonSerializer.Deserialize<Dictionary<string, string>>(json, new JsonSerializerOptions
            {
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });

            return catalog ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }
}
