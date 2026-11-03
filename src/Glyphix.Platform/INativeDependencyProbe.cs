namespace Glyphix.Platform;

public sealed record NativeCapabilities(
    bool CpuOk,
    bool GpuAvailable,
    string GpuBackend,
    IReadOnlyList<string> MissingLibraries)
{
    public static NativeCapabilities Unknown { get; } = new(false, false, "None", []);
}

/// <summary>原生依赖探测（设计文档 §6.10）：只探测不安装，启动后一次并缓存。</summary>
public interface INativeDependencyProbe
{
    Task<NativeCapabilities> ProbeAsync(CancellationToken token);
}
