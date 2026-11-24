using Glyphix.Media.LlamaCpp;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// <c>gpuLayers</c> 的取值优先级：模型 meta 写了就以它为准（哪怕写 0），
/// 没写才交给运行时探测（<see cref="LlamaServerOptions.AutoGpuLayers"/>）。
/// </summary>
public sealed class LlamaServerOptionsTests
{
    [Fact]
    public void WithoutMetaFile_AutoGpuLayersStaysOn()
    {
        using var root = new TempDirectory();

        var loaded = LlamaServerOptions.Load(root.Path, "demo.meta.json", new LlamaServerOptions());

        Assert.True(loaded.AutoGpuLayers);
        Assert.Equal(RuntimeGpuCapability.CpuLayers, loaded.GpuLayers);
    }

    [Theory]
    [InlineData("""{"gpuLayers": 20}""", 20)]
    [InlineData("""{"gpuLayers": 0}""", 0)]
    [InlineData("""{"gpuLayers": 999}""", 999)]
    public void ExplicitGpuLayers_DisablesAuto(string json, int expected)
    {
        using var root = new TempDirectory();
        File.WriteAllText(Path.Combine(root.Path, "demo.meta.json"), json);

        var loaded = LlamaServerOptions.Load(root.Path, "demo.meta.json", new LlamaServerOptions());

        Assert.False(loaded.AutoGpuLayers);
        Assert.Equal(expected, loaded.GpuLayers);
    }

    [Fact]
    public void UnrelatedFields_KeepAutoOn()
    {
        using var root = new TempDirectory();
        File.WriteAllText(Path.Combine(root.Path, "demo.meta.json"), """{"contextSize": 4096}""");

        var loaded = LlamaServerOptions.Load(root.Path, "demo.meta.json", new LlamaServerOptions());

        Assert.True(loaded.AutoGpuLayers);
        Assert.Equal(4096, loaded.ContextSize);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "glyphix-options-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
