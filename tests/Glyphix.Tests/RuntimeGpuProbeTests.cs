using Glyphix.Media.LlamaCpp;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 运行时 GPU 后端探测：只有目录里出现 CUDA / Vulkan / Metal 等后端库才算 GPU 版，
/// CPU 版（只有 <c>libggml-cpu-*</c>）必须判成 None，否则 <c>-ngl</c> 会白设。
/// </summary>
public sealed class RuntimeGpuProbeTests
{
    [Fact]
    public void CpuOnlyRuntime_IsNotDetectedAsGpu()
    {
        using var root = new TempDirectory();
        Write(root.Path, "libggml-cpu-haswell.so");
        Write(root.Path, "libggml-base.so.0.28.0");
        Write(root.Path, "llama-server");

        var capability = RuntimeGpuProbe.Detect(root.Path);

        Assert.Equal(RuntimeGpuBackend.None, capability.Backend);
        Assert.Empty(capability.Libraries);
        Assert.False(capability.Usable);
    }

    [Theory]
    [InlineData("libggml-cuda.so.0.1", RuntimeGpuBackend.Cuda)]
    [InlineData("ggml-cuda.dll", RuntimeGpuBackend.Cuda)]
    [InlineData("libggml-vulkan.so", RuntimeGpuBackend.Vulkan)]
    [InlineData("ggml-vulkan.dll", RuntimeGpuBackend.Vulkan)]
    [InlineData("libggml-metal.dylib", RuntimeGpuBackend.Metal)]
    [InlineData("libggml-hip.so.6", RuntimeGpuBackend.Hip)]
    public void BackendLibrary_IsRecognized(string fileName, RuntimeGpuBackend expected)
    {
        using var root = new TempDirectory();
        Write(root.Path, fileName);

        var capability = RuntimeGpuProbe.Detect(root.Path);

        Assert.Equal(expected, capability.Backend);
        Assert.Contains(fileName, capability.Libraries);
    }

    [Fact]
    public void NestedLibraryDirectory_IsAlsoScanned()
    {
        using var root = new TempDirectory();
        Write(Path.Combine(root.Path, "lib"), "libggml-cuda.so");

        Assert.Equal(RuntimeGpuBackend.Cuda, RuntimeGpuProbe.Detect(root.Path).Backend);
    }

    [Fact]
    public void MissingDirectory_ReturnsNone()
    {
        Assert.Equal(RuntimeGpuBackend.None, RuntimeGpuProbe.Detect(null).Backend);
        Assert.Equal(RuntimeGpuBackend.None, RuntimeGpuProbe.Detect(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).Backend);
    }

    [Fact]
    public void Usable_RequiresBothLibrariesAndDriver()
    {
        using var root = new TempDirectory();
        Write(root.Path, "libggml-cuda.so.0.1");

        var capability = RuntimeGpuProbe.Detect(root.Path);

        // 驱动是否就绪取决于跑测试的机器；两者都满足才算可用。
        Assert.Equal(capability.DriverAvailable, capability.Usable);
    }

    private static void Write(string directory, string fileName)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, fileName), []);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "glyphix-gpu-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // 测试清理失败不影响结论。
            }
        }
    }
}
