using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;

namespace Glyphix.Ai.PostProcess;

/// <summary>
/// 空实现（设计 §3）：AI 后处理关闭时使用，直接返回原结果，零网络、零分配。
/// 由 <see cref="AiServiceCollectionExtensions"/> 默认注册；启用真实实现后仍保留作为回滚开关。
/// </summary>
public sealed class NullAiPostProcessor : IAiPostProcessor
{
    public Task<AiPostProcessOutcome> ProcessAsync(
        AiPostProcessRequest request,
        IProgress<OcrProgress>? progress,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);

        return Task.FromResult(new AiPostProcessOutcome(request.Result, [], []));
    }
}
