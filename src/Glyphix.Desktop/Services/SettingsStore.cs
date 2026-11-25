using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Glyphix.Core.Configuration;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services;

/// <summary>配置读写（设计文档 §17）：单一入口，字段缺失/多余/损坏均回退默认值。</summary>
public interface ISettingsStore
{
    AppSettings Current { get; }

    string SettingsPath { get; }

    event EventHandler? Changed;

    /// <summary>写入配置；失败返回 false（调用方必须给出可见反馈，规则 §18）。</summary>
    bool Save();
}

public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly string[] SupportedLanguages = ["zh-CN", "en-US", "ja-JP"];
    private static readonly string[] SupportedThemes = ["System", "Light", "Dark"];

    private readonly ILogger<JsonSettingsStore> _logger;

    public JsonSettingsStore(IAppPaths paths, ILogger<JsonSettingsStore> logger)
    {
        _logger = logger;
        SettingsPath = Path.Combine(paths.ConfigDirectory, "settings.json");
        Current = Load();
        ApplyEditionSwitch();
    }

    public AppSettings Current { get; private set; }

    public string SettingsPath { get; }

    public event EventHandler? Changed;

    public bool Save()
    {
        Normalize(Current);

        try
        {
            var directory = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var text = JsonSerializer.Serialize(Current, Options).ReplaceLineEndings("\n");
            var temporary = SettingsPath + ".tmp";
            File.WriteAllText(temporary, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporary, SettingsPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "写入配置失败：{Path}", SettingsPath);
            return false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// cn ↔ intl 换包后让界面语言回到新版本的构建默认（<see cref="AppSettings.Language"/> 置空）。
    /// 同一版本内用户选过的语言保留；只有版本变了才重置一次，避免国内版残留的 zh-CN 带进国际版。
    /// 不在这里写盘：用户下次改设置时随整份配置一起落盘。
    /// </summary>
    private void ApplyEditionSwitch()
    {
        if (string.Equals(Current.BuildEdition, AppEdition.Name, StringComparison.Ordinal))
        {
            return;
        }

        _logger.LogInformation(
            "构建版本 {From} → {To}：界面语言恢复为新版本默认",
            Current.BuildEdition ?? "（旧配置）",
            AppEdition.Name);
        Current.BuildEdition = AppEdition.Name;
        Current.Language = null;
    }

    private AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return new AppSettings();
            }

            var text = File.ReadAllText(SettingsPath, Encoding.UTF8);
            var settings = JsonSerializer.Deserialize<AppSettings>(text, Options) ?? new AppSettings();
            Normalize(settings);
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "配置损坏，已回退默认值：{Path}", SettingsPath);
            return new AppSettings();
        }
    }

    private static void Normalize(AppSettings settings)
    {
        // null 表示「跟随构建默认」，不要在这里写死 zh-CN：国际版要能默认英文。
        if (settings.Language is not null && !SupportedLanguages.Contains(settings.Language))
        {
            settings.Language = null;
        }

        if (!SupportedThemes.Contains(settings.Theme))
        {
            settings.Theme = "System";
        }

        settings.MaxConcurrency = Math.Clamp(settings.MaxConcurrency, 1, AppSettings.MaxConcurrencyLimit);
        settings.Proxy ??= new ProxySettings();

        // 旧版默认跟随系统代理，现改为默认直连；只迁移一次。
        settings.Migrate();

        if (settings.Proxy.Port is < 1 or > 65535)
        {
            settings.Proxy = settings.Proxy with { Port = null };
        }

        if (!string.IsNullOrWhiteSpace(settings.CatalogSource) &&
            !settings.CatalogSource.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
            !Path.IsPathFullyQualified(settings.CatalogSource))
        {
            settings.CatalogSource = null;
        }
    }
}
