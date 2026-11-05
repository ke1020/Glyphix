using Glyphix.Core.Domain;

namespace Glyphix.Core.Contracts;

/// <summary>
/// AI 后处理入口（设计见 <c>docs/ai-postprocess-design.md</c> §4.1）：
/// 在引擎产出 IR 之后、结果入库之前做格式类修正，不得改变事实内容。
/// </summary>
/// <remarks>
/// 实现必须保证 fail-open：调用失败、超时、模型输出不合规时，返回与原结果等价的
/// <see cref="AiPostProcessOutcome.Result"/> 并通过 <see cref="AiPostProcessOutcome.Warnings"/> 说明原因，
/// 不得把后处理失败升级为任务失败。关闭能力时使用空实现，直接返回原结果。
/// </remarks>
public interface IAiPostProcessor
{
    Task<AiPostProcessOutcome> ProcessAsync(
        AiPostProcessRequest request,
        IProgress<OcrProgress>? progress,
        CancellationToken token);
}
