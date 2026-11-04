using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 共享运行时安装：按当前 RID 从 <c>runtimes.json</c> 下载后端包（llama.cpp 等），校验后解压到
/// <c>{Data}/tools/{kind}/{rid}/</c>，供 Media 层的子进程适配器直接启动。
/// 运行时按 <c>runtimeId</c> 共享：多个引擎引用同一运行时只装一份，重装即覆盖，卸载对全部引用方生效。
/// </summary>
public sealed class RuntimeInstallService : IRuntimeInstallService, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly IEngineRegistry _registry;
    private readonly IDownloadService _download;
    private readonly IAppPaths _paths;
    private readonly IPlatformService _platform;
    private readonly ILogger<RuntimeInstallService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public RuntimeInstallService(
        IEngineRegistry registry,
        IDownloadService download,
        IAppPaths paths,
        IPlatformService platform,
        ILogger<RuntimeInstallService> logger)
    {
        _registry = registry;
        _download = download;
        _paths = paths;
        _platform = platform;
        _logger = logger;
    }

    public Task<ModelInstallState> GetStateAsync(string runtimeId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var resolved = Resolve(runtimeId);
        if (resolved.Package is null || resolved.Runtime is null)
        {
            return Task.FromResult(ModelInstallState.Unsupported);
        }

        var directory = TargetDirectory(resolved.Runtime.Kind, resolved.Package.Rid);
        var installed = Directory.Exists(directory)
                        && Directory.EnumerateFileSystemEntries(directory).Any();
        return Task.FromResult(installed ? ModelInstallState.Installed : ModelInstallState.NotInstalled);
    }

    public async Task InstallAsync(
        string runtimeId,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var resolved = Resolve(runtimeId);
            if (resolved.Runtime is null)
            {
                throw new ModelInstallException("Runtime.Error.NotFound", detail: runtimeId);
            }

            if (resolved.Package is null)
            {
                throw new ModelInstallException("Runtime.Error.Unsupported", detail: _platform.RuntimeIdentifier);
            }

            var runtime = resolved.Runtime;
            var package = resolved.Package;
            var extension = string.Equals(package.Format, "tar.gz", StringComparison.OrdinalIgnoreCase) ? ".tar.gz" : ".zip";
            var packagePath = Path.Combine(
                _paths.DownloadDirectory,
                $"{runtime.Id}-{runtime.Version}-{package.Rid}{extension}");
            var target = TargetDirectory(runtime.Kind, package.Rid);
            var staging = Path.Combine(
                _paths.DataDirectory, "tools", ".staging", runtime.Kind, $"{package.Rid}-{Guid.NewGuid():N}");

            var installWatch = Stopwatch.StartNew();
            try
            {
                _logger.LogDebug(
                    "运行时安装开始：{RuntimeId} v{Version}（{Rid}，{Bytes} 字节，格式 {Format}，目标 {Target}）",
                    runtime.Id,
                    runtime.Version,
                    package.Rid,
                    package.Size,
                    package.Format,
                    target);

                progress?.Report(new ModelInstallProgress(ModelInstallState.Downloading, 0, null));
                var downloadProgress = new Progress<DownloadProgress>(value =>
                    progress?.Report(new ModelInstallProgress(ModelInstallState.Downloading, value.Progress, null)));

                var attempt = await MultiUrlDownloader.DownloadAsync(
                    _download,
                    package.Urls,
                    packagePath,
                    package.Sha256,
                    downloadProgress,
                    token,
                    package.Rid,
                    (url, result) => _logger.LogWarning(
                        "运行时下载地址失败，尝试下一个：{Url}（{RuntimeId} / {Rid}，{Error}）",
                        url,
                        runtime.Id,
                        package.Rid,
                        result.ErrorMessageKey)).ConfigureAwait(false);

                var downloaded = attempt.Result;
                if (!downloaded.Success)
                {
                    throw new ModelInstallException(downloaded.ErrorMessageKey ?? "Install.Error.DownloadFailed");
                }

                if (attempt.SuccessfulUrl is { } usedUrl
                    && !string.Equals(usedUrl, package.Urls[0], StringComparison.Ordinal))
                {
                    _logger.LogInformation(
                        "已切换到备用下载地址：{Url}（{RuntimeId} / {Rid}）", usedUrl, runtime.Id, package.Rid);
                }

                _logger.LogDebug(
                    "运行时包下载完成：{Path}（{Bytes} 字节，耗时 {Elapsed} ms）",
                    packagePath,
                    downloaded.BytesWritten,
                    installWatch.ElapsedMilliseconds);

                progress?.Report(new ModelInstallProgress(ModelInstallState.Verifying, 0.85, null));

                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, recursive: true);
                }

                Directory.CreateDirectory(staging);
                var extractWatch = Stopwatch.StartNew();
                Extract(packagePath, package.Format, staging);
                _logger.LogDebug(
                    "运行时解压完成：{Format} → {Staging}（耗时 {Elapsed} ms）",
                    package.Format,
                    staging,
                    extractWatch.ElapsedMilliseconds);

                if (!Directory.EnumerateFileSystemEntries(staging).Any())
                {
                    throw new ModelInstallException("Runtime.Error.ExtractFailed", detail: package.Rid);
                }

                await File.WriteAllTextAsync(
                    Path.Combine(staging, "runtime.json"),
                    JsonSerializer.Serialize(
                        new RuntimeInstallMetadata(
                            runtime.Id,
                            runtime.Kind,
                            runtime.Version,
                            package.Rid,
                            downloaded.Sha256 ?? package.Sha256,
                            attempt.SuccessfulUrl ?? package.Urls[0],
                            DateTimeOffset.UtcNow),
                        JsonOptions),
                    new UTF8Encoding(false),
                    token).ConfigureAwait(false);

                progress?.Report(new ModelInstallProgress(ModelInstallState.Installing, 0.92, null));

                TryDeleteDirectory(target);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(staging, target);

                TryDelete(packagePath);
                progress?.Report(new ModelInstallProgress(ModelInstallState.Installed, 1, null));
                _logger.LogInformation(
                    "共享运行时安装完成：{RuntimeId}（{Kind} {Version} / {Rid}）→ {Target}",
                    runtime.Id,
                    runtime.Kind,
                    runtime.Version,
                    package.Rid,
                    target);
                _logger.LogDebug("运行时安装总耗时：{Elapsed} ms", installWatch.ElapsedMilliseconds);
            }
            catch (OperationCanceledException)
            {
                // 取消按“暂停”处理：已下完的安装包保留，下次安装校验通过即可直接复用。
                TryDeleteDirectory(staging);
                throw;
            }
            catch (ModelInstallException)
            {
                TryDeleteDirectory(staging);
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                TryDeleteDirectory(staging);
                _logger.LogError(ex, "运行时安装失败：{RuntimeId}", runtimeId);
                throw new ModelInstallException("Runtime.Error.ExtractFailed", detail: ex.Message);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task UninstallAsync(string runtimeId, CancellationToken token)
    {
        var resolved = Resolve(runtimeId);
        if (resolved.Runtime is null || resolved.Package is null)
        {
            return Task.CompletedTask;
        }

        var target = TargetDirectory(resolved.Runtime.Kind, resolved.Package.Rid);

        try
        {
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }

            _logger.LogInformation(
                "共享运行时已移除：{RuntimeId}（{Kind} / {Rid}）",
                resolved.Runtime.Id,
                resolved.Runtime.Kind,
                resolved.Package.Rid);
            return Task.CompletedTask;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "移除运行时失败：{RuntimeId}", runtimeId);
            throw new ModelInstallException("Runtime.Error.UninstallFailed", detail: ex.Message);
        }
    }

    /// <summary>
    /// 运行时不在独立注册表里：从任一引用它的引擎描述中取回共享运行时条目
    /// （同一 runtimeId 的各引擎持有的实例内容一致）。
    /// </summary>
    private (RuntimeComponentDescriptor? Runtime, EngineRuntimePackage? Package) Resolve(string runtimeId)
    {
        if (string.IsNullOrWhiteSpace(runtimeId))
        {
            return (null, null);
        }

        var runtime = _registry.GetEngines()
            .Select(engine => engine.Runtime)
            .FirstOrDefault(item => item is not null && string.Equals(item.Id, runtimeId, StringComparison.Ordinal));
        return (runtime, runtime?.ForRid(_platform.RuntimeIdentifier));
    }

    private string TargetDirectory(string kind, string rid) =>
        Path.Combine(_paths.DataDirectory, "tools", kind, rid);

    private static void Extract(string packagePath, string format, string destination)
    {
        if (string.Equals(format, "tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            ExtractTarGz(packagePath, destination);
            return;
        }

        ZipFile.ExtractToDirectory(packagePath, destination, overwriteFiles: true);
    }

    /// <summary>
    /// tar.gz 解压：跳过符号/硬链接（Windows 上创建链接会失败），并阻止路径穿越。
    /// </summary>
    private static void ExtractTarGz(string packagePath, string destination)
    {
        var root = Path.GetFullPath(destination);
        using var file = File.OpenRead(packagePath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);

        while (reader.GetNextEntry() is { } entry)
        {
            if (entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
            {
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(root, entry.Name));
            if (!target.StartsWith(root, StringComparison.Ordinal))
            {
                continue;
            }

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            entry.ExtractToFile(target, overwrite: true);
        }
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
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }

    private sealed record RuntimeInstallMetadata(
        string Id,
        string Kind,
        string Version,
        string Rid,
        string Sha256,
        string Url,
        DateTimeOffset InstalledAt);
}
