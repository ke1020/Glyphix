using Glyphix.Core.Domain;

namespace Glyphix.Platform;

/// <summary>
/// 更新检查（设计文档 §6.11）：读 <c>update.json</c> 比较版本，失败不阻塞使用。
/// 具体实现由桌面层提供（HTTPS + 代理），平台层不再持有占位实现。
/// </summary>
public interface IUpdateService
{
    /// <param name="force">
    /// true：用户手动点「立即检查」，跳过本地节流；
    /// false：启动检查，10 分钟内重复调用直接复用上次结果，避免频繁打清单。
    /// </param>
    Task<UpdateCheckResult> CheckAsync(bool force, CancellationToken token);
}