using Glyphix.Core.Domain;
using Glyphix.Desktop.ViewModels;
using Xunit;

namespace Glyphix.Tests;

/// <summary>渲染区把图片块裁图的相对文件名换成绝对路径（预览依赖它显示图片）。</summary>
public sealed class MarkdownPreviewImagesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"glyphix-md-{Guid.NewGuid():N}");

    public MarkdownPreviewImagesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void ReplaceImageReferences_UsesAbsolutePathOfExistingCrop()
    {
        var crop = Path.Combine(_root, "p1-0.jpg");
        File.WriteAllBytes(crop, [0xFF, 0xD8, 0xFF]);

        var markdown = string.Join('\n', "正文", "![](p1-0.jpg)", "![](missing.jpg)");
        var blocks = new[] { ImageBlock("p1-0.jpg") };

        var preview = ResultPreviewViewModel.ReplaceImageReferences(markdown, blocks, _root);

        Assert.Contains($"![]({crop.Replace('\\', '/')})", preview, StringComparison.Ordinal);
        // 缺图的引用保持原样，交给解析器占位，不产生错误路径。
        Assert.Contains("![](missing.jpg)", preview, StringComparison.Ordinal);
    }

    [Fact]
    public void ReplaceImageReferences_ResolvesRelativeBlockPathAgainstRoot()
    {
        File.WriteAllBytes(Path.Combine(_root, "p2-3.png"), [0x89, 0x50]);

        var preview = ResultPreviewViewModel.ReplaceImageReferences(
            "![](p2-3.png)",
            [ImageBlock("p2-3.png")],
            _root);

        Assert.Contains("![](", preview, StringComparison.Ordinal);
        Assert.DoesNotContain("![](p2-3.png)", preview, StringComparison.Ordinal);
        Assert.Contains("p2-3.png", preview, StringComparison.Ordinal);
    }

    [Fact]
    public void ReplaceImageReferences_KeepsRemoteAndEmptyAltReferences()
    {
        const string markdown = "![](https://example.com/a.png)\n[](p1-0.jpg)";

        var preview = ResultPreviewViewModel.ReplaceImageReferences(markdown, [], _root);

        Assert.Equal(markdown, preview);
    }

    [Fact]
    public void ReplaceImageReferences_WithoutBlocksReturnsInput()
    {
        const string markdown = "![](p1-0.jpg)";

        Assert.Equal(markdown, ResultPreviewViewModel.ReplaceImageReferences(markdown, [], null));
    }

    private static OcrBlock ImageBlock(string imagePath) =>
        new(string.Empty, 0, 0, 10, 10, null, OcrBlockKind.Image) { ImagePath = imagePath };
}
