using Glyphix.Core.Domain;

namespace Glyphix.Core.Contracts;

/// <summary>引擎注册表（设计文档 §10.1）。</summary>
public interface IEngineRegistry
{
    IReadOnlyList<EngineDescriptor> GetEngines();

    EngineDescriptor? Find(string engineId);

    IOcrEngine? Resolve(string engineId);
}

/// <summary>单个引擎的推理入口；实现位于 Glyphix.Media。</summary>
public interface IOcrEngine
{
    EngineDescriptor Descriptor { get; }

    Task<OcrResult> RecognizeAsync(
        OcrTaskInput input,
        EffectiveOcrParameters parameters,
        IProgress<OcrProgress>? progress,
        CancellationToken token);
}

/// <summary>引擎领域异常：携带本地化文案键与可选错误码，VM 不展示 ex.Message。</summary>
public sealed class OcrEngineException : Exception
{
    public OcrEngineException(string messageKey, string? errorCode = null, string? detail = null)
        : base(detail ?? messageKey)
    {
        MessageKey = messageKey;
        ErrorCode = errorCode;
    }

    public string MessageKey { get; }

    public string? ErrorCode { get; }
}

/// <summary>批量执行（设计文档 §10.4）。</summary>
public interface IBatchRunner
{
    Task RunAsync(
        BatchRequest request,
        IProgress<BatchProgress>? progress,
        CancellationToken token);
}
