namespace Glyphix.Core.Contracts;

/// <summary>清单源状态（供引擎中心顶部状态条显示，不泄漏实现细节）。</summary>
public interface ICatalogStatus
{
    string? SourceDescription { get; }

    bool UsingCache { get; }

    bool UsingEmbedded { get; }

    string? LastErrorMessageKey { get; }
}

/// <summary>清单不可用异常：失败必须落地（规范 §2 第 4 条），VM 负责转成可行动提示。</summary>
public sealed class CatalogException : Exception
{
    public CatalogException(string messageKey, string? detail = null)
        : base(detail ?? messageKey) => MessageKey = messageKey;

    public string MessageKey { get; }
}
