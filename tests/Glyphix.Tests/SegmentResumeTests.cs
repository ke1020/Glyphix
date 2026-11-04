using Glyphix.Ai;
using Xunit;

namespace Glyphix.Tests;

/// <summary>分段续传：分片文件长度即进度，异常分片会被清理后重下。</summary>
public sealed class SegmentResumeTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "glyphix-segment-tests", Guid.NewGuid().ToString("N"));

    private readonly string _partPath;

    public SegmentResumeTests()
    {
        Directory.CreateDirectory(_directory);
        _partPath = Path.Combine(_directory, "model.gguf.part");
    }

    [Fact]
    public void PrepareSegments_UsesExistingSegmentLengthsAsOffsets()
    {
        (long Start, long End)[] segments = [(0, 99), (100, 199)];
        WriteSegment(0, 40);
        WriteSegment(1, 100);

        var offsets = DownloadService.PrepareSegments(_partPath, segments);

        Assert.Equal(new long[] { 40, 100 }, offsets);
    }

    [Fact]
    public void PrepareSegments_DropsSegmentLargerThanItsRange()
    {
        (long Start, long End)[] segments = [(0, 99)];
        WriteSegment(0, 120);

        var offsets = DownloadService.PrepareSegments(_partPath, segments);

        Assert.Equal(new long[] { 0 }, offsets);
        Assert.False(File.Exists(SegmentPath(0)));
    }

    [Fact]
    public void PrepareSegments_RemovesStaleExtraSegments()
    {
        (long Start, long End)[] segments = [(0, 99), (100, 199)];
        WriteSegment(3, 10);

        DownloadService.PrepareSegments(_partPath, segments);

        Assert.False(File.Exists(SegmentPath(3)));
    }

    private string SegmentPath(int index) => DownloadService.SegmentPath(_partPath, index);

    private void WriteSegment(int index, int bytes) =>
        File.WriteAllBytes(SegmentPath(index), new byte[bytes]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响断言结果。
        }
    }
}
