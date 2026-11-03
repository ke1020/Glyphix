using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services.Platform;

/// <summary>
/// 凭证不可用时的会话级存储：只保留在内存，退出即失效（设计文档 §6.5）。
/// </summary>
public sealed class InMemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);

    public bool IsAvailable => false;

    public Task<SecretResult> SaveAsync(string key, string secret, CancellationToken token)
    {
        _secrets[key] = secret;
        return Task.FromResult(new SecretResult(true, Persisted: false, "Secret.Warning.SessionOnly"));
    }

    public Task<SecretReadResult> ReadAsync(string key, CancellationToken token) =>
        Task.FromResult(_secrets.TryGetValue(key, out var secret)
            ? new SecretReadResult(true, secret, null)
            : new SecretReadResult(false, null, "Secret.Error.NotFound"));

    public Task DeleteAsync(string key, CancellationToken token)
    {
        _secrets.Remove(key);
        return Task.CompletedTask;
    }

    /// <summary>退出时清空会话凭证。</summary>
    public void Clear() => _secrets.Clear();
}

/// <summary>
/// Windows Credential Manager 实现（CredWrite/CredRead/CredDelete）。
/// 平台 API 调用失败时降级为会话级存储，并把“仅本次会话有效”作为提示返回。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSecretStore : ISecretStore, IDisposable
{
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const string TargetPrefix = "Glyphix:";

    private readonly InMemorySecretStore _fallback = new();
    private readonly ILogger<WindowsSecretStore> _logger;

    public WindowsSecretStore(ILogger<WindowsSecretStore> logger) => _logger = logger;

    public bool IsAvailable { get; private set; } = true;

    public async Task<SecretResult> SaveAsync(string key, string secret, CancellationToken token)
    {
        if (!IsAvailable)
        {
            return await _fallback.SaveAsync(key, secret, token).ConfigureAwait(false);
        }

        try
        {
            return await Task.Run(() => Write(key, secret), token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ExternalException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "写入 Windows 凭证失败，降级为会话级存储");
            IsAvailable = false;
            return await _fallback.SaveAsync(key, secret, token).ConfigureAwait(false);
        }
    }

    public async Task<SecretReadResult> ReadAsync(string key, CancellationToken token)
    {
        if (!IsAvailable)
        {
            return await _fallback.ReadAsync(key, token).ConfigureAwait(false);
        }

        try
        {
            return await Task.Run(() => Read(key), token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "读取 Windows 凭证失败");
            return new SecretReadResult(false, null, "Secret.Error.ReadFailed");
        }
    }

    public async Task DeleteAsync(string key, CancellationToken token)
    {
        await _fallback.DeleteAsync(key, token).ConfigureAwait(false);
        if (!IsAvailable)
        {
            return;
        }

        await Task.Run(() =>
        {
            var target = TargetPrefix + key;
            if (!CredDelete(target, CredTypeGeneric, 0))
            {
                var error = Marshal.GetLastWin32Error();
                if (error != 1168)
                {
                    _logger.LogWarning("删除 Windows 凭证失败：{Error}", error);
                }
            }
        }, token).ConfigureAwait(false);
    }

    public void Dispose() => _fallback.Clear();

    private SecretResult Write(string key, string secret)
    {
        var target = TargetPrefix + key;
        var blob = Marshal.StringToCoTaskMemUni(secret);
        try
        {
            var credential = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = target,
                CredentialBlobSize = (uint)(secret.Length * sizeof(char)),
                CredentialBlob = blob,
                Persist = CredPersistLocalMachine,
                UserName = "Glyphix"
            };

            if (!CredWrite(ref credential, 0))
            {
                var error = Marshal.GetLastWin32Error();
                throw new ExternalException($"CredWrite failed: {error}", error);
            }

            return new SecretResult(true, Persisted: true, null);
        }
        finally
        {
            Marshal.FreeCoTaskMem(blob);
        }
    }

    private SecretReadResult Read(string key)
    {
        var target = TargetPrefix + key;
        if (!CredRead(target, CredTypeGeneric, 0, out var handle))
        {
            var error = Marshal.GetLastWin32Error();
            return error == 1168
                ? new SecretReadResult(false, null, "Secret.Error.NotFound")
                : new SecretReadResult(false, null, "Secret.Error.ReadFailed");
        }

        try
        {
            var credential = Marshal.PtrToStructure<Credential>(handle);
            var secret = credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0
                ? string.Empty
                : Marshal.PtrToStringUni(credential.CredentialBlob, (int)credential.CredentialBlobSize / sizeof(char));

            return new SecretReadResult(true, secret, null);
        }
        finally
        {
            CredFree(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("advapi32", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32")]
    private static extern void CredFree(IntPtr buffer);
}
