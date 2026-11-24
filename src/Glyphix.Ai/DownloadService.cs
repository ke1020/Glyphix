using System.Diagnostics;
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
/// <remarks>
/// 较大文件走 <b>HTTP Range 分段并发</b>：清单里的模型权重常有 500MB～1.5GB（如 MiniCPM-OCR 的
/// gguf + mmproj），单 TCP 连接在下载站上通常被限速；4 段各自独立连接通常能明显跑满带宽。
/// 每个分片写入独立的 <c>.part.N</c> 文件，分片长度就是进度，中断或换源后可续传；
/// 并发被限流时自动降级为串行续传，全部完成后再合并、校验、落盘。
/// 服务器不支持 Range（返回 200）或文件较小时自动退回单流，行为与旧实现一致。
/// </remarks>
public sealed class DownloadService : IDownloadService
{
    private const int BufferSize = 262_144;

    /// <summary>小于该大小不分段：多连接握手与收尾开销不划算（模型小包/清单附件）。</summary>
    private const long SegmentThreshold = 32L * 1024 * 1024;

    private const int MaxSegments = 4;

    /// <summary>单段尝试次数：镜像站并发连接被限流时，先原地重试该段再从已写位置续传。</summary>
    private const int MaxSegmentAttempts = 3;

    /// <summary>单段下限，避免 33MB 文件切成 4 段各 8MB 的低效场景。</summary>
    private const long MinSegmentSize = 8L * 1024 * 1024;

    /// <summary>
    /// 直连时等待响应头的上限；超过即视为该源不可用，交给上层重试。
    /// 取值偏短：被墙的主源（如 HuggingFace 直连）不该让用户干等十几秒。
    /// </summary>
    private static readonly TimeSpan DirectHeadersTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 走代理时等待响应头的上限：经本地代理访问境外站点，DNS + TLS 握手实测常要 15–20 秒，
    /// 原来的 10 秒会让每一次冷启动请求都超时（探测阶段一超时就整单失败）。
    /// </summary>
    private static readonly TimeSpan ProxyHeadersTimeout = TimeSpan.FromSeconds(30);

    /// <summary>探测尝试次数：代理链路首包偶发 TLS 失败，重试一次能救回大量“一次就整单失败”的场景。</summary>
    private const int ProbeAttempts = 2;

    private static readonly TimeSpan ProbeRetryDelay = TimeSpan.FromSeconds(1);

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

        // 上次中断前已经完整下载并校验过的文件直接复用，避免重下已完成的文件。
        var reused = await TryReuseExistingAsync(request, progress, token).ConfigureAwait(false);
        if (reused is not null)
        {
            return reused;
        }

        var partPath = destination + ".part";
        var existing = 0L;
        if (request.AllowResume)
        {
            if (File.Exists(partPath))
            {
                existing = new FileInfo(partPath).Length;
            }
        }
        else
        {
            // 不允许续传：单流半包与分段分片一并清理。
            TryDelete(partPath);
            DeleteSegmentFiles(partPath, MaxSegments);
        }

