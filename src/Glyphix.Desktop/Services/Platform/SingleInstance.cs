using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using Glyphix.Platform;
using Serilog;

namespace Glyphix.Desktop.Services.Platform;

/// <summary>Windows：命名 Mutex + 命名管道（设计文档 §6.6）。</summary>
public sealed class WindowsSingleInstance : ISingleInstance, IDisposable
{
    private const string MutexName = @"Local\Glyphix.SingleInstance";
    private const string PipeName = "Glyphix.Instance";

    private Mutex? _mutex;
    private NamedPipeServerStream? _server;
    private CancellationTokenSource? _cts;

    public bool TryAcquire(out IInstanceChannel? channel)
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            _mutex.Dispose();
            _mutex = null;
            channel = null;
            return false;
        }

        _cts = new CancellationTokenSource();
        _server = new NamedPipeServerStream(
            PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        channel = new NamedPipeChannel(_server, _cts.Token);
        return true;
    }

    public async Task ForwardAsync(IReadOnlyList<string> args, CancellationToken token)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.Asynchronous);
            await client.ConnectAsync(2000, token).ConfigureAwait(false);
            await InstanceWire.WriteAsync(client, args, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or SocketException)
        {
            Log.Warning(ex, "向第一实例转发参数失败");
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _server?.Dispose();
        _mutex?.Dispose();
        _cts?.Dispose();
    }
}

/// <summary>macOS / Linux：文件锁 + Unix domain socket（设计文档 §6.6）。</summary>
public sealed class UnixSingleInstance : ISingleInstance, IDisposable
{
    private readonly string _lockPath;
    private readonly string _socketPath;
    private FileStream? _lock;
    private Socket? _listener;
    private CancellationTokenSource? _cts;

    public UnixSingleInstance(string configDirectory, string cacheDirectory)
    {
        _lockPath = Path.Combine(configDirectory, ".instance.lock");
        _socketPath = Path.Combine(cacheDirectory, "ipc.sock");
    }

    public bool TryAcquire(out IInstanceChannel? channel)
    {
        channel = null;
        try
        {
            _lock = new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            // 锁被占用：另一个实例在运行。
            return false;
        }

        try
        {
            if (File.Exists(_socketPath))
            {
                File.Delete(_socketPath);
            }

            _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _listener.Bind(new UnixDomainSocketEndPoint(_socketPath));
            _listener.Listen(1);

            _cts = new CancellationTokenSource();
            channel = new UnixSocketChannel(_listener, _cts.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            Log.Warning(ex, "创建实例 socket 失败，单实例功能降级（仍可启动）");
            _listener?.Dispose();
            _listener = null;
            _lock?.Dispose();
            _lock = null;
            return false;
        }
    }

    public async Task ForwardAsync(IReadOnlyList<string> args, CancellationToken token)
    {
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), token).ConfigureAwait(false);
            await using var stream = new NetworkStream(socket, ownsSocket: false);
            await InstanceWire.WriteAsync(stream, args, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            Log.Warning(ex, "向第一实例转发参数失败");
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _listener?.Dispose();
        _lock?.Dispose();
        _cts?.Dispose();
    }
}

internal static class InstanceWire
{
    public static async Task WriteAsync(Stream stream, IReadOnlyList<string> args, CancellationToken token)
    {
        var payload = string.Join('\n', args.Select(arg => arg.Replace('\n', ' ')));
        var bytes = Encoding.UTF8.GetBytes(payload);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<string>> ReadAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
        if (read == 0)
        {
            return [];
        }

        var text = Encoding.UTF8.GetString(buffer, 0, read);
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}

internal sealed class NamedPipeChannel : IInstanceChannel, IDisposable
{
    private readonly NamedPipeServerStream _server;

    public NamedPipeChannel(NamedPipeServerStream server, CancellationToken token)
    {
        _server = server;
        _ = AcceptLoopAsync(token);
    }

    public event EventHandler<InstanceMessage>? MessageReceived;

    public async Task SendAsync(InstanceMessage message, CancellationToken token)
    {
        if (!_server.IsConnected)
        {
            await _server.WaitForConnectionAsync(token).ConfigureAwait(false);
        }

        await InstanceWire.WriteAsync(_server, message.Arguments, token).ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await _server.WaitForConnectionAsync(token).ConfigureAwait(false);
                var args = await InstanceWire.ReadAsync(_server, token).ConfigureAwait(false);
                MessageReceived?.Invoke(this, new InstanceMessage(args));
                _server.Disconnect();
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
                return;
            }
        }
    }

    public void Dispose() => _server.Dispose();
}

internal sealed class UnixSocketChannel : IInstanceChannel, IDisposable
{
    private readonly Socket _listener;

    public UnixSocketChannel(Socket listener, CancellationToken token)
    {
        _listener = listener;
        _ = AcceptLoopAsync(token);
    }

    public event EventHandler<InstanceMessage>? MessageReceived;

    public async Task SendAsync(InstanceMessage message, CancellationToken token)
    {
        using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await client.ConnectAsync(_listener.LocalEndPoint!, token).ConfigureAwait(false);
        await using var stream = new NetworkStream(client, ownsSocket: false);
        await InstanceWire.WriteAsync(stream, message.Arguments, token).ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var client = await _listener.AcceptAsync(token).ConfigureAwait(false);
                await using var stream = new NetworkStream(client, ownsSocket: false);
                var args = await InstanceWire.ReadAsync(stream, token).ConfigureAwait(false);
                MessageReceived?.Invoke(this, new InstanceMessage(args));
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }
        }
    }

    public void Dispose() => _listener.Dispose();
}
