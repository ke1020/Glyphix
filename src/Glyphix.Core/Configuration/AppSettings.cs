using System.Text.Json.Serialization;
using Glyphix.Core.Domain;

namespace Glyphix.Core.Configuration;

/// <summary>
/// 旧版代理模式（v4 及更早）：只用于读取老配置，迁移后并入 <see cref="ProxySettings.Enabled"/>。
/// 运行期不再有「跟随系统」这种形态——只支持手动代理。
/// </summary>
public enum ProxyMode
{
    None,
    System,
    Manual
}

/// <summary>
/// 代理配置：只支持手动 HTTP 代理，用 <see cref="Enabled"/> 开关决定是否启用（设计文档 §13.2）。
/// 关闭时直连；打开后使用 <see cref="Host"/> + <see cref="Port"/>。
/// </summary>
public sealed record ProxySettings
{
    /// <summary>是否启用代理；默认 false（直连）。</summary>
    public bool Enabled { get; init; }

    /// <summary>启用时代理主机，可填 <c>127.0.0.1</c> 或 <c>http://127.0.0.1:7890</c>；默认 null。</summary>
    public string? Host { get; init; }

    /// <summary>启用时代理端口；默认 null。</summary>
    public int? Port { get; init; }

    /// <summary>逗号分隔的不走代理列表；默认 null。</summary>
    public string? NoProxy { get; init; }

    /// <summary>
    /// 旧版代理模式：仅用于读取 v4 及更早的配置，迁移时并入 <see cref="Enabled"/> 并清空，
    /// 因此不会再写回配置文件（老配置里 <c>"mode": "Manual"</c> 升级后仍是启用状态）。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProxyMode? Mode { get; init; }
}

/// <summary>
/// 一套可独立配置的模型接入（多平台：OpenAI 兼容端点 + 模型 + 独立密钥）。
/// <see cref="Id"/> 是稳定标识：改名不影响密钥键名与「当前接入」的指向。
/// </summary>
public sealed record AiProviderSettings
{
    /// <summary>稳定标识；创建后不再变化，密钥键名由它推导。</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>显示名，用户可改。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>平台预设键（openai / deepseek / dashscope / zhipu / moonshot / ollama / custom）。</summary>
    public string Platform { get; init; } = "openai";

    /// <summary>OpenAI 兼容端点（不含 <c>/chat/completions</c>）。</summary>
    public string BaseUrl { get; init; } = "https://api.openai.com/v1";

    /// <summary>模型名；为空视为未配置，运行时自动降级为关闭。</summary>
    public string Model { get; init; } = string.Empty;

    /// <summary>收敛空值/空白（配置可能被手改或来自旧版本）。</summary>
    public AiProviderSettings Normalize(string fallbackId) => this with
    {
        Id = string.IsNullOrWhiteSpace(Id) ? fallbackId : Id.Trim(),
        Name = string.IsNullOrWhiteSpace(Name) ? "OpenAI" : Name.Trim(),
        Platform = string.IsNullOrWhiteSpace(Platform) ? "openai" : Platform.Trim(),
        BaseUrl = string.IsNullOrWhiteSpace(BaseUrl) ? "https://api.openai.com/v1" : BaseUrl.Trim(),
        Model = Model?.Trim() ?? string.Empty
    };
}

/// <summary>
/// AI 后处理（在线大模型）配置（设计见 <c>docs/ai-postprocess-design.md</c> §10.1）。
/// 支持多平台接入：<see cref="Providers"/> 每项对应一套端点/模型/密钥，<see cref="ActiveProviderId"/> 决定实际使用哪一套。
/// API Key 不在此处：走 <c>ISecretStore</c>，键名见 <see cref="AiProviderSecretKey"/>。
/// </summary>
public sealed record AiPostProcessSettings
{
    /// <summary>旧版单接入的密钥键名；值本身不落配置文件与日志。</summary>
    public const string ApiKeySecretKey = AiProviderSecretKey.Legacy;

