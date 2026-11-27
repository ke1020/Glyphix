using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Glyphix.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services;

/// <summary>全局配置（构建时嵌入的 <c>appconfig.json</c>）：部署方指定外部链接等只读设置。</summary>
public interface IAppConfigStore
{
    AppConfig Current { get; }

    /// <summary>配置来源标识（嵌入资源名或读取路径），仅用于日志与诊断。</summary>
    string ConfigPath { get; }
}

/// <summary>
/// 全局配置读取（设计文档 §17）：配置在构建时按版本嵌入程序集
/// （cn → <c>appconfig.cn.json</c>，intl → <c>appconfig.intl.json</c>，LogicalName 统一），
/// 运行期只读，不随用户数据改动。缺失、损坏、解析失败一律回退空配置，
/// 只写一条警告日志，不阻断启动。
/// </summary>
public sealed class JsonAppConfigStore : IAppConfigStore
{
    /// <summary>嵌入资源名：csproj 里两个版本都用这个 LogicalName。</summary>
    public const string ResourceName = "Glyphix.Desktop.appconfig.json";

    // 配置由部署方手写：允许注释与尾逗号，减少改坏文件的概率。
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ILogger<JsonAppConfigStore> _logger;

    /// <summary>从文件读取：单测与自定义路径用；正式运行时用 <see cref="FromEmbeddedResource"/>。</summary>
    public JsonAppConfigStore(string configPath, ILogger<JsonAppConfigStore> logger)
        : this(configPath, () => ReadFile(configPath), logger)
    {
    }

    private JsonAppConfigStore(string source, Func<string?> read, ILogger<JsonAppConfigStore> logger)
    {
        _logger = logger;
        ConfigPath = source;
        Current = Load(read);
    }

    public AppConfig Current { get; }

    public string ConfigPath { get; }

    /// <summary>读取构建时嵌入的配置（按版本二选一）；正式运行的唯一入口。</summary>
    public static JsonAppConfigStore FromEmbeddedResource(ILogger<JsonAppConfigStore> logger) =>
        new(ResourceName, ReadEmbeddedResource, logger);

    private AppConfig Load(Func<string?> read)
    {
        try
        {
            if (read() is not { } text)
            {
                return new AppConfig();
            }

            var config = JsonSerializer.Deserialize<AppConfig>(text, Options) ?? new AppConfig();
            config.Links ??= new AppLinks();
            config.Features ??= new AppFeatures();
            config.Downloads ??= new AppDownloads();
            _logger.LogDebug("全局配置已加载：{Source}", ConfigPath);
            return config;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(ex, "全局配置不可用，已回退默认值：{Source}", ConfigPath);
            return new AppConfig();
        }
    }

    private static string? ReadFile(string path) =>
        File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;

    private static string? ReadEmbeddedResource()
    {
        using var stream = typeof(JsonAppConfigStore).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
