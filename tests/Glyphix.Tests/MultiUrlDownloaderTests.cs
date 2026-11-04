using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>清单多地址下载：按声明顺序回退，首个成功即止。</summary>
public sealed class MultiUrlDownloaderTests
{
    private const string Primary = "https://primary.example.com/a.zip";
    private const string Backup = "https://backup.example.com/a.zip";

    [Fact]
    public async Task DownloadAsync_FallsBackToNextUrlUntilSuccess()
    {
        var fake = new FakeDownloadService([Primary]);
        var attempted = new List<string>();

        var attempt = await MultiUrlDownloader.DownloadAsync(
            fake,
            [Primary, Backup],
            Path.Combine(Path.GetTempPath(), "glyphix-multi-url.zip"),
            expectedSha256: null,
            progress: null,
            CancellationToken.None,
            onAttemptFailed: (url, _) => attempted.Add(url));

        Assert.True(attempt.Result.Success);
        Assert.Equal(Backup, attempt.SuccessfulUrl);
        Assert.Equal([Primary, Backup], attempt.AttemptedUrls);
        Assert.Equal([Primary], attempted);
    }

    [Fact]
    public async Task DownloadAsync_AllUrlsFailed_ReturnsLastResult()
    {
        var fake = new FakeDownloadService([Primary, Backup]);

        var attempt = await MultiUrlDownloader.DownloadAsync(
            fake,
            [Primary, Backup],
            Path.Combine(Path.GetTempPath(), "glyphix-multi-url.zip"),
            expectedSha256: null,
            progress: null,
            CancellationToken.None);

        Assert.False(attempt.Result.Success);
        Assert.Null(attempt.SuccessfulUrl);
        Assert.Equal(2, attempt.AttemptedUrls.Count);
    }

    [Fact]
    public async Task DownloadAsync_EmptyUrlList_FailsWithoutRequests()
    {
        var fake = new FakeDownloadService([]);

        var attempt = await MultiUrlDownloader.DownloadAsync(
            fake,
            [],
            Path.Combine(Path.GetTempPath(), "glyphix-multi-url.zip"),
            expectedSha256: null,
            progress: null,
            CancellationToken.None);

        Assert.False(attempt.Result.Success);
        Assert.Empty(attempt.AttemptedUrls);
        Assert.Empty(fake.Requests);
    }

    private sealed class FakeDownloadService(HashSet<string> failing) : IDownloadService
    {
        public List<string> Requests { get; } = [];

        public Task<DownloadResult> DownloadAsync(
            DownloadRequest request,
            IProgress<DownloadProgress>? progress,
            CancellationToken token)
        {
            var url = request.Url.ToString();
            Requests.Add(url);

            return Task.FromResult(failing.Contains(url)
                ? new DownloadResult(false, null, null, 0, null, "Download.Error.Network")
                : new DownloadResult(true, request.DestinationPath, request.ExpectedSha256, 1, null, null));
        }
    }
}
