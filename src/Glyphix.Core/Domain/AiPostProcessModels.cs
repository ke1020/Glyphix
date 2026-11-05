namespace Glyphix.Core.Domain;

/// <summary>
/// AI 接入的密钥键名规则（设计 §10.2）：每个接入一条独立密钥，互不覆盖。
/// 旧版单接入沿用原键名，老配置升级后不必重新填写。
/// Domain 不反向依赖 Configuration，因此键名前缀放在这里作为唯一事实来源。
/// </summary>
public static class AiProviderSecretKey
{
    /// <summary>迁移出来的旧版单接入 Id（固定的，不随用户改名变化）。</summary>
    public const string LegacyProviderId = "default";

    /// <summary>旧版单接入的密钥键名，也是其它接入键名的前缀。</summary>
    public const string Legacy = "ai-postprocess.api-key";

    /// <summary>取某个接入的密钥键名；空 Id 与旧版 Id 都映射到旧键名。</summary>
    public static string For(string? providerId) =>
        string.IsNullOrWhiteSpace(providerId)
        || string.Equals(providerId, LegacyProviderId, StringComparison.Ordinal)
            ? Legacy
            : $"{Legacy}.{providerId}";
}

/// <summary>
/// AI 后处理选项（在线大模型，设计文档见 <c>docs/ai-postprocess-design.md</c> §10.1）。
/// 默认关闭：<see cref="Enabled"/> 为 false 时不得发起任何网络请求。
/// </summary>
public sealed record AiPostProcessOptions
{
    /// <summary>总开关；关闭时注册空实现，全链路零开销。</summary>
    public bool Enabled { get; init; }

    /// <summary>OpenAI 兼容端点（不含 <c>/chat/completions</c>）。</summary>
    public string BaseUrl { get; init; } = "https://api.openai.com/v1";

    /// <summary>模型名；为空视为未配置。</summary>
    public string Model { get; init; } = string.Empty;

    /// <summary>密钥在凭证库中的键名；由当前接入决定（见 <see cref="AiProviderSecretKey"/>）。</summary>
    public string ApiKeySecretKey { get; init; } = AiProviderSecretKey.Legacy;

    /// <summary>单片请求超时（秒）。</summary>
    public int TimeoutSeconds { get; init; } = 60;

    /// <summary>在线调用的全局并发上限；与识别的文件级并发解耦。</summary>
    public int MaxConcurrency { get; init; } = 1;

    /// <summary>只处理 confidence ≤ 该值的块；1.0 表示全部处理。</summary>
    public double ConfidenceThreshold { get; init; } = 1.0;

    /// <summary>单片的块数上限。</summary>
    public int MaxBlocksPerChunk { get; init; } = 20;

    /// <summary>单片的字符数上限（按块文本长度累计）。</summary>
    public int MaxCharsPerChunk { get; init; } = 2000;

    /// <summary>校验闸门：允许的字符丢失率（0.01 = 1%，规范 §4.6）。</summary>
    public double MaxCharacterLossRatio { get; init; } = 0.01;

    /// <summary>结果中保留原文摘要供对照（仅内存，不导出）。</summary>
    public bool PreserveOriginal { get; init; } = true;
}

/// <summary>一次后处理请求：待处理的识别结果 + 选项快照（选项在任务开始时确定，运行中改设置不影响本次）。</summary>
public sealed record AiPostProcessRequest(OcrResult Result, AiPostProcessOptions Options);

/// <summary>
/// 后处理结果：<paramref name="Result"/> 一定可直接入库——未启用、全部被拒或调用失败时与原结果等价，
/// 失败信息通过 <paramref name="Warnings"/> 追加到结果里（fail-open）。
/// </summary>
public sealed record AiPostProcessOutcome(
    OcrResult Result,
    IReadOnlyList<AiBlockDecision> Decisions,
    IReadOnlyList<OcrWarning> Warnings);

/// <summary>候选块：IR 里没有稳定 id，用「页码 + 页内序号」作为引用键（设计 §5）。</summary>
public sealed record AiCandidateBlock(int PageNumber, int BlockIndex, OcrBlock Block);

/// <summary>一次分片：片序号 + 片内候选块（保持阅读顺序）。</summary>
public sealed record AiChunk(int Index, IReadOnlyList<AiCandidateBlock> Blocks);

