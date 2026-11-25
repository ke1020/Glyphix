using System.Text.Json;
using System.Text.Json.Serialization;
using Glyphix.Core.Configuration;
using Glyphix.Core.Services;

namespace Glyphix.Core.Update;

/// <summary>
/// 版本清单（<c>update.json</c>）：应用检查更新时读取的唯一数据源。
/// 只保留「有没有新版本、去哪儿下载」所需字段，字段缺失/多余都不影响解析。
/// </summary>
public sealed class UpdateManifest
{
    /// <summary>最新版本号，支持 <c>0.2.1</c> / <c>v0.2.1</c> / <c>0.2.1-beta.1</c>。</summary>
    public string? Version { get; set; }

    /// <summary>新版本下载地址（安装包 / 下载页）；非法地址解析为 null，不影响版本提示。</summary>
    public string? DownloadUrl { get; set; }

    /// <summary>更新说明（纯文本）；当前界面不展示，留给「发现新版本」详情用。</summary>
    public string? Notes { get; set; }

    /// <summary>发布时间（ISO 8601）；仅用于诊断「读到的是不是旧缓存」。</summary>
    public string? PublishedAt { get; set; }
}

/// <summary>
/// 清单解析：体积上限 + 宽松 JSON（允许注释与尾逗号）+ 版本号必填。
/// 解析失败返回 null，由调用方转成「检查失败」，绝不把异常清单当成“没有新版本”。
/// </summary>
public static class UpdateManifestParser
{
    /// <summary>清单体积上限：正常不到 1 KB，超过即视为异常响应（HTML 错误页等）。</summary>
    public const int MaxLength = 64 * 1024;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>解析清单；版本号缺失或不可解析时返回 null。</summary>
    public static UpdateManifest? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxLength)
        {
            return null;
        }

        UpdateManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<UpdateManifest>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }

        if (manifest is null ||
            string.IsNullOrWhiteSpace(manifest.Version) ||
            !VersionComparer.TryParse(manifest.Version, out _, out _))
        {
            return null;
        }

        manifest.Version = manifest.Version.Trim();
        // 下载地址按「外部链接」同一套规则收敛：非法协议只丢地址，不否定版本信息。
        manifest.DownloadUrl = AppLinks.ParseUrl(manifest.DownloadUrl)?.AbsoluteUri;
        return manifest;
    }
}