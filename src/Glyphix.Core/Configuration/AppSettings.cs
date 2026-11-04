namespace Glyphix.Core.Configuration;

/// <summary>代理模式（设计文档 §13.2）。</summary>
public enum ProxyMode
{
    None,
    System,
    Manual
}

/// <summary>
/// 代理配置：只放非敏感字段；用户名/密码走 ISecretStore（设计文档 §13.2）。
/// </summary>
public sealed record ProxySettings
{
    /// <summary>默认直连：避免系统全局代理干扰模型下载；用户可在设置中改为系统代理或手动。</summary>
    public ProxyMode Mode { get; init; } = ProxyMode.None;

    /// <summary>Manual 时必填；默认 null。</summary>
    public string? Host { get; init; }

    /// <summary>Manual 时必填；默认 null。</summary>
    public int? Port { get; init; }

    /// <summary>逗号分隔的绕过列表；默认 null。</summary>
    public string? NoProxy { get; init; }

    /// <summary>是否使用代理认证；默认 false，凭证不落配置文件。</summary>
    public bool UseAuthentication { get; init; }
}

/// <summary>主窗口位置尺寸；null 表示居中（设计文档 §17）。</summary>
public sealed record WindowPlacement(double X, double Y, double Width, double Height)
{
    public bool Maximized { get; init; }
}

/// <summary>
/// 应用配置（设计文档 §17）。每个字段注释默认语义：null 表示“用户未设置，使用默认”。
/// </summary>
public sealed class AppSettings
{
    /// <summary>界面语言；默认 zh-CN。</summary>
    public string Language { get; set; } = "zh-CN";

    /// <summary>主题；System / Light / Dark，默认 System。</summary>
    public string Theme { get; set; } = "System";

    /// <summary>默认引擎；null = 使用首个可用引擎。</summary>
    public string? DefaultEngineId { get; set; }

    /// <summary>默认识别语言；默认 auto。</summary>
    public string DefaultLanguage { get; set; } = "auto";

    /// <summary>并发任务数；默认 1。</summary>
    public int MaxConcurrency { get; set; } = 1;

    /// <summary>默认导出格式；null = 使用 txt。</summary>
    public string? LastExportFormat { get; set; }

    /// <summary>上次导出目录；null = 每次询问。</summary>
    public string? LastExportDirectory { get; set; }

    /// <summary>导出是否包含坐标；默认关闭。</summary>
    public bool ExportIncludeCoordinates { get; set; }

    /// <summary>导出是否包含置信度；默认开启。</summary>
    public bool ExportIncludeConfidence { get; set; } = true;

    /// <summary>多页导出是否合并为单个文件；默认开启。</summary>
    public bool ExportMergePages { get; set; } = true;

    /// <summary>代理配置；默认直连（None）。</summary>
    public ProxySettings Proxy { get; set; } = new();

    /// <summary>清单源覆盖值（远程 URL 或本地路径）；null = 内置默认源。</summary>
    public string? CatalogSource { get; set; }

    /// <summary>启动时检查更新；默认开启。</summary>
    public bool CheckUpdatesOnStartup { get; set; } = true;

    /// <summary>关闭主窗口收进托盘；默认开启，仅在托盘可用时生效。</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>
    /// 调试模式：日志级别降为 Debug，记录下载/校验/安装的逐步耗时与决策；默认关闭。
    /// 只影响本地文件日志，不改变界面行为。
    /// </summary>
    public bool DebugMode { get; set; }

    /// <summary>主窗口位置尺寸；null = 居中。</summary>
    public WindowPlacement? MainWindowPlacement { get; set; }

    /// <summary>默认并发上限，避免端侧资源争抢（设计文档 §14.3）。</summary>
    public const int MaxConcurrencyLimit = 3;

    /// <summary>当前配置版本。旧版配置（缺字段）会在加载时做一次性迁移。</summary>
    public const int CurrentSettingsVersion = 1;

    /// <summary>配置版本；null 表示升级前写入的旧配置。</summary>
    public int? SettingsVersion { get; set; }

    /// <summary>
    /// 一次性配置迁移：旧版默认跟随系统代理，现改为默认直连（避免系统全局代理干扰下载）。
    /// 只迁移一次，用户之后仍可在设置里改回系统代理或手动。
    /// </summary>
    public void Migrate()
    {
        if (SettingsVersion is not null and >= CurrentSettingsVersion)
        {
            return;
        }

        if (Proxy.Mode == ProxyMode.System)
        {
            Proxy = Proxy with { Mode = ProxyMode.None };
        }

        SettingsVersion = CurrentSettingsVersion;
    }
}
