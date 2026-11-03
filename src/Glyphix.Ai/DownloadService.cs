using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Microsoft.Extensions.Logging;

namespace Glyphix.Ai;

/// <summary>
/// 下载服务（设计文档 §10.2、§13.4）：断点续传、SHA-256 校验、RID 拒绝、取消清理、代理即时生效。
/// 临时文件写在请求的目标目录（由调用方指定为 {Data}/downloads），不使用 .tmp/。
/// </summary>
public sealed class DownloadService : IDownloadService
{
    private const int BufferSize = 81920;

    /// <summary>
    /// 等待响应头的上限；超过即视为该源不可用，交给镜像重试。
    /// 取值偏短：被墙的主源（如 HuggingFace 直连）不该让用户干等十几秒。
    /// </summary>
    private static readonly TimeSpan HeadersTimeout = TimeSpan.FromSeconds(10);

    private readonly IProxyEndpointProvider _proxy;
    private readonly AiOptions _options;
    private readonly ILogger<DownloadService> _logger;

    public DownloadService(IProxyEndpointProvider proxy, AiOptions options, ILogger<DownloadService> logger)
    {
        _proxy = proxy;
        _options = options;
        _logger = logger;
    }

    public async Task<DownloadResult> DownloadAsync(
        DownloadRequest request,
        IProgress<DownloadProgress>? progress,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!string.IsNullOrWhiteSpace(request.ExpectedRid) &&
            !string.Equals(request.ExpectedRid, _options.RuntimeIdentifier, StringComparison.OrdinalIgnoreCase))
        {
            return Fail("Download.Error.RidMismatch");
        }

        var destination = request.DestinationPath;
        try
        {
            var directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "创建下载目录失败：{Path}", destination);
            return Fail("Download.Error.DestinationUnavailable");
        }

        var partPath = destination + ".part";
        var existing = 0L;
        if (File.Exists(partPath))
        {
            if (request.AllowResume)
            {
                existing = new FileInfo(partPath).Length;
            }
            else
            {
                TryDelete(partPath);
            }
        }

        try
        {
            var proxy = await _proxy.ResolveAsync(token).ConfigureAwait(false);
            using var client = HttpClientFactory.Create(proxy, Timeout.InfiniteTimeSpan);
            using var message = new HttpRequestMessage(HttpMethod.Get, request.Url);
            if (existing > 0)
            {
                message.Headers.Range = new RangeHeaderValue(existing, null);
            }

            using var response = await TrySendAsync(client, message, token).ConfigureAwait(false);
            if (response is null)
            {
                // 主源迟迟不返回响应头（被墙/无响应的直链），尽快失败以切到镜像。
                _logger.LogWarning("等待下载响应超时：{Url}", request.Url);
                return Fail("Download.Error.Network");
            }

            if (response.StatusCode is HttpStatusCode.ProxyAuthenticationRequired or HttpStatusCode.Unauthorized)
            {
                return Fail("Download.Error.ProxyAuthentication");
            }

            response.EnsureSuccessStatusCode();

            var length = response.Content.Headers.ContentLength;
            var resuming = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            if (!resuming)
            {
                existing = 0;
            }

            var total = length is { } value ? value + existing : (long?)null;
            var mode = resuming ? FileMode.Append : FileMode.Create;

            long received = existing;
            await using (var target = new FileStream(partPath, mode, FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
            await using (var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            {
                var buffer = new byte[BufferSize];
                int read;
                while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    received += read;
                    progress?.Report(new DownloadProgress(
                        received,
                        total,
                        total is > 0 ? Math.Clamp((double)received / total.Value, 0, 1) : 0));
                }
            }

            var sha256 = await ComputeSha256Async(partPath, token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(request.ExpectedSha256) &&
                !string.Equals(sha256, request.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(partPath);
                _logger.LogWarning("哈希校验失败：{Path}", partPath);
                return Fail("Download.Error.HashMismatch");
            }

            File.Move(partPath, destination, overwrite: true);
            progress?.Report(new DownloadProgress(received, total ?? received, 1));

            return new DownloadResult(true, destination, sha256, received, null, null);
        }
        catch (OperationCanceledException)
        {
            // 取消后不残留半包（设计文档 §13.4）。
            TryDelete(partPath);
            throw;
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "下载失败：{Url}", request.Url);
            return Fail("Download.Error.Network");
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "写入下载文件失败：{Path}", partPath);
            return Fail("Download.Error.WriteFailed");
        }
    }

    /// <summary>
    /// 仅对“连接 + 响应头”阶段设超时；<c>ResponseHeadersRead</c> 返回后由调用方用原 token 读取正文，
    /// 避免大文件因总时长超时被误杀。
    /// </summary>
    private async Task<HttpResponseMessage?> TrySendAsync(
        HttpClient client,
        HttpRequestMessage message,
        CancellationToken token)
    {
        using var headersCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        headersCts.CancelAfter(HeadersTimeout);

        try
        {
            return await client
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, headersCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    private DownloadResult Fail(string messageKey) =>
        new(false, null, null, 0, null, messageKey);

    private static async Task<string> ComputeSha256Async(string path, CancellationToken token)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败只影响磁盘占用，可回退；下一次下载会覆盖（规范 §14）。
        }
    }
}
