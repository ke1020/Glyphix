using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Glyphix.Core.Contracts;
using Microsoft.Win32.SafeHandles;
using Glyphix.Core.Domain;
using Microsoft.Extensions.Logging;

namespace Glyphix.Ai;

/// <summary>
/// 下载服务（设计文档 §10.2、§13.4）：断点续传、SHA-256 校验、RID 拒绝、取消清理、代理即时生效。
/// 临时文件写在请求的目标目录（由调用方指定为 {Data}/downloads），不使用 .tmp/。
/// </summary>
/// <remarks>
/// 较大文件走 <b>HTTP Range 分段并发</b>：清单里的模型权重常有 500MB～1.5GB（如 MiniCPM-OCR 的
/// gguf + mmproj），单 TCP 连接在镜像站上通常被限速；4 段各自独立连接通常能明显跑满带宽。
/// 服务器不支持 Range（返回 200）或文件较小时自动退回单流，行为与旧实现一致。
/// </remarks>
public sealed class DownloadService : IDownloadService
{
    private const int BufferSize = 262_144;

    /// <summary>小于该大小不分段：多连接握手与收尾开销不划算（模型小包/清单附件）。</summary>
    private const long SegmentThreshold = 32L * 1024 * 1024;

    private const int MaxSegments = 4;

    /// <summary>单段下限，避免 33MB 文件切成 4 段各 8MB 的低效场景。</summary>
    private const long MinSegmentSize = 8L * 1024 * 1024;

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

            // 二进制不参与传输压缩：避免 CDN 对 gguf 做 gzip/br 导致长度失真与 CPU 浪费。
            using var client = HttpClientFactory.Create(proxy, Timeout.InfiniteTimeSpan, decompress: false);

            // 已有半包时沿用单流续传（分段下载无法跨进程恢复），否则探测能否分段。
            if (existing > 0)
            {
                return await DownloadSingleStreamAsync(client, request, partPath, existing, progress, token)
                    .ConfigureAwait(false);
            }

            var probe = await ProbeAsync(client, request.Url, token).ConfigureAwait(false);
            if (probe.ErrorMessageKey is not null)
            {
                return Fail(probe.ErrorMessageKey);
            }

            var segments = PlanSegments(probe.TotalBytes, probe.SupportsRange);
            if (segments.Count > 1 && probe.TotalBytes is { } total)
            {
                _logger.LogInformation(
                    "分段下载：{Url}（{Total} 字节 / {Segments} 段）",
                    request.Url,
                    total,
                    segments.Count);
                return await DownloadSegmentsAsync(client, request, partPath, total, segments, progress, token)
                    .ConfigureAwait(false);
            }

