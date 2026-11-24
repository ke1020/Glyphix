namespace Glyphix.Platform;

public sealed record NativeCapabilities(
    bool CpuOk,
    bool GpuAvailable,
    string GpuBackend,
    IReadOnlyList<string> MissingLibraries)
{
    public static NativeCapabilities Unknown { get; } = new(false, false, "None", []);

    /// <summary>
    /// 本机驱动层面支持的后端族（<c>cpu</c> / <c>cuda</c> / <c>vulkan</c> / <c>metal</c> / <c>rocm</c>）。
    /// 用于「只列出本机能安装的运行时变体」；为 null 表示未探测，调用方应保持全部可见。
    /// </summary>
    public IReadOnlySet<string>? AvailableBackends { get; init; }

    /// <summary>NVIDIA 驱动主版本号（CUDA 12 需 550+，CUDA 13 需 580+）；未知为 null。</summary>
    public int? CudaDriverMajor { get; init; }
}

/// <summary>原生依赖探测（设计文档 §6.10）：只探测不安装，启动后一次并缓存。</summary>
public interface INativeDependencyProbe
{
    Task<NativeCapabilities> ProbeAsync(CancellationToken token);
}
