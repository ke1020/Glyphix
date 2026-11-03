namespace Glyphix.Core.Domain;

/// <summary>安装失败异常：携带本地化文案键，VM 展示可行动提示并提供重试（设计文档 §10.3）。</summary>
public sealed class ModelInstallException : Exception
{
    public ModelInstallException(string messageKey, string? errorCode = null, string? detail = null)
        : base(detail ?? messageKey)
    {
        MessageKey = messageKey;
        ErrorCode = errorCode;
    }

    public string MessageKey { get; }

    public string? ErrorCode { get; }
}
