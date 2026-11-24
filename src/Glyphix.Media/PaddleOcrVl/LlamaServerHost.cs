using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Glyphix.Core.Contracts;
using Microsoft.Extensions.Logging;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// llama-server 子进程托管：分配回环端口、启动进程、轮询 <c>/health</c> 等到模型加载完成，
/// 并在释放时结束整棵进程树。加载失败把 stderr 末尾若干行作为异常 detail，便于排查。
/// </summary>
internal sealed class LlamaServerHost : IAsyncDisposable
{
    private const int ErrorTailLines = 12;
    private const int ProbeIntervalMilliseconds = 500;

    private static readonly HttpClient ProbeClient = new() { Timeout = TimeSpan.FromSeconds(3) };

    private readonly Process _process;
    private readonly ConcurrentQueue<string> _errorTail = new();
    private readonly ILogger _logger;
    private bool _disposed;

    private LlamaServerHost(Process process, int port, ILogger logger)
    {
        _process = process;
        _logger = logger;
        Port = port;
        BaseAddress = new Uri($"http://{LlamaServerArguments.LoopbackHost}:{port}/");
    }

    public int Port { get; }

    public Uri BaseAddress { get; }

    public static async Task<LlamaServerHost> StartAsync(
        string executablePath,
        Func<int, IReadOnlyList<string>> argumentFactory,
        TimeSpan timeout,
        ILogger logger,
        CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(argumentFactory);

        var port = FindFreePort();
        var arguments = argumentFactory(port);
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        var workingDirectory = Path.GetDirectoryName(executablePath);
        if (!string.IsNullOrEmpty(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        // Linux：llama.cpp 的发行包没写 $ORIGIN 的 RPATH，.so 放在二进制旁边（或 lib/ 子目录）也加载不到，
        // 报 “error while loading shared libraries”。这里把二进制目录与含 .so 的子目录前置进 LD_LIBRARY_PATH，
        // 用户装完就能直接用，不需要 patchelf 或手工设环境变量。
        if (OperatingSystem.IsLinux() && !string.IsNullOrEmpty(workingDirectory))
        {
            var libraryPath = string.Join(':', CollectLibraryDirectories(workingDirectory));
            var existing = startInfo.Environment.TryGetValue("LD_LIBRARY_PATH", out var value) ? value : null;
            startInfo.Environment["LD_LIBRARY_PATH"] = string.IsNullOrEmpty(existing)
                ? libraryPath
                : $"{libraryPath}:{existing}";
        }

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            logger.LogInformation(
                "启动 llama-server：{Path}（端口 {Port}，工作目录 {WorkingDirectory}）",
                executablePath,
                port,
                workingDirectory ?? "—");
            process = Process.Start(startInfo)
                      ?? throw new OcrEngineException("Engine.Error.LlamaServerStart", detail: executablePath);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            logger.LogError(ex, "llama-server 启动失败：{Path}", executablePath);
            throw new OcrEngineException("Engine.Error.LlamaServerStart", detail: $"{executablePath}: {ex.Message}");
        }

        var host = new LlamaServerHost(process, port, logger);
        host.Pump(process.StandardOutput, logAsError: false, token);
        host.Pump(process.StandardError, logAsError: true, token);

        return await host.WaitReadyAsync(timeout, token).ConfigureAwait(false);
    }

    private async Task<LlamaServerHost> WaitReadyAsync(TimeSpan timeout, CancellationToken token)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();

            if (_process.HasExited)
            {
                var exitCode = TryGetExitCode();
                var tail = ErrorTail();

                // stderr 平时只在 Debug 级，出问题必须落到默认日志里，否则用户只能看到「启动失败」。
                _logger.LogError(
                    "llama-server 启动后立即退出（退出码 {ExitCode}）：{Detail}", exitCode, tail);

                await DisposeAsync().ConfigureAwait(false);
                throw new OcrEngineException("Engine.Error.LlamaServerStart", detail: tail);
            }

            try
            {
                using var response = await ProbeClient
                    .GetAsync(new Uri(BaseAddress, "health"), token)
                    .ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    _logger.LogInformation("llama-server 就绪：端口 {Port}（PID {Pid}）", Port, _process.Id);
                    return this;
                }
            }
            catch (HttpRequestException)
            {
                // 端口尚未监听，继续等待
            }
            catch (TaskCanceledException) when (!token.IsCancellationRequested)
            {
                // 单次探测超时，继续等待
            }

            await Task.Delay(ProbeIntervalMilliseconds, token).ConfigureAwait(false);
        }

        var timeoutTail = ErrorTail();
        _logger.LogWarning("llama-server 未在 {Timeout} 内就绪：{Detail}", timeout, timeoutTail);

        await DisposeAsync().ConfigureAwait(false);
        throw new OcrEngineException("Engine.Error.LlamaServerTimeout", detail: timeoutTail);
    }

    private void Pump(StreamReader reader, bool logAsError, CancellationToken token)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    if (logAsError)
                    {
                        _errorTail.Enqueue(line);
                        while (_errorTail.Count > ErrorTailLines)
                        {
                            _errorTail.TryDequeue(out _);
                        }

                        _logger.LogDebug("llama-server: {Line}", line);
                    }
                    else
                    {
                        _logger.LogTrace("llama-server: {Line}", line);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }, CancellationToken.None);
    }

    private string ErrorTail() =>
        _errorTail.IsEmpty ? "llama-server 未输出错误信息" : string.Join(" | ", _errorTail);

    private int TryGetExitCode()
    {
        try
        {
            return _process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    private static int FindFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>
    /// Linux 下的库搜索路径：二进制所在目录 + 其下直接包含 <c>*.so*</c> 的子目录
    /// （不同发行包把库和可执行文件放一起或放在 <c>lib/</c>，两种都要能跑）。
    /// </summary>
    private static IEnumerable<string> CollectLibraryDirectories(string executableDirectory)
    {
        yield return executableDirectory;

        List<string> subdirectories;
        try
        {
            subdirectories = Directory
                .EnumerateDirectories(executableDirectory, "*", SearchOption.AllDirectories)
                .Take(16)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var directory in subdirectories)
        {
            bool hasLibrary;
            try
            {
                hasLibrary = Directory.EnumerateFiles(directory, "*.so*").Any();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (hasLibrary)
            {
                yield return directory;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or OperationCanceledException or NotSupportedException)
        {
            _logger.LogDebug(ex, "结束 llama-server 时出现异常（可忽略）");
        }
        finally
        {
            _process.Dispose();
        }
    }
}
