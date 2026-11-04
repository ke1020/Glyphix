using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Microsoft.Extensions.Logging;

namespace Glyphix.Media;

/// <summary>引擎注册表刷新入口：清单刷新后由 UI 层调用（清单拉取属于 Glyphix.Ai）。</summary>
public interface IEngineRegistryUpdater
{
    /// <summary>引擎集合变化（清单刷新）后触发，供下拉框等 UI 重建选项。</summary>
    event EventHandler? Changed;

    void Update(IReadOnlyList<EngineDescriptor> descriptors);
}

/// <summary>引擎注册表（设计文档 §10.1）：领域描述与 IOcrEngine 实例一一对应。</summary>
public sealed class EngineRegistry : IEngineRegistry, IEngineRegistryUpdater, IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, IOcrEngine> _engines = new(StringComparer.Ordinal);
    private readonly ILoggerFactory _loggerFactory;
    private readonly MediaOptions _options;
    private IReadOnlyList<EngineDescriptor> _descriptors = [];

    public EngineRegistry(MediaOptions options, ILoggerFactory loggerFactory)
    {
        _options = options;
        _loggerFactory = loggerFactory;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<EngineDescriptor> GetEngines()
    {
        lock (_gate)
        {
            return _descriptors;
        }
    }

    public EngineDescriptor? Find(string engineId)
    {
        if (string.IsNullOrWhiteSpace(engineId))
        {
            return null;
        }

        lock (_gate)
        {
            return _descriptors.FirstOrDefault(d => string.Equals(d.Id, engineId, StringComparison.Ordinal));
        }
    }

    public IOcrEngine? Resolve(string engineId)
    {
        if (string.IsNullOrWhiteSpace(engineId))
        {
            return null;
        }

        lock (_gate)
        {
            return _engines.TryGetValue(engineId, out var engine) ? engine : null;
        }
    }

    public void Update(IReadOnlyList<EngineDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);

        lock (_gate)
        {
            foreach (var engine in _engines.Values)
            {
                (engine as IDisposable)?.Dispose();
            }

            _engines.Clear();
            foreach (var descriptor in descriptors)
            {
                _engines[descriptor.Id] = CreateEngine(descriptor);
            }

            _descriptors = [.. descriptors];
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>按清单声明的 adapter 选择推理实现；未声明 adapter 的引擎保持桩实现。</summary>
    private IOcrEngine CreateEngine(EngineDescriptor descriptor) => descriptor.Adapter switch
    {
        "ppocr-onnx" => new PpOcr.PpOcrEngine(
            descriptor, _options, _loggerFactory.CreateLogger<PpOcr.PpOcrEngine>()),
        "paddleocr-vl-llamacpp" => new PaddleOcrVl.PaddleOcrVlEngine(
            descriptor, _options, _loggerFactory.CreateLogger<PaddleOcrVl.PaddleOcrVlEngine>()),
        "minicpm-ocr-llamacpp" => new MiniCpmOcr.MiniCpmOcrEngine(
            descriptor, _options, _loggerFactory.CreateLogger<MiniCpmOcr.MiniCpmOcrEngine>()),
        "xiaomi-ocr-llamacpp" => new XiaomiOcr.XiaomiOcrEngine(
            descriptor, _options, _loggerFactory.CreateLogger<XiaomiOcr.XiaomiOcrEngine>()),
        _ => new StubOcrEngine(descriptor, _options, _loggerFactory.CreateLogger<StubOcrEngine>())
    };

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var engine in _engines.Values)
            {
                (engine as IDisposable)?.Dispose();
            }

            _engines.Clear();
        }
    }
}