        try
        {
            var stopwatch = Stopwatch.StartNew();
            var proxy = await _proxy.ResolveAsync(token).ConfigureAwait(false);

            _logger.LogDebug(
                "下载开始：{Url}（续传起点 {Existing} 字节，允许续传 {Resume}，代理 {Proxy}）",
                request.Url,
                existing,
                request.AllowResume,
                proxy is { Enabled: true } ? proxy.HttpProxy?.ToString() ?? "已启用" : "直连");

            // 二进制不参与传输压缩：避免 CDN 对 gguf 做 gzip/br 导致长度失真与 CPU 浪费。
            using var client = HttpClientFactory.Create(proxy, Timeout.InfiniteTimeSpan, decompress: false);

            // 代理链路首包慢：等待响应头的预算按「是否走代理」区分。
            var headersTimeout = HeadersTimeoutFor(proxy);

            // 已有单流半包时沿用单流续传；分段半包保存在 .part.N 分片里，不经过这里。
            if (existing > 0)
            {
                return await DownloadSingleStreamAsync(
                        client, request, partPath, existing, progress, token, headersTimeout)
                    .ConfigureAwait(false);
            }

            var probe = await ProbeAsync(client, request.Url, token, headersTimeout).ConfigureAwait(false);
            _logger.LogDebug(
                "Range 探测：{Url}（支持分段 {SupportsRange}，总长 {Total} 字节，耗时 {Elapsed} ms）",
                request.Url,
                probe.SupportsRange,
                probe.TotalBytes?.ToString() ?? "未知",
                stopwatch.ElapsedMilliseconds);

            if (probe.ErrorMessageKey is not null)
            {
                return Fail(probe.ErrorMessageKey);
            }

            var segments = PlanSegments(probe.TotalBytes, probe.SupportsRange);
            if (segments.Count > 1 && probe.TotalBytes is { } total)
            {
                _logger.LogDebug(
                    "分段下载：{Url}（{Total} 字节 / {Segments} 段 × {SegmentSize} 字节）",
                    request.Url,
                    total,
                    segments.Count,
                    segments[0].End - segments[0].Start + 1);

                // 并发失败常见于镜像站限流：改为串行续传，分片文件保留，已下字节不丢。
                try
                {
                    return await DownloadSegmentsAsync(
                            client, request, partPath, total, segments, MaxSegments, progress, token, headersTimeout)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (RangeNotSupportedException)
                {
                    _logger.LogWarning("服务器未按 Range 返回 206，改用单流下载：{Url}", request.Url);
                    DeleteSegmentFiles(partPath, MaxSegments);
                    return await DownloadSingleStreamAsync(
                            client, request, partPath, 0, progress, token, headersTimeout)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
                {
                    _logger.LogWarning(
                        "分段并发下载失败，改为串行续传：{Url}（{Reason}）",
                        request.Url,
                        ex.Message);
                }

                try
                {
                    return await DownloadSegmentsAsync(
                            client, request, partPath, total, segments, 1, progress, token, headersTimeout)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (RangeNotSupportedException)
                {
                    _logger.LogWarning("服务器未按 Range 返回 206，改用单流下载：{Url}", request.Url);
                    DeleteSegmentFiles(partPath, MaxSegments);
                    return await DownloadSingleStreamAsync(
                            client, request, partPath, 0, progress, token, headersTimeout)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
                {
                    // 分片文件保留：换备用地址（urls 下一项）时可从断点继续。
                    _logger.LogWarning(
                        "分段下载失败，已下载分片保留以便续传：{Url}（{Reason}）",
                        request.Url,
                        ex.Message);
                    return Fail("Download.Error.Network");
                }
            }

            return await DownloadSingleStreamAsync(
                    client, request, partPath, 0, progress, token, headersTimeout)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 取消按“暂停”处理：保留 .part / .part.N 已下载数据，下次安装从断点续传。
            _logger.LogInformation("下载已暂停：{Url}（已下载数据保留，下次可续传）", request.Url);
            throw;
        }
        catch (OperationCanceledException)
        {
            // 分段内部互踢（某段失败后取消其它段），对外按网络错误处理，交给上层重试；
            // 分片文件保留以便续传。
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
            TryDelete(partPath);
            DeleteSegmentFiles(partPath, MaxSegments);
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

    /// <summary>
    /// 用 1 字节 Range 请求探测总长度与分段能力；探测请求立即读空以归还连接。
    /// 传输层失败（超时 / TLS 握手失败 / 连接被重置）会重试：经代理的链路首包经常抖一下，
    /// 而探测是整单下载的第一步，失败一次就整单失败代价太大。
    /// </summary>
    private async Task<RangeProbe> ProbeAsync(
        HttpClient client,
        Uri url,
        CancellationToken token,
        TimeSpan headersTimeout)
    {
        for (var attempt = 1; ; attempt++)
        {
            var probe = await TryProbeOnceAsync(client, url, token, headersTimeout).ConfigureAwait(false);
            if (probe is { } result)
            {
                return result;
            }

            if (attempt >= ProbeAttempts || token.IsCancellationRequested)
            {
                return new RangeProbe(false, null, "Download.Error.Network");
            }

            _logger.LogDebug("探测下载源失败，重试：{Url}（第 {Attempt} 次）", url, attempt);

            try
            {
                await Task.Delay(ProbeRetryDelay, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new RangeProbe(false, null, "Download.Error.Network");
            }
        }
    }

    /// <summary>单次探测；传输层失败返回 null（交给上层重试），HTTP 层结论直接返回。</summary>
    private async Task<RangeProbe?> TryProbeOnceAsync(
        HttpClient client,
        Uri url,
        CancellationToken token,
        TimeSpan headersTimeout)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Range = new RangeHeaderValue(0, 0);

        HttpResponseMessage? response;
        try
        {
            response = await TrySendAsync(client, message, token, headersTimeout).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogDebug(ex, "探测请求失败：{Url}", url);
            return null;
        }

        using var owned = response;
        if (owned is null)
        {
            return null;
        }

        if (owned.StatusCode is HttpStatusCode.ProxyAuthenticationRequired or HttpStatusCode.Unauthorized)
        {
            return new RangeProbe(false, null, "Download.Error.ProxyAuthentication");
        }

        if (!owned.IsSuccessStatusCode)
        {
            _logger.LogWarning("探测下载源失败（HTTP {Status}）：{Url}", (int)owned.StatusCode, url);
            return new RangeProbe(false, null, "Download.Error.Network");
        }

        if (owned.StatusCode == HttpStatusCode.PartialContent)
        {
            // 206 的正文只有 1 字节，读掉它才能让连接回到池里复用。
            await owned.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);

            if (owned.Content.Headers.ContentRange is { HasLength: true } range)
            {
                return new RangeProbe(true, range.Length, null);
            }

            return new RangeProbe(false, owned.Content.Headers.ContentLength, null);
        }

        // 200：服务器忽略了 Range，正文是整份文件。绝不能读进内存（模型动辄 1GB+），
        // 直接丢弃这次探测，交给单流下载重新请求。
        return new RangeProbe(false, owned.Content.Headers.ContentLength, null);
    }

    /// <summary>
    /// 分段下载：每段独立连接写入自己的分片文件（<c>.part.N</c>），分片长度就是进度记录，
    /// 中断/换源后可从断点继续；全部完成后按顺序合并为 <c>.part</c> 再校验落盘。
    /// <paramref name="concurrency"/> 为 1 时串行下载（镜像限流场景）。
    /// </summary>
    private async Task<DownloadResult> DownloadSegmentsAsync(
        HttpClient client,
        DownloadRequest request,
        string partPath,
        long total,
        IReadOnlyList<(long Start, long End)> segments,
        int concurrency,
        IProgress<DownloadProgress>? progress,
        CancellationToken token,
        TimeSpan headersTimeout)
    {
        var offsets = PrepareSegments(partPath, segments);
        var resumed = offsets.Sum();
        if (resumed > 0)
        {
            _logger.LogDebug(
                "分段续传：{Url}（已完成 {Bytes}/{Total} 字节，并发 {Concurrency}）",
                request.Url,
                resumed,
                total,
                concurrency);
        }

        var reporter = new ProgressReporter(progress, total, resumed);
        reporter.Report();

        var rangeUnsupported = false;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var slots = new SemaphoreSlim(Math.Max(1, concurrency), Math.Max(1, concurrency));

        var tasks = new Task[segments.Count];
        for (var index = 0; index < segments.Count; index++)
        {
            var segmentIndex = index;
            tasks[index] = TransferAsync(segmentIndex);
        }

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch
        {
            // 其它段被取消时 WhenAll 抛出的可能不是根因，用标志还原“服务器不支持 Range”。
            if (rangeUnsupported)
            {
                throw new RangeNotSupportedException("服务器未按 Range 返回 206");
            }

            throw;
        }

        await MergeSegmentsAsync(partPath, segments.Count, token).ConfigureAwait(false);
        DeleteSegmentFiles(partPath, MaxSegments);

        return await FinishAsync(partPath, request, total, total, progress, token).ConfigureAwait(false);

        async Task TransferAsync(int index)
        {
            await slots.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var (start, end) = segments[index];
                var segmentLength = end - start + 1;
                var position = start + offsets[index];

                if (position > end)
                {
                    _logger.LogDebug("分片已完整，跳过：{Start}-{End}", start, end);
                    return;
                }

                var segmentPath = SegmentPath(partPath, index);
                var segmentWatch = Stopwatch.StartNew();

                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        using var message = new HttpRequestMessage(HttpMethod.Get, request.Url);
                        message.Headers.Range = new RangeHeaderValue(position, end);

                        using var response = await TrySendAsync(client, message, linked.Token, headersTimeout)
                                                 .ConfigureAwait(false)
                                             ?? throw new HttpRequestException("分段请求等待响应头超时");

                        response.EnsureSuccessStatusCode();
                        if (response.StatusCode != HttpStatusCode.PartialContent)
                        {
                            // 服务器忽略 Range（常见于代理/中间件），分段结果不可用。
                            rangeUnsupported = true;
                            throw new RangeNotSupportedException("服务器未按 Range 返回 206");
                        }

                        await using var source = await response.Content
                            .ReadAsStreamAsync(linked.Token).ConfigureAwait(false);

                        // Append 模式：分片文件长度即已写字节数，重启后续传不会覆盖已验证数据。
                        await using var target = new FileStream(
                            segmentPath, FileMode.Append, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);

                        var buffer = new byte[BufferSize];
                        while (position <= end)
                        {
                            var want = (int)Math.Min(buffer.Length, end - position + 1);
                            var read = await source.ReadAsync(buffer.AsMemory(0, want), linked.Token)
                                .ConfigureAwait(false);
                            if (read == 0)
                            {
                                // 连接提前结束属于网络问题，交给分段重试。
                                throw new HttpRequestException($"分段数据不完整（截至 {position}/{end}）");
                            }

                            await target.WriteAsync(buffer.AsMemory(0, read), linked.Token).ConfigureAwait(false);
                            position += read;
                            reporter.Add(read);
                        }

                        _logger.LogDebug(
                            "分段完成：{Start}-{End}（{Bytes} 字节，耗时 {Elapsed} ms）",
                            start,
                            end,
                            segmentLength,
                            segmentWatch.ElapsedMilliseconds);
                        return;
                    }
                    catch (RangeNotSupportedException)
                    {
                        await linked.CancelAsync().ConfigureAwait(false);
                        throw;
                    }
                    catch (Exception) when (attempt < MaxSegmentAttempts && !linked.IsCancellationRequested)
                    {
                        // 单段超时/断连时先原地重试：从已写入的位置续传该段，不重下整份文件。
                        _logger.LogDebug(
                            "分段重试：{Start}-{End}（第 {Attempt} 次，从 {Position} 继续）",
                            start,
                            end,
                            attempt,
                            position);
                        await Task.Delay(TimeSpan.FromSeconds(1), linked.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 任一段彻底失败即中止其它段，避免继续占用带宽；分片保留以便续传。
                        await linked.CancelAsync().ConfigureAwait(false);
                        throw;
                    }
                }
            }
            finally
            {
                slots.Release();
            }
        }
    }

    /// <summary>分片文件路径：<c>{destination}.part.{index}</c>。</summary>
    internal static string SegmentPath(string partPath, int index) => $"{partPath}.{index}";

    /// <summary>
    /// 读取已有分片长度作为续传起点；长度异常（超出本段范围）说明是旧布局或别的文件，
    /// 删除该分片重下。分片数量多于当前分段方案时，多出的分片一并清理。
    /// </summary>
    internal static long[] PrepareSegments(string partPath, IReadOnlyList<(long Start, long End)> segments)
    {
        var offsets = new long[segments.Count];
        for (var index = 0; index < segments.Count; index++)
        {
            var segmentPath = SegmentPath(partPath, index);
            if (!File.Exists(segmentPath))
            {
                continue;
            }

            var length = new FileInfo(segmentPath).Length;
            var segmentLength = segments[index].End - segments[index].Start + 1;
            if (length <= 0 || length > segmentLength)
            {
                TryDelete(segmentPath);
                continue;
            }

            offsets[index] = length;
        }

        for (var index = segments.Count; index < MaxSegments; index++)
        {
            TryDelete(SegmentPath(partPath, index));
        }

        return offsets;
    }

    /// <summary>按顺序合并分片为 <c>.part</c>；每合并完一段即删除该分片，避免磁盘占用翻倍。</summary>
    private static async Task MergeSegmentsAsync(string partPath, int count, CancellationToken token)
    {
        TryDelete(partPath);
        await using var target = new FileStream(
            partPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);

        for (var index = 0; index < count; index++)
        {
            var segmentPath = SegmentPath(partPath, index);
            if (!File.Exists(segmentPath))
            {
                throw new IOException($"分段文件缺失：{segmentPath}");
            }

            await using (var source = new FileStream(
                             segmentPath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true))
            {
                await source.CopyToAsync(target, BufferSize, token).ConfigureAwait(false);
            }

            TryDelete(segmentPath);
        }
    }

    private static void DeleteSegmentFiles(string partPath, int count)
    {
        for (var index = 0; index < count; index++)
        {
            TryDelete(SegmentPath(partPath, index));
        }
    }

    /// <summary>单流下载：无 Range 能力或已有半包续传时使用。</summary>
    private async Task<DownloadResult> DownloadSingleStreamAsync(
        HttpClient client,
        DownloadRequest request,
        string partPath,
        long existing,
        IProgress<DownloadProgress>? progress,
        CancellationToken token,
        TimeSpan headersTimeout)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, request.Url);
        if (existing > 0)
        {
            message.Headers.Range = new RangeHeaderValue(existing, null);
        }

        using var response = await TrySendAsync(client, message, token, headersTimeout).ConfigureAwait(false);
        if (response is null)
        {
            // 主源迟迟不返回响应头（被墙/无响应的直链），尽快失败以便上层重试。
            _logger.LogWarning("等待下载响应超时：{Url}", request.Url);
            return Fail("Download.Error.Network");
        }

        if (response.StatusCode is HttpStatusCode.ProxyAuthenticationRequired or HttpStatusCode.Unauthorized)
        {
            return Fail("Download.Error.ProxyAuthentication");
        }

        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existing > 0)
        {
            // 半包已达服务端文件长度（上次数据写完但没走到落盘）：先按清单哈希判定，
            // 命中直接落盘，避免把完整文件重下一遍。
            response.Dispose();
            return await FinishExistingPartAsync(client, request, partPath, existing, progress, token, headersTimeout)
                .ConfigureAwait(false);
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
        var stopwatch = Stopwatch.StartNew();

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

        _logger.LogDebug(
            "单流下载完成：{Bytes} 字节（总长 {Total}，续传 {Resumed}，耗时 {Elapsed} ms）",
            reporter.Received,
            total?.ToString() ?? "未知",
            resuming,
            stopwatch.ElapsedMilliseconds);

        return await FinishAsync(partPath, request, reporter.Received, total, progress, token)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 目标文件已存在且哈希与清单一致时直接复用：取消后重试、多文件安装中断后重试
    /// 都不必把已下完的文件再下一遍。
    /// </summary>
    internal async Task<DownloadResult?> TryReuseExistingAsync(
        DownloadRequest request,
        IProgress<DownloadProgress>? progress,
        CancellationToken token)
    {
        var expected = string.IsNullOrWhiteSpace(request.ExpectedSha256) ? null : request.ExpectedSha256.Trim();
        if (expected is null || !File.Exists(request.DestinationPath))
        {
            return null;
        }

        string sha256;
        try
        {
            sha256 = await ComputeSha256Async(request.DestinationPath, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 文件被占用等情况退回正常下载流程。
            return null;
        }

        if (!string.Equals(sha256, expected, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var length = new FileInfo(request.DestinationPath).Length;
        _logger.LogInformation(
            "目标文件已存在且校验通过，跳过下载：{Path}（{Bytes} 字节）", request.DestinationPath, length);
        progress?.Report(new DownloadProgress(length, length, 1));
        return new DownloadResult(true, request.DestinationPath, sha256, length, null, null);
    }

    /// <summary>
    /// 续传被 416 拒绝（半包长度 ≥ 服务端文件长度）时的收尾：哈希与清单一致就直接落盘，
    /// 不一致或清单未声明哈希时删除半包从头重下一次。
    /// </summary>
    private async Task<DownloadResult> FinishExistingPartAsync(
        HttpClient client,
        DownloadRequest request,
        string partPath,
        long existing,
        IProgress<DownloadProgress>? progress,
        CancellationToken token,
        TimeSpan headersTimeout)
    {
        // 走到这里说明本次按单流收尾，遗留的分片已无意义，先清理。
        DeleteSegmentFiles(partPath, MaxSegments);

        var expected = string.IsNullOrWhiteSpace(request.ExpectedSha256) ? null : request.ExpectedSha256.Trim();
        if (expected is not null)
        {
            var sha256 = await ComputeSha256Async(partPath, token).ConfigureAwait(false);
            if (string.Equals(sha256, expected, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation(
                    "半包已完整，跳过重复下载：{Path}（{Bytes} 字节，sha256 {Sha}）",
                    partPath,
                    existing,
                    sha256);
                File.Move(partPath, request.DestinationPath, overwrite: true);
                progress?.Report(new DownloadProgress(existing, existing, 1));
                return new DownloadResult(true, request.DestinationPath, sha256, existing, null, null);
            }

            _logger.LogWarning("半包哈希不匹配，删除后重新下载：{Path}", partPath);
        }
        else
        {
            _logger.LogWarning("半包长度异常且无哈希可用，删除后重新下载：{Path}（{Bytes} 字节）", partPath, existing);
        }

        TryDelete(partPath);
        return await DownloadSingleStreamAsync(
                client, request, partPath, 0, progress, token, headersTimeout)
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
        // 分片在合并阶段已删除；这里兜底清理旧版本或异常路径遗留的分片。
        DeleteSegmentFiles(partPath, MaxSegments);

        var verifyWatch = Stopwatch.StartNew();
        var sha256 = await ComputeSha256Async(partPath, token).ConfigureAwait(false);
        var expected = string.IsNullOrWhiteSpace(request.ExpectedSha256) ? null : request.ExpectedSha256.Trim();
        _logger.LogDebug(
            "SHA-256 校验：{Path} → {Hash}（期望 {Expected}，耗时 {Elapsed} ms）",
            partPath,
            sha256,
            expected ?? "未声明",
            verifyWatch.ElapsedMilliseconds);

        if (expected is not null && !string.Equals(sha256, expected, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(partPath);
            _logger.LogWarning("哈希校验失败：{Path}（实际 {Actual} ≠ 期望 {Expected}）", partPath, sha256, expected);
            return Fail("Download.Error.HashMismatch");
        }

        File.Move(partPath, request.DestinationPath, overwrite: true);
        progress?.Report(new DownloadProgress(received, total ?? received, 1));
        _logger.LogDebug(
            "下载落盘：{Path}（{Bytes} 字节）",
            request.DestinationPath,
            received);

        return new DownloadResult(true, request.DestinationPath, sha256, received, null, null);
    }

    /// <summary>
    /// 仅对“连接 + 响应头”阶段设超时；<c>ResponseHeadersRead</c> 返回后由调用方用原 token 读取正文，
    /// 避免大文件因总时长超时被误杀。
    /// </summary>
    private async Task<HttpResponseMessage?> TrySendAsync(
        HttpClient client,
        HttpRequestMessage message,
        CancellationToken token,
        TimeSpan headersTimeout)
    {
        using var headersCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        headersCts.CancelAfter(headersTimeout);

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

    /// <summary>代理链路首包慢（DNS + TLS 握手），等待响应头的预算按是否走代理区分。</summary>
    private static TimeSpan HeadersTimeoutFor(ProxyEndpoint? proxy) =>
        proxy is { Enabled: true, HttpProxy: not null } ? ProxyHeadersTimeout : DirectHeadersTimeout;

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

    /// <summary>服务器忽略 Range（返回 200），分段下载不可用，只能走单流。</summary>
    private sealed class RangeNotSupportedException(string message) : Exception(message);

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
