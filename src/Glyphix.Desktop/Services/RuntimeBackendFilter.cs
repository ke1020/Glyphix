using Glyphix.Platform;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 运行时后端变体的可安装性判断：下拉框只保留本机驱动/硬件能跑起来的后端。
/// <para>
/// 只对能可靠探测的族下结论（<c>cuda</c> / <c>vulkan</c> / <c>rocm</c> / <c>metal</c>）；
/// <c>sycl</c>、<c>openvino</c> 这类无法从驱动侧判断的保持可见——宁可多列一个，
/// 也不把用户机器上真能装的变体藏起来。<see cref="NativeCapabilities.AvailableBackends"/> 为 null
/// （未探测）时全部可见。
/// </para>
/// </summary>
public static class RuntimeBackendFilter
{
    /// <summary>该后端变体在本机是否值得列出（可安装）。</summary>
    public static bool IsSupported(string backend, NativeCapabilities capabilities)
    {
        if (string.IsNullOrWhiteSpace(backend) || capabilities.AvailableBackends is not { } available)
        {
            return true;
        }

        var tokens = backend.Split(
            ['-', '_'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var family = tokens.Length == 0 ? "cpu" : tokens[0].ToLowerInvariant();

        return family switch
        {
            "cpu" => true,
            "metal" => available.Contains("metal"),
            "cuda" => available.Contains("cuda") && CudaDriverSupports(tokens, capabilities.CudaDriverMajor),
            "vulkan" => available.Contains("vulkan"),
            "rocm" or "hip" => available.Contains("rocm"),
            _ => true
        };
    }

    /// <summary>CUDA 12.x 需要 550+ 驱动，13.x 需要 580+；驱动版本未知时不拦。</summary>
    private static bool CudaDriverSupports(string[] tokens, int? driverMajor)
    {
        if (driverMajor is not { } major)
        {
            return true;
        }

        var required = tokens.Length > 1 && tokens[1].StartsWith("13", StringComparison.Ordinal) ? 580 : 550;
        return major >= required;
    }
}
