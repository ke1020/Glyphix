using System.Security.Cryptography;
using Glyphix.Ai;
using Glyphix.Core.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Glyphix.Tests;

/// <summary>已下完的文件按清单哈希复用，避免取消后重试时重下已完成文件。</summary>
public sealed class DownloadReuseTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "glyphix-reuse-tests", Guid.NewGuid().ToString("N"));

    private readonly DownloadService _service;

    public DownloadReuseTests()
    {
        Directory.CreateDirectory(_directory);
        _service = new DownloadService(
            new FakeProxyProvider(),
            new AiOptions { CacheDirectory = _directory, RuntimeIdentifier = "win-x64" },
            NullLogger<DownloadService>.Instance);
    }

    [Fact]
    public async Task TryReuseExistingAsync_MatchingHash_ReusesFile()
    {
        var path = WriteFile("model.gguf", 4096);
        var sha256 = Sha256Of(path);

        var result = await _service.TryReuseExistingAsync(
            Request(path, sha256), progress: null, CancellationToken.None);

        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Equal(sha256, result.Sha256);
        Assert.Equal(4096, result.BytesWritten);
    }

    [Fact]
    public async Task TryReuseExistingAsync_HashMismatch_ReturnsNull()
    {
        var path = WriteFile("model.gguf", 4096);

        var result = await _service.TryReuseExistingAsync(
            Request(path, new string('a', 64)), progress: null, CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task TryReuseExistingAsync_FileMissing_ReturnsNull()
    {
        var path = Path.Combine(_directory, "missing.gguf");

        var result = await _service.TryReuseExistingAsync(
            Request(path, new string('a', 64)), progress: null, CancellationToken.None);

        Assert.Null(result);
    }

    private static DownloadRequest Request(string path, string sha256) =>
        new(new Uri("https://example.com/model.gguf"), path, sha256, AllowResume: true, ExpectedRid: null);

    private string WriteFile(string name, int bytes)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, Enumerable.Range(0, bytes).Select(static i => (byte)i).ToArray());
        return path;
    }

    private static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响断言结果。
        }
    }

    private sealed class FakeProxyProvider : IProxyEndpointProvider
    {
        public Task<ProxyEndpoint?> ResolveAsync(CancellationToken token) =>
            Task.FromResult<ProxyEndpoint?>(new ProxyEndpoint(false, null, null, [], "直连"));
    }
}
