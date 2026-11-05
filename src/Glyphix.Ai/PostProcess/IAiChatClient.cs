namespace Glyphix.Ai.PostProcess;

/// <summary>一次对话补全请求（单个分片）。</summary>
public sealed record AiChatRequest
{
    /// <summary>OpenAI 兼容端点（不含 <c>/chat/completions</c>）。</summary>
    public required string BaseUrl { get; init; }

    /// <summary>模型名。</summary>
    public required string Model { get; init; }

    /// <summary>系统提示词（固定规则，见设计附录 A）。</summary>
    public required string SystemPrompt { get; init; }

    /// <summary>用户内容（分片 JSON）。</summary>
    public required string UserContent { get; init; }

    /// <summary>单次请求超时（秒）。</summary>
    public int TimeoutSeconds { get; init; } = 60;

    /// <summary>429/5xx 的重试间隔；测试里可设为 0 以跳过等待。</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// 在线对话补全（设计 §7）：返回模型原始文本内容，JSON 解析由调用方负责。
/// 失败一律抛 <see cref="Core.Domain.AiPostProcessException"/>，调用方据此做 fail-open。
/// </summary>
public interface IAiChatClient
{
    Task<string> CompleteAsync(string apiKey, AiChatRequest request, CancellationToken token);
}