/// <summary>
/// 模型返回的块级编辑。只有白名单字段（文本 / 层级 / 列表项 / 表格 / 不确定标记），
/// 坐标、置信度、阅读顺序不在类型里，从结构上禁止被模型改写。
/// </summary>
public sealed record AiBlockEdit(
    int PageNumber,
    int BlockIndex,
    string? Text = null,
    int? Level = null,
    IReadOnlyList<string>? Items = null,
    IReadOnlyList<IReadOnlyList<string>>? Table = null,
    bool Uncertain = false);

/// <summary>块级决策结果：接受或拒绝，拒绝原因取 <see cref="AiRejectReason"/> 枚举名。</summary>
public enum AiBlockOutcome
{
    Accepted,
    Rejected
}

/// <summary>拒绝原因（ASCII，进日志与任务日志页，不进 UI 文案键，避免文案爆炸）。</summary>
public enum AiRejectReason
{
    UnknownBlock,
    DuplicateEdit,
    /// <summary>模型返回了与原文等价的文本（未做任何改动）。</summary>
    NoChange,
    EmptyText,
    CharacterLoss,
    NumberMismatch,
    TableShapeMismatch,
    LengthOutOfRange,
    InvalidLevel,
    InvalidItems
}

/// <summary>块级决策（设计 §4.3）。</summary>
public sealed record AiBlockDecision(
    int PageNumber,
    int BlockIndex,
    AiBlockOutcome Outcome,
    string Reason)
{
    public static AiBlockDecision Accept(int pageNumber, int blockIndex) =>
        new(pageNumber, blockIndex, AiBlockOutcome.Accepted, "Accepted");

    public static AiBlockDecision Reject(int pageNumber, int blockIndex, AiRejectReason reason) =>
        new(pageNumber, blockIndex, AiBlockOutcome.Rejected, reason.ToString());

    /// <summary>
    /// 只写回「不确定」标记（<c>notes</c> 驱动，不改文本）：也算一条写回决策，
    /// 否则任务日志的接受数与编排层日志对不上。
    /// </summary>
    public static AiBlockDecision MarkUncertain(int pageNumber, int blockIndex) =>
        new(pageNumber, blockIndex, AiBlockOutcome.Accepted, "UncertainOnly");
}

/// <summary>校验闸门输出：接受的编辑（已归一，可直接合并）+ 全部决策。</summary>
public sealed record AiValidationResult(
    IReadOnlyList<AiBlockEdit> Accepted,
    IReadOnlyList<AiBlockDecision> Decisions);

/// <summary>在线调用失败分类；VM/日志只展示 <see cref="AiPostProcessException.MessageKey"/>。</summary>
public enum AiPostProcessError
{
    /// <summary>401 / 403：密钥无效或权限不足。</summary>
    Auth,

    /// <summary>404：模型名或端点路径不对。</summary>
    ModelNotFound,

    /// <summary>429：限流（已重试一次仍失败）。</summary>
    RateLimited,

    /// <summary>5xx：服务端错误（已重试一次仍失败）。</summary>
    Server,

    /// <summary>超时（非用户取消）。</summary>
    Timeout,

    /// <summary>网络层失败（DNS、连接被拒等）。</summary>
    Network,

    /// <summary>其他 4xx：请求不合法。</summary>
    InvalidRequest,

    /// <summary>响应不是预期的 JSON 结构，或内容为空。</summary>
    InvalidResponse,

    /// <summary>服务端不支持 <c>response_format</c>，需去掉该字段重试。</summary>
    UnsupportedResponseFormat
}

/// <summary>
/// 后处理调用异常：携带本地化文案键与状态码，<see cref="Exception.Message"/> 不面向用户。
/// </summary>
public sealed class AiPostProcessException : Exception
{
    public AiPostProcessException(
        string messageKey,
        AiPostProcessError reason,
        int? statusCode = null,
        string? detail = null)
        : base(detail ?? messageKey)
    {
        MessageKey = messageKey;
        Reason = reason;
        StatusCode = statusCode;
    }

    public string MessageKey { get; }

    public AiPostProcessError Reason { get; }

    public int? StatusCode { get; }
}
