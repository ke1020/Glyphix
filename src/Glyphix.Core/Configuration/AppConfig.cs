namespace Glyphix.Core.Configuration;

/// <summary>
/// 全局配置（构建时按版本嵌入的 <c>appconfig.json</c>：源码为 cn / intl 两份）。
/// 与用户级 <c>settings.json</c> 分离：这里放外部链接等只读设置，
/// 不含用户偏好，也不会被用户改动覆盖。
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
    /// 启用安装与下载：默认开启。置为 false 时不显示「安装 / 更新 / 取消下载」入口，
    /// 只保留「导入离线包」与「导出」；适合模型与运行时统一由网盘分发、
    /// 不希望用户从 HF/GitHub 下载的场景。模型包与运行时包的导入/导出始终可用。
    /// </summary>
    public bool EnableInstall { get; set; } = true;

    /// <summary>
    /// 启用校对（在线模型接入 + AI 校对）：默认关闭。
    /// 关闭时界面不显示「在线模型」导航页与任务级 AI 校对开关，运行时也不发起任何在线请求。
    /// </summary>
    public bool EnableAi { get; set; }
}

/// <summary>
/// 全局配置中的外部链接项：只接受 http/https 地址（可省略 <c>https://</c>），
/// 相对路径与其他协议视为未配置。
/// </summary>
public sealed class AppLinks
{
    /// <summary>「模型包下载地址列表」页面：引擎中心提示条里的链接。</summary>
    public string? ModelPackages { get; set; }

    /// <summary>使用文档（关于页「资源链接」）：为空时界面不显示该入口。</summary>
    public string? UsageDocs { get; set; }

    /// <summary>视频教程（关于页「资源链接」）：为空时界面不显示该入口。</summary>
    public string? VideoTutorial { get; set; }

    /// <summary>捐助项目（关于页「赞赏」卡片）：为空时界面不显示该入口。</summary>
    public string? Donation { get; set; }

    /// <summary>Ko-fi 赞助页（国际版常用）：为空时界面不显示该入口。</summary>
    public string? Kofi { get; set; }

    /// <summary>Buy Me a Coffee 赞助页（国际版常用）：为空时界面不显示该入口。</summary>
    public string? BuyMeACoffee { get; set; }

    /// <summary>官方网站（关于页品牌卡的网站图标）：国内版与国际版地址不同。</summary>
    public string? OfficialWebsite { get; set; }

    /// <summary>源码仓库（关于页品牌卡的 GitHub 图标）：为空时界面不显示该入口。</summary>
    public string? Github { get; set; }

    /// <summary>开发教程 / 二次开发文档（关于页「资源链接」）：为空时界面不显示该入口。</summary>
    public string? DevTutorial { get; set; }

    /// <summary>
    /// 版本清单地址（<c>update.json</c>）：设置页「立即检查」与启动检查都读这个地址；
    /// 为空或非法时只提示「未配置更新地址」，不发起任何请求。
    /// </summary>
    public string? UpdateManifest { get; set; }

    /// <summary>
    /// 把配置值收敛为可安全打开的外部地址：空白、相对路径、<c>file:</c> 等一律返回 null，
    /// 避免配置文件被改坏后在界面上打开本地或未知协议。
    /// 允许省略协议：<c>ko-fi.com/xkpro</c> 会补成 <c>https://ko-fi.com/xkpro</c>。
    /// </summary>
    public static Uri? ParseUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
               !string.IsNullOrEmpty(uri.Host)
            ? uri
            : null;
    }
}