            return await DownloadSingleStreamAsync(client, request, partPath, 0, progress, token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 取消后不残留半包（设计文档 §13.4）。
            TryDelete(partPath);
            throw;
        }
        catch (OperationCanceledException)
        {
            // 分段内部互踢（某段失败后取消其它段），对外按网络错误处理，交给镜像重试。
            TryDelete(partPath);
            return Fail("Download.Error.Network");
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
    /// 计算分段区间；文件较小、服务器不支持 Range 或段数不足 2 时返回空列表（走单流）。
    /// 纯函数，便于单测。
    /// </summary>
    internal static IReadOnlyList<(long Start, long End)> PlanSegments(long? totalBytes, bool supportsRange)
    {
        if (!supportsRange || totalBytes is not { } total || total < SegmentThreshold)
        {
            return [];
        }

        var count = (int)Math.Min(MaxSegments, total / MinSegmentSize);
        if (count < 2)
        {
            return [];
        }

        var size = (total + count - 1) / count;
        var segments = new List<(long Start, long End)>(count);
        for (var start = 0L; start < total; start += size)
        {
            segments.Add((start, Math.Min(start + size - 1, total - 1)));
        }

        return segments;
    }

    /// <summary>用 1 字节 Range 请求探测总长度与分段能力；探测请求立即读空以归还连接。</summary>
    private async Task<RangeProbe> ProbeAsync(HttpClient client, Uri url, CancellationToken token)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Range = new RangeHeaderValue(0, 0);

        using var response = await TrySendAsync(client, message, token).ConfigureAwait(false);
        if (response is null)
        {
            return new RangeProbe(false, null, "Download.Error.Network");
        }

        if (response.StatusCode is HttpStatusCode.ProxyAuthenticationRequired or HttpStatusCode.Unauthorized)
        {
            return new RangeProbe(false, null, "Download.Error.ProxyAuthentication");
        }

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("探测下载源失败（HTTP {Status}）：{Url}", (int)response.StatusCode, url);
            return new RangeProbe(false, null, "Download.Error.Network");
        }

        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            // 206 的正文只有 1 字节，读掉它才能让连接回到池里复用。
            await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);

            if (response.Content.Headers.ContentRange is { HasLength: true } range)
            {
                return new RangeProbe(true, range.Length, null);
            }

            return new RangeProbe(false, response.Content.Headers.ContentLength, null);
        }

        // 200：服务器忽略了 Range，正文是整份文件。绝不能读进内存（模型动辄 1GB+），
        // 直接丢弃这次探测，交给单流下载重新请求。
        return new RangeProbe(false, response.Content.Headers.ContentLength, null);
    }

    /// <summary>分段并发下载：每段独立 HTTP/1.1 连接写入 .part 的对应偏移。</summary>
    private async Task<DownloadResult> DownloadSegmentsAsync(
        HttpClient client,
        DownloadRequest request,
        string partPath,
        long total,
        IReadOnlyList<(long Start, long End)> segments,
        IProgress<DownloadProgress>? progress,
        CancellationToken token)
    {
        var reporter = new ProgressReporter(progress, total);
        reporter.Report();

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
            using (var handle = File.OpenHandle(
                       partPath, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.Asynchronous))
            {
                RandomAccess.SetLength(handle, total);

                var tasks = new Task[segments.Count];
                for (var index = 0; index < segments.Count; index++)
                {
                    var (start, end) = segments[index];
                    tasks[index] = RunSegmentAsync(handle, start, end);
                }

                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            return await FinishAsync(partPath, request, reporter.Received, total, progress, token)
                .ConfigureAwait(false);

            async Task RunSegmentAsync(SafeFileHandle handle, long start, long end)
            {
                try
                {
                    using var message = new HttpRequestMessage(HttpMethod.Get, request.Url);
                    message.Headers.Range = new RangeHeaderValue(start, end);

                    using var response = await TrySendAsync(client, message, linked.Token).ConfigureAwait(false)
                                         ?? throw new HttpRequestException("分段请求等待响应头超时");

                    response.EnsureSuccessStatusCode();
                    if (response.StatusCode != HttpStatusCode.PartialContent)
                    {
                        // 服务器忽略 Range（常见于代理/中间件），分段结果不可用，交给上层换源或单流。
                        throw new HttpRequestException("服务器未按 Range 返回 206");
                    }

                    await using var source = await response.Content
                        .ReadAsStreamAsync(linked.Token).ConfigureAwait(false);

                    var buffer = new byte[BufferSize];
                    var position = start;
                    while (position <= end)
                    {
                        var want = (int)Math.Min(buffer.Length, end - position + 1);
                        var read = await source.ReadAsync(buffer.AsMemory(0, want), linked.Token)
                            .ConfigureAwait(false);
                        if (read == 0)
                        {
                            throw new IOException($"分段数据不完整（截至 {position}/{end}）");
                        }

                        await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, read), position, linked.Token)
                            .ConfigureAwait(false);
                        position += read;
                        reporter.Add(read);
                    }
                }
                catch
                {
                    // 任一段失败即中止其它段，避免继续占用带宽。
                    await linked.CancelAsync().ConfigureAwait(false);
                    throw;
                }
            }
        }
        catch
        {
            TryDelete(partPath);
            throw;
        }
    }

    /// <summary>单流下载：无 Range 能力或已有半包续传时使用。</summary>
    private async Task<DownloadResult> DownloadSingleStreamAsync(
        HttpClient client,
        DownloadRequest request,
        string partPath,
        long existing,
        IProgress<DownloadProgress>? progress,
        CancellationToken token)
    {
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
        var reporter = new ProgressReporter(progress, total, existing);

        await using (var target = new FileStream(partPath, mode, FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
        await using (var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
        {
            var buffer = new byte[BufferSize];
            int read;
            while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                reporter.Add(read);
            }
        }

        return await FinishAsync(partPath, request, reporter.Received, total, progress, token)
            .ConfigureAwait(false);
    }

    private async Task<DownloadResult> FinishAsync(
        string partPath,
        DownloadRequest request,
        long received,
        long? total,
        IProgress<DownloadProgress>? progress,
        CancellationToken token)
    {
        var sha256 = await ComputeSha256Async(partPath, token).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(request.ExpectedSha256) &&
            !string.Equals(sha256, request.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(partPath);
            _logger.LogWarning("哈希校验失败：{Path}", partPath);
            return Fail("Download.Error.HashMismatch");
        }

        File.Move(partPath, request.DestinationPath, overwrite: true);
        progress?.Report(new DownloadProgress(received, total ?? received, 1));

        return new DownloadResult(true, request.DestinationPath, sha256, received, null, null);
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

    private readonly record struct RangeProbe(bool SupportsRange, long? TotalBytes, string? ErrorMessageKey);

    /// <summary>
    /// 进度节流：分段下载时多个任务同时回报，按“1% 或 250ms”合并，
    /// 避免 80KB 一次的粒度把 UI 线程淹没（旧实现依赖上层节流，属隐患）。
    /// </summary>
    private sealed class ProgressReporter
    {
        private readonly IProgress<DownloadProgress>? _progress;
        private readonly long? _total;
        private readonly object _gate = new();
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private long _received;
        private double _reported = -1;

        public ProgressReporter(IProgress<DownloadProgress>? progress, long? total, long received = 0)
        {
            _progress = progress;
            _total = total;
            _received = received;
        }

        public long Received => Interlocked.Read(ref _received);

        public void Add(int bytes)
        {
            var received = Interlocked.Add(ref _received, bytes);
            if (_progress is null)
            {
                return;
            }

            lock (_gate)
            {
                var fraction = _total is > 0 ? Math.Clamp((double)received / _total.Value, 0, 1) : 0;
                var due = fraction >= 1
                          || fraction - _reported >= 0.01
                          || _elapsed.ElapsedMilliseconds >= 250;

                if (!due)
                {
                    return;
                }

                _reported = fraction;
                _elapsed.Restart();
                _progress.Report(new DownloadProgress(received, _total, fraction));
            }
        }

        /// <summary>无 Content-Length 时也能让进度条从 0 开始动。</summary>
        public void Report() => _progress?.Report(new DownloadProgress(Received, _total, 0));
    }
}
