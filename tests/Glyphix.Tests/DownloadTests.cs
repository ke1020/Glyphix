using Glyphix.Ai;
using Xunit;

namespace Glyphix.Tests;

/// <summary>下载分段规划：大文件按 Range 并发，小文件/不支持 Range 时退回单流。</summary>
public sealed class DownloadTests
{
    private const long TenMegabytes = 10L * 1024 * 1024;

    [Fact]
    public void PlanSegments_SmallFile_FallsBackToSingleStream()
    {
        Assert.Empty(DownloadService.PlanSegments(2 * TenMegabytes, supportsRange: true));
    }

    [Fact]
    public void PlanSegments_WithoutRangeSupport_FallsBackToSingleStream()
    {
        Assert.Empty(DownloadService.PlanSegments(1_400_000_000, supportsRange: false));
    }

    [Fact]
    public void PlanSegments_UnknownLength_FallsBackToSingleStream()
    {
        Assert.Empty(DownloadService.PlanSegments(null, supportsRange: true));
    }

    [Fact]
    public void PlanSegments_LargeFile_SplitsIntoFourContiguousRanges()
    {
        // MiniCPM-OCR 的 mmproj 约 901MB，量级与真实下载一致。
        const long total = 901_017_536;

        var segments = DownloadService.PlanSegments(total, supportsRange: true);

        Assert.Equal(4, segments.Count);
        Assert.Equal(0, segments[0].Start);
        Assert.Equal(total - 1, segments[^1].End);

        for (var index = 1; index < segments.Count; index++)
        {
            Assert.Equal(segments[index - 1].End + 1, segments[index].Start);
        }

        Assert.All(segments, segment => Assert.True(segment.End >= segment.Start));
    }

    [Fact]
    public void PlanSegments_JustAboveThreshold_KeepsSegmentsBalanced()
    {
        const long total = 40 * 1024 * 1024;

        var segments = DownloadService.PlanSegments(total, supportsRange: true);

        Assert.Equal(4, segments.Count);
        Assert.All(segments, segment => Assert.InRange(segment.End - segment.Start + 1, total / 4 - 1, total / 4 + 1));
        Assert.Equal(total - 1, segments[^1].End);
    }
}
