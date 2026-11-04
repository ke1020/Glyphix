using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>多地址下载结果：<see cref="AttemptedUrls"/> 为实际尝试过的地址（按顺序）。</summary>
public sealed record MultiUrlDownloadResult(
    DownloadResult Result,
    string? SuccessfulUrl,
    IReadOnlyList<string> AttemptedUrls);

/// <summary>
/// 清单允许为同一个包声明多个下载地址（主地址 + 备用地址）：
/// 按声明顺序依次尝试，首个成功即返回；全部失败时返回最后一次结果。
/// 目标文件保留 <c>.part</c>，切换地址后可继续断点续传。
/// </summary>
public static class MultiUrlDownloader
{
    /// <param name="onAttemptFailed">每个地址失败后的回调（地址, 结果），供调用方记录日志。</param>
    public static async Task<MultiUrlDownloadResult> DownloadAsync(
        IDownloadService downloads,
        IReadOnlyList<string> urls,
        string destinationPath,
        string? expectedSha256,
        IProgress<DownloadProgress>? progress,
        CancellationToken token,
        string? expectedRid = null,
        Action<string, DownloadResult>? onAttemptFailed = null)
    {
        var attempted = new List<string>();
        DownloadResult? last = null;

        foreach (var candidate in urls)
        {
            token.ThrowIfCancellationRequested();

            if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
            {
                continue;
            }

            attempted.Add(candidate);
            var result = await downloads.DownloadAsync(
                new DownloadRequest(uri, destinationPath, expectedSha256, AllowResume: true, ExpectedRid: expectedRid),
                progress,
                token).ConfigureAwait(false);

            if (result.Success)
            {
                return new MultiUrlDownloadResult(result, candidate, attempted);
            }

            last = result;
            onAttemptFailed?.Invoke(candidate, result);
        }

        return new MultiUrlDownloadResult(
            last ?? new DownloadResult(false, null, null, 0, null, "Download.Error.Network"),
            null,
            attempted);
    }
}