    /// <summary>多平台接入列表；为空时回退到旧版单接入字段（<see cref="BaseUrl"/> / <see cref="Model"/>）。</summary>
    public IReadOnlyList<AiProviderSettings> Providers { get; init; } = [];

    /// <summary>当前生效的接入 Id；为空或找不到时取第一项。</summary>
    public string? ActiveProviderId { get; init; }

    /// <summary>旧版单接入端点：保留做迁移与回退，规范化后与接入列表里的对应项一致。</summary>
    public string BaseUrl { get; init; } = "https://api.openai.com/v1";

    /// <summary>旧版单接入模型：保留做迁移与回退。</summary>
    public string Model { get; init; } = string.Empty;

    /// <summary>单片请求超时（秒）。</summary>
    public int TimeoutSeconds { get; init; } = 60;

    /// <summary>在线调用全局并发上限。</summary>
    public int MaxConcurrency { get; init; } = 1;

    /// <summary>只处理 confidence ≤ 该值的块；1.0 = 全部处理。</summary>
    public double ConfidenceThreshold { get; init; } = 1.0;

    /// <summary>单片块数上限。</summary>
    public int MaxBlocksPerChunk { get; init; } = 20;

    /// <summary>单片字符数上限。</summary>
    public int MaxCharsPerChunk { get; init; } = 2000;

    /// <summary>允许的字符丢失率（0.01 = 1%）。</summary>
    public double MaxCharacterLossRatio { get; init; } = 0.01;

    /// <summary>内存中保留原文摘要供对照（不导出）。</summary>
    public bool PreserveOriginal { get; init; } = true;

    /// <summary>当前生效的接入；没有任何接入时返回 null（回退到旧版单接入字段）。</summary>
    public AiProviderSettings? ResolveActiveProvider()
    {
        if (Providers is not { Count: > 0 } providers)
        {
            return null;
        }

        return providers.FirstOrDefault(provider =>
                   string.Equals(provider.Id, ActiveProviderId, StringComparison.Ordinal))
               ?? providers[0];
    }

    /// <summary>
    /// 把配置映射为任务快照用的选项对象：端点/模型/密钥键名都取当前接入。
    /// <see cref="AiPostProcessOptions.Enabled"/> 恒为 true——是否真的调用由各任务的
    /// <see cref="Domain.OcrTaskInput.AiPostProcess"/> 决定，这里只负责「能不能用」。
    /// </summary>
    public AiPostProcessOptions ToOptions()
    {
        var provider = ResolveActiveProvider();
        return new()
        {
            Enabled = true,
            BaseUrl = provider?.BaseUrl ?? BaseUrl,
            Model = provider?.Model ?? Model,
            ApiKeySecretKey = provider is null ? AiProviderSecretKey.Legacy : AiProviderSecretKey.For(provider.Id),
            TimeoutSeconds = TimeoutSeconds,
            MaxConcurrency = MaxConcurrency,
            ConfidenceThreshold = ConfidenceThreshold,
            MaxBlocksPerChunk = MaxBlocksPerChunk,
            MaxCharsPerChunk = MaxCharsPerChunk,
            MaxCharacterLossRatio = MaxCharacterLossRatio,
            PreserveOriginal = PreserveOriginal
        };
    }

