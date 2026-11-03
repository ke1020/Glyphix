using Glyphix.Core.Domain;

namespace Glyphix.Platform;

/// <summary>更新检查（设计文档 §6.11）：失败不阻塞使用，不支持的平台返回 NotSupported。</summary>
public interface IUpdateService
{
    Task<UpdateCheckResult> CheckAsync(CancellationToken token);
}
