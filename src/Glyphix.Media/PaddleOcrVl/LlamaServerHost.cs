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

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            process = Process.Start(startInfo)
                      ?? throw new OcrEngineException("Engine.Error.LlamaServerStart", detail: executablePath);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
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
                await DisposeAsync().ConfigureAwait(false);
                throw new OcrEngineException("Engine.Error.LlamaServerStart", detail: ErrorTail());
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

        await DisposeAsync().ConfigureAwait(false);
        throw new OcrEngineException("Engine.Error.LlamaServerTimeout", detail: ErrorTail());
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

    private static int FindFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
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
