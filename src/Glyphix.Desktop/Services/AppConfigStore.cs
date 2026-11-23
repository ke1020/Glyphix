using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Glyphix.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services;

/// <summary>全局配置（随应用分发的 <c>appconfig.json</c>）：部署方指定外部链接等只读设置。</summary>
public interface IAppConfigStore
{
    AppConfig Current { get; }

    string ConfigPath { get; }
}

/// <summary>
/// 全局配置读取（设计文档 §17）：文件缺失、损坏、权限不足一律回退空配置，
/// 只写一条警告日志，不阻断启动（全局配置不是用户数据，不做写回）。
/// </summary>
public sealed class JsonAppConfigStore : IAppConfigStore
{
    /// <summary>与可执行文件同目录的文件名。</summary>
    public const string FileName = "appconfig.json";

    // 全局配置由部署方手改：允许注释与尾逗号，减少改坏文件的概率。
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ILogger<JsonAppConfigStore> _logger;

    public JsonAppConfigStore(string configPath, ILogger<JsonAppConfigStore> logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        _logger = logger;
        ConfigPath = configPath;
        Current = Load();
    }

    public AppConfig Current { get; }

    public string ConfigPath { get; }

    /// <summary>应用目录下的默认路径（发布包里随程序一起分发）。</summary>
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, FileName);

    private AppConfig Load()
    {
        try
        {
            if (!File.Exists(ConfigPath))
            {
                return new AppConfig();
            }

            var text = File.ReadAllText(ConfigPath, Encoding.UTF8);
            var config = JsonSerializer.Deserialize<AppConfig>(text, Options) ?? new AppConfig();
            config.Links ??= new AppLinks();
            config.Features ??= new AppFeatures();
            _logger.LogDebug("全局配置已加载：{Path}", ConfigPath);
            return config;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "全局配置不可用，已回退默认值：{Path}", ConfigPath);
            return new AppConfig();
        }
    }
}