    /// <summary>收敛非法值（配置可能被手改或来自旧版本），越界一律夹到安全区间；顺带补齐接入列表。</summary>
    public AiPostProcessSettings Normalize()
    {
        var baseUrl = string.IsNullOrWhiteSpace(BaseUrl) ? "https://api.openai.com/v1" : BaseUrl.Trim();
        var model = Model?.Trim() ?? string.Empty;

        var providers = (Providers is { Count: > 0 } list ? list : [])
            .Where(provider => provider is not null)
            .Select((provider, index) => provider.Normalize($"provider-{index + 1}"))
            .ToList();

        if (providers.Count == 0)
        {
            // 旧版只有一个接入：合成一条并沿用旧密钥键名，升级后不必重新填写 API Key。
            providers.Add(new AiProviderSettings
            {
                Id = AiProviderSecretKey.LegacyProviderId,
                Name = "OpenAI",
                Platform = "openai",
                BaseUrl = baseUrl,
                Model = model
            });
        }

        return this with
        {
            BaseUrl = baseUrl,
            Model = model,
            Providers = providers,
            ActiveProviderId = providers.Any(provider =>
                                   string.Equals(provider.Id, ActiveProviderId, StringComparison.Ordinal))
                ? ActiveProviderId
                : providers[0].Id,
            TimeoutSeconds = Math.Clamp(TimeoutSeconds, 5, 600),
            MaxConcurrency = Math.Clamp(MaxConcurrency, 1, 4),
            ConfidenceThreshold = Math.Clamp(ConfidenceThreshold, 0, 1),
            MaxBlocksPerChunk = Math.Clamp(MaxBlocksPerChunk, 1, 100),
            MaxCharsPerChunk = Math.Clamp(MaxCharsPerChunk, 200, 20_000),
            MaxCharacterLossRatio = Math.Clamp(MaxCharacterLossRatio, 0, 0.5)
        };
    }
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
    /// <summary>界面语言；null = 使用构建默认（国内版 zh-CN，国际版 en-US），用户选过之后才落盘。</summary>
    public string? Language { get; set; }

    /// <summary>
    /// 上次写入配置的构建版本（cn / intl）：与当前版本不一致时说明换了发行包，
    /// 加载时把 <see cref="Language"/> 置空，让界面回到新版本的默认语言。
    /// </summary>
    public string? BuildEdition { get; set; }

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

    /// <summary>AI 后处理配置；默认关闭。</summary>
    public AiPostProcessSettings AiPostProcess { get; set; } = new();

    /// <summary>默认并发上限，避免端侧资源争抢（设计文档 §14.3）。</summary>
    public const int MaxConcurrencyLimit = 3;

    /// <summary>当前配置版本。旧版配置（缺字段）会在加载时做一次性迁移。</summary>
    /// <remarks>
    /// v2 新增 AI 后处理分节（默认关闭），不改变任何既有字段语义；
    /// v3 把 AI 单接入字段迁移为多平台接入列表（沿用原端点/模型/密钥键名）；
    /// v5 代理只保留「手动代理 + 开关」，旧的三态 mode 并入 enabled。
    /// </remarks>
    public const int CurrentSettingsVersion = 5;

    /// <summary>配置版本；null 表示升级前写入的旧配置。</summary>
    public int? SettingsVersion { get; set; }

    /// <summary>
    /// 逐级配置迁移。每段只在「从更旧版本升级」时执行一次，
    /// 避免已升级用户主动改回的选项在下次启动时又被覆盖。
    /// </summary>
    public void Migrate()
    {
        if (SettingsVersion is not null and >= CurrentSettingsVersion)
        {
            return;
        }

        var version = SettingsVersion ?? 0;

        // v2：补齐 AI 后处理分节（老配置没有该节点时为默认值，保持关闭）。
        if (version < 2)
        {
            AiPostProcess = (AiPostProcess ?? new AiPostProcessSettings()).Normalize();
        }

        // v3：AI 支持多平台接入：旧版单接入（端点 + 模型）迁移成接入列表的第一项，沿用旧密钥键名。
        if (version < 3)
        {
            AiPostProcess = (AiPostProcess ?? new AiPostProcessSettings()).Normalize();
        }

        // v5：代理只保留手动代理：旧的三态 mode 并入开关。只有 Manual 视为启用，
        // System/None 一律直连——不再读取系统代理，避免被系统全局代理带偏下载链路。
        if (version < 5)
        {
            Proxy = MigrateProxy(Proxy);
        }

        SettingsVersion = CurrentSettingsVersion;
    }

    /// <summary>把旧版三态 mode 折成开关；已填的地址/端口原样保留，方便用户再次打开。</summary>
    private static ProxySettings MigrateProxy(ProxySettings? proxy)
    {
        var value = proxy ?? new ProxySettings();
        if (value.Mode is not { } legacy)
        {
            return value;
        }

        return value with { Enabled = legacy == ProxyMode.Manual, Mode = null };
    }
}
