namespace Glyphix.Core.Configuration;

/// <summary>
/// 随应用分发的全局配置（<c>appconfig.json</c>，与可执行文件同目录）。
/// 与用户级 <c>settings.json</c> 分离：部署方在这里指定外部链接等只读设置，
/// 升级/重装时直接替换文件即可，不会被用户改动的偏好覆盖。
/// </summary>
public sealed class AppConfig
{
    /// <summary>外部链接；文件缺失或字段为空时回退未配置。</summary>
    public AppLinks Links { get; set; } = new();
}

/// <summary>全局配置中的外部链接项：只接受绝对 http/https 地址，其余视为未配置。</summary>
public sealed class AppLinks
{
    /// <summary>「模型包下载地址列表」页面：引擎中心提示条里的链接。</summary>
    public string? ModelPackages { get; set; }

    /// <summary>
    /// 把配置值收敛为可安全打开的外部地址：空白、相对路径、<c>file:</c> 等一律返回 null，
    /// 避免配置文件被改坏后在界面上打开本地或未知协议。
    /// </summary>
    public static Uri? ParseUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri
            : null;
    }
}