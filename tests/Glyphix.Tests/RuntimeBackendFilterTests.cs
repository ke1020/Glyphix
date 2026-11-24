using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Platform;
using Glyphix.Platform;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 运行时后端变体的预筛选：下拉框只列本机驱动/硬件能装的变体，
/// 探测不了的族保持可见，未探测时全部可见。
/// </summary>
public sealed class RuntimeBackendFilterTests
{
    private static NativeCapabilities Caps(string[] families, int? driverMajor = null) =>
        new(true, false, "None", [])
        {
            AvailableBackends = new HashSet<string>(families, StringComparer.OrdinalIgnoreCase),
            CudaDriverMajor = driverMajor
        };

    [Fact]
    public void CudaVariants_FilteredByDriverMajor()
    {
        // 560 的驱动能跑 CUDA 12.x，跑不了需要 580+ 的 CUDA 13.x。
        var caps = Caps(["cpu", "cuda"], driverMajor: 560);

        Assert.True(RuntimeBackendFilter.IsSupported("cpu", caps));
        Assert.True(RuntimeBackendFilter.IsSupported("cuda-12.4", caps));
        Assert.False(RuntimeBackendFilter.IsSupported("cuda-13.5", caps));
    }

    [Fact]
    public void CudaDriverUnknown_KeepsCudaVariants()
    {
        var caps = Caps(["cpu", "cuda"], driverMajor: null);

        Assert.True(RuntimeBackendFilter.IsSupported("cuda-12.4", caps));
        Assert.True(RuntimeBackendFilter.IsSupported("cuda-13.5", caps));
    }

    [Fact]
    public void MissingDrivers_HideThoseFamilies_ButKeepUndetectableOnes()
    {
        var caps = Caps(["cpu"]);

        Assert.False(RuntimeBackendFilter.IsSupported("vulkan", caps));
        Assert.False(RuntimeBackendFilter.IsSupported("rocm-10.0", caps));
        Assert.False(RuntimeBackendFilter.IsSupported("metal", caps));
        // sycl / openvino 无法从驱动侧判断：保持可见，宁可多列也不把能装的藏起来。
        Assert.True(RuntimeBackendFilter.IsSupported("sycl-fp16", caps));
        Assert.True(RuntimeBackendFilter.IsSupported("openvino-2026.4.1", caps));
    }

    [Fact]
    public void NotProbed_KeepsEverythingVisible()
    {
        var caps = NativeCapabilities.Unknown;

        Assert.True(RuntimeBackendFilter.IsSupported("cuda-13.5", caps));
        Assert.True(RuntimeBackendFilter.IsSupported("vulkan", caps));
    }

    [Theory]
    [InlineData("551.61", 551)]
    [InlineData("550.54.14", 550)]
    [InlineData("580.65.06", 580)]
    [InlineData("", null)]
    [InlineData("not-a-version", null)]
    public void ParseDriverMajor_ReadsNvidiaVersion(string version, int? expected)
    {
        Assert.Equal(expected, NativeDependencyProbe.ParseDriverMajor(version));
    }
}
