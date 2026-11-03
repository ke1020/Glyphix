namespace Glyphix.Platform;

public sealed record SecretResult(bool Success, bool Persisted, string? MessageKey);

public sealed record SecretReadResult(bool Success, string? Secret, string? MessageKey);

/// <summary>
/// 凭证存取（设计文档 §6.5）：凭证不写配置文件、不写日志、不进入 DownloadRequest。
/// 实现中的阻塞平台调用必须包装为异步。
/// </summary>
public interface ISecretStore
{
    Task<SecretResult> SaveAsync(string key, string secret, CancellationToken token);

    Task<SecretReadResult> ReadAsync(string key, CancellationToken token);

    Task DeleteAsync(string key, CancellationToken token);

    bool IsAvailable { get; }
}
