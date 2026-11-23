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

    /// <summary>界面功能开关；缺省全部开启。</summary>
    public AppFeatures Features { get; set; } = new();
}

/// <summary>全局配置里的功能开关：部署方按分发方式收敛界面。</summary>
public sealed class AppFeatures
{
    /// <summary>
    /// 隐藏安装与下载：不显示「安装 / 更新 / 取消下载」入口，只保留「导入离线包」与「导出」。
    /// 适合模型与运行时统一由网盘分发、不希望用户从 HF/GitHub 下载的场景；
    /// 模型包与运行时包的导入/导出始终可用。
    /// </summary>
    public bool HideInstall { get; set; }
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