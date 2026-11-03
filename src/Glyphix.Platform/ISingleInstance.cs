namespace Glyphix.Platform;

/// <summary>实例间消息（第二实例把文件路径转发给第一实例）。</summary>
public sealed record InstanceMessage(IReadOnlyList<string> Arguments);

public interface IInstanceChannel
{
    event EventHandler<InstanceMessage>? MessageReceived;

    Task SendAsync(InstanceMessage message, CancellationToken token);
}

/// <summary>单实例（设计文档 §6.6）：锁残留时启动尝试连接，失败即接管。</summary>
public interface ISingleInstance
{
    bool TryAcquire(out IInstanceChannel? channel);

    Task ForwardAsync(IReadOnlyList<string> args, CancellationToken token);
}

/// <summary>文件关联状态（设计文档 §6.7）；失败不阻塞启动。</summary>
public enum FileAssociationState
{
    Registered,
    NotRegistered,
    Unsupported,
    Unknown
}

public interface IFileAssociation
{
    Task<FileAssociationState> GetStateAsync(CancellationToken token);

    /// <summary>注册失败返回 false 并记录日志，不抛异常。</summary>
    Task<bool> RegisterAsync(CancellationToken token);
}
