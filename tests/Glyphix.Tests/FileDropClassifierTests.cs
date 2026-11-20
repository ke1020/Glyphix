using Glyphix.Desktop.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>拖放文件分类：扩展名白名单、文件夹展开与去重（窗口拖放与「添加文件」共用同一套规则）。</summary>
public sealed class FileDropClassifierTests : IDisposable
{
    private readonly string _root;

    public FileDropClassifierTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "glyphix-drop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Theory]
    [InlineData("a.pdf", DroppedFileKind.Document)]
    [InlineData("a.PNG", DroppedFileKind.Document)]
    [InlineData("a.jpeg", DroppedFileKind.Document)]
    [InlineData("a.tiff", DroppedFileKind.Document)]
    [InlineData("a.txt", DroppedFileKind.Unsupported)]
    [InlineData("a.md", DroppedFileKind.Unsupported)]
    [InlineData("model.zip", DroppedFileKind.Package)]
    [InlineData("model.ZIP", DroppedFileKind.Package)]
    [InlineData("a.exe", DroppedFileKind.Unsupported)]
    [InlineData("a.gguf", DroppedFileKind.Unsupported)]
    [InlineData("noext", DroppedFileKind.Unsupported)]
    [InlineData("", DroppedFileKind.Unsupported)]
    public void Classify_按扩展名分流(string fileName, DroppedFileKind expected) =>
        Assert.Equal(expected, FileDropClassifier.Classify(fileName));

    [Fact]
    public void Expand_文件夹只取第一层并统计不支持项()
    {
        var doc = Touch("a.png");
        Touch("b.pdf");
        Touch("c.exe");
        Touch(Path.Combine("sub", "deep.png"));

        var result = FileDropClassifier.Expand([_root]);

        Assert.Equal(2, result.Documents.Count);
        Assert.Contains(doc, result.Documents);
        Assert.Empty(result.Packages);
        Assert.Equal(1, result.UnsupportedCount);
    }

    [Fact]
    public void Expand_重复路径只保留一次()
    {
        var doc = Touch("a.png");

        var result = FileDropClassifier.Expand([doc, doc]);

        Assert.Single(result.Documents);
        Assert.Equal(0, result.UnsupportedCount);
    }

    [Fact]
    public void Expand_文件夹与单独拖入的模型包去重后分流()
    {
        var package = Touch("model.zip");
        Touch("a.png");

        var result = FileDropClassifier.Expand([_root, package]);

        Assert.Single(result.Packages);
        Assert.Single(result.Documents);
        Assert.Equal(0, result.UnsupportedCount);
    }

    [Fact]
    public void Expand_不存在的路径不产生条目()
    {
        var result = FileDropClassifier.Expand([Path.Combine(_root, "missing.png")]);

        Assert.Empty(result.Documents);
        Assert.Empty(result.Packages);
        Assert.Equal(0, result.UnsupportedCount);
    }

    private string Touch(string relativePath)
    {
        var path = Path.Combine(_root, relativePath);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, string.Empty);
        return path;
    }
}
