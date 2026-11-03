using Glyphix.Desktop.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>模型包导入的路径安全与清单格式校验（纯逻辑，不触碰真实压缩包）。</summary>
public sealed class ModelPackageTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "glyphix-package-root");

    [Theory]
    [InlineData("../escape.gguf")]
    [InlineData("nested/../../escape.gguf")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/windows/system32/evil.dll")]
    [InlineData("a//b.gguf")]
    [InlineData("./a.gguf")]
    [InlineData("")]
    public void ResolveInside_RejectsUnsafePaths(string relative)
    {
        Assert.Null(ModelPackageService.ResolveInside(Root, relative));
    }

    [Fact]
    public void ResolveInside_AllowsNestedFile()
    {
        var resolved = ModelPackageService.ResolveInside(Root, "1.0.0/sub/mmproj-model.gguf");

        Assert.NotNull(resolved);
        Assert.StartsWith(Path.GetFullPath(Root), resolved, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("mmproj-model.gguf", resolved, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveInside_AcceptsBackslashSeparatorsFromZip()
    {
        var resolved = ModelPackageService.ResolveInside(Root, "1.0.0\\det.onnx");

        Assert.NotNull(resolved);
        Assert.EndsWith("det.onnx", resolved, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("glyphix-model-package", 1, "paddleocr-vl-16", "paddleocr-vl-16-gguf", "1.6.0", true)]
    [InlineData("glyphix-model-package", 0, "paddleocr-vl-16", "paddleocr-vl-16-gguf", "1.6.0", false)]
    [InlineData("glyphix-model-package", 2, "paddleocr-vl-16", "paddleocr-vl-16-gguf", "1.6.0", false)]
    [InlineData("other-format", 1, "paddleocr-vl-16", "paddleocr-vl-16-gguf", "1.6.0", false)]
    [InlineData("glyphix-model-package", 1, "", "paddleocr-vl-16-gguf", "1.6.0", false)]
    [InlineData("glyphix-model-package", 1, "paddleocr-vl-16", "paddleocr-vl-16-gguf", "", false)]
    public void IsSupportedManifest_ValidatesFormatAndIdentity(
        string format,
        int formatVersion,
        string engineId,
        string modelId,
        string version,
        bool expected)
    {
        Assert.Equal(expected, ModelPackageService.IsSupportedManifest(format, formatVersion, engineId, modelId, version));
    }
}
