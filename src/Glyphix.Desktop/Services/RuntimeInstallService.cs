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
    /// <summary>运行时包内的清单文件名；拖入导入时据此区分模型包与运行时包。</summary>
    internal const string PackageManifestFileName = "glyphix-runtime.json";

    internal const string PackagePayloadPrefix = "payload/";
    internal const string PackageFormatName = "glyphix-runtime-package";
    internal const int PackageFormatVersion = 1;

    /// <summary>
    /// 安装元数据文件名（记录这份运行时从哪来：来源地址、安装时间）。
    /// 属于本机状态而不是运行时内容，导出时剔除、导入与随包复制时重新生成。
    /// </summary>
    internal const string InstallMetadataFileName = "runtime.json";

    /// <summary>超过该大小的单文件不再压缩：dll/可执行文件压缩收益有限。</summary>
    private const long CompressionSkipThreshold = 64L * 1024 * 1024;

    /// <summary>随包运行时被用户移除后的标记文件（与随包模型同构，按 runtimeId 记版本）。</summary>
    private const string UninstallMarkerFileName = "uninstalled-bundled.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly IEngineRegistry _registry;
    private readonly IDownloadService _download;
    private readonly IAppPaths _paths;
    private readonly IPlatformService _platform;
    private readonly ILogger<RuntimeInstallService> _logger;
    private readonly BundledUninstallMarkers _uninstalled;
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
        _uninstalled = new BundledUninstallMarkers(
            Path.Combine(paths.DataDirectory, "tools", ".state", UninstallMarkerFileName),
            logger);
    }

    public Task<ModelInstallState> GetStateAsync(string runtimeId, CancellationToken token) =>
        GetStateAsync(runtimeId, null, token);

    /// <summary>
    /// 指定后端变体的安装状态：目录里装的必须是这个后端才算「已安装」
    /// （同一 RID 只装一份，其它变体行应显示「安装」而不是「已安装」）。
    /// </summary>
    public async Task<ModelInstallState> GetStateAsync(string runtimeId, string? backend, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var resolved = Resolve(runtimeId, backend);
        if (resolved.Package is null || resolved.Runtime is null)
        {
            return ModelInstallState.Unsupported;
        }

        var directory = TargetDirectory(resolved.Runtime.Kind, resolved.Package.Rid);
        if (!Directory.Exists(directory) || !Directory.EnumerateFileSystemEntries(directory).Any())
        {
            return ModelInstallState.NotInstalled;
        }

        if (string.IsNullOrWhiteSpace(backend))
        {
            return ModelInstallState.Installed;
        }

        var installed = await GetInstalledAsync(runtimeId, token).ConfigureAwait(false);
        var installedBackend = installed?.Backend;
        if (string.IsNullOrWhiteSpace(installedBackend))
        {
            // 旧版 runtime.json / 随包目录没记后端：只有清单默认变体算「已安装」，
            // 免得同一份内容让所有变体行都显示「已安装」。
            var defaultBackend = Resolve(runtimeId).Package?.Backend;
            return string.Equals(backend, defaultBackend, StringComparison.OrdinalIgnoreCase)
                ? ModelInstallState.Installed
                : ModelInstallState.NotInstalled;
        }

        return string.Equals(installedBackend, backend, StringComparison.OrdinalIgnoreCase)
            ? ModelInstallState.Installed
            : ModelInstallState.NotInstalled;
    }

    /// <summary>
    /// 读取本地 <c>runtime.json</c>：UI 上显示的版本/后端以实际安装内容为准，
    /// 而不是清单里声明的版本（导入的包可能是别的构建号）。目录不存在或没有元数据时返回 null。
    /// </summary>
    public Task<RuntimeInstallInfo?> GetInstalledAsync(string runtimeId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var resolved = Resolve(runtimeId);
        if (resolved.Runtime is null || resolved.Package is null)
        {
            return Task.FromResult<RuntimeInstallInfo?>(null);
        }

        var path = Path.Combine(
            TargetDirectory(resolved.Runtime.Kind, resolved.Package.Rid), InstallMetadataFileName);
        if (!File.Exists(path))
        {
            return Task.FromResult<RuntimeInstallInfo?>(null);
        }

        try
        {
            return Task.FromResult(
                JsonSerializer.Deserialize<RuntimeInstallInfo>(File.ReadAllText(path), JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogDebug(ex, "读取运行时装元数据失败：{Path}", path);
            return Task.FromResult<RuntimeInstallInfo?>(null);
        }
    }

    public Task InstallAsync(
        string runtimeId,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token) =>
        InstallAsync(runtimeId, null, progress, token);

    public async Task InstallAsync(
        string runtimeId,
        string? backend,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var resolved = Resolve(runtimeId, backend);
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
                // 解压可能丢可执行位（尤其 zip 与 Windows 侧打的包），统一兜底恢复。
                EnsureUnixExecutableModes(staging);
                // zip 不保存软链接，llama.cpp 的 libX.so.N（SONAME）需按文件名补回来。
                EnsureLibrarySonameLinks(staging);
                _logger.LogDebug(
                    "运行时解压完成：{Format} → {Staging}（耗时 {Elapsed} ms）",
                    package.Format,
                    staging,
                    extractWatch.ElapsedMilliseconds);

                if (!Directory.EnumerateFileSystemEntries(staging).Any())
                {
                    throw new ModelInstallException("Runtime.Error.ExtractFailed", detail: package.Rid);
                }

                // 附属包（CUDA 运行库 cudart 等）：解压后合并进主包目录，
                // llama.cpp 的 CUDA 构建要求 cudart/cublas 等 DLL 与 llama-server 同目录。
                await InstallLibrariesAsync(runtime, package, staging, progress, token).ConfigureAwait(false);

                await File.WriteAllTextAsync(
                    Path.Combine(staging, InstallMetadataFileName),
                    JsonSerializer.Serialize(
                        new RuntimeInstallInfo(
                            runtime.Id,
                            runtime.Kind,
                            runtime.Version,
                            package.Rid,
                            downloaded.Sha256 ?? package.Sha256,
                            attempt.SuccessfulUrl ?? package.Urls[0],
                            DateTimeOffset.UtcNow)
                        {
                            Backend = package.Backend
                        },
                        JsonOptions),
                    new UTF8Encoding(false),
                    token).ConfigureAwait(false);

                progress?.Report(new ModelInstallProgress(ModelInstallState.Installing, 0.92, null));

                TryDeleteDirectory(target);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(staging, target);
                await _uninstalled.ClearAsync(runtime.Id, CancellationToken.None).ConfigureAwait(false);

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

    /// <summary>
    /// 下载并解压附属包（CUDA 运行库 <c>cudart-llama-*</c> 等），把文件合并进主包目录。
    /// 主包已由 <see cref="Extract"/> 摊平单层根目录，因此暂存目录就是 llama-server 所在目录，
    /// 附属包合到同一层即「自动适配主包」：不用用户手工把 DLL 拖到 exe 旁边。
    /// </summary>
    private async Task InstallLibrariesAsync(
        RuntimeComponentDescriptor runtime,
        EngineRuntimePackage package,
        string staging,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token)
    {
        if (package.Libraries.Count == 0)
        {
            return;
        }

        for (var index = 0; index < package.Libraries.Count; index++)
        {
            var library = package.Libraries[index];
            var extension = string.Equals(library.Format, "tar.gz", StringComparison.OrdinalIgnoreCase)
                ? ".tar.gz"
                : ".zip";
            var libraryPath = Path.Combine(
                _paths.DownloadDirectory,
                $"{runtime.Id}-{runtime.Version}-{package.Rid}-lib{index}{extension}");
            var libraryStaging = Path.Combine(
                _paths.DataDirectory,
                "tools",
                ".staging",
                runtime.Kind,
                $"{package.Rid}-lib{index}-{Guid.NewGuid():N}");

            try
            {
                // 附属包可能与主包同量级（cudart ≈ 400 MB），进度条在 0.85→0.90 之间单独走一段。
                var libraryProgress = new Progress<DownloadProgress>(value =>
                    progress?.Report(new ModelInstallProgress(
                        ModelInstallState.Downloading,
                        0.85 + 0.05 * (index + value.Progress) / package.Libraries.Count,
                        null)));

                var attempt = await MultiUrlDownloader.DownloadAsync(
                    _download,
                    library.Urls,
                    libraryPath,
                    library.Sha256,
                    libraryProgress,
                    token,
                    package.Rid,
                    (url, result) => _logger.LogWarning(
                        "运行时附属包下载地址失败，尝试下一个：{Url}（{RuntimeId} / {Rid}，{Error}）",
                        url,
                        runtime.Id,
                        package.Rid,
                        result.ErrorMessageKey)).ConfigureAwait(false);

                if (!attempt.Result.Success)
                {
                    throw new ModelInstallException(attempt.Result.ErrorMessageKey ?? "Install.Error.DownloadFailed");
                }

                TryDeleteDirectory(libraryStaging);
                Directory.CreateDirectory(libraryStaging);
                Extract(libraryPath, library.Format, libraryStaging);
                MergeDirectory(libraryStaging, staging);
                // 附属包里的 libX.so.N 同样需要补 SONAME 链接。
                EnsureLibrarySonameLinks(staging);

                _logger.LogDebug(
                    "运行时附属包已合并：{Library}（{Bytes} 字节）→ {Staging}",
                    Path.GetFileName(libraryPath),
                    attempt.Result.BytesWritten,
                    staging);
            }
            finally
            {
                TryDeleteDirectory(libraryStaging);
                TryDelete(libraryPath);
            }
        }
    }

    /// <summary>把解压出来的文件并入主包目录（保留相对路径，重名覆盖）。</summary>
    private static void MergeDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);

        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Move(file, Path.Combine(destination, Path.GetRelativePath(source, file)), overwrite: true);
        }
    }

    public async Task UninstallAsync(string runtimeId, CancellationToken token)
    {
        var resolved = Resolve(runtimeId);
        if (resolved.Runtime is null || resolved.Package is null)
        {
            return;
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
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "移除运行时失败：{RuntimeId}", runtimeId);
            throw new ModelInstallException("Runtime.Error.UninstallFailed", detail: ex.Message);
        }

        // 随包运行时：记下“用户主动移除”，下次启动不再自动复制回来（与随包模型一致）。
        if (BundledSourceDirectory(resolved.Runtime.Kind, resolved.Package.Rid) is not null)
        {
            await _uninstalled.MarkAsync(resolved.Runtime.Id, resolved.Runtime.Version, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    public async Task EnsureBundledRuntimesAsync(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        foreach (var runtime in EnumerateRuntimes())
        {
            token.ThrowIfCancellationRequested();

            var package = runtime.ForRid(_platform.RuntimeIdentifier);
            if (package is null)
            {
                continue;
            }

            var target = TargetDirectory(runtime.Kind, package.Rid);
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            {
                // 已安装：顺手补齐历史版本解压时丢掉的 SONAME 链接，用户不必为此重装运行时。
                RepairLibraryLinks(target, runtime.Id);
                continue;
            }

            var source = BundledSourceDirectory(runtime.Kind, package.Rid);
            if (source is null)
            {
                // 未随包分发：保持“未安装”，由在线安装或导入补齐。
                _logger.LogDebug(
                    "运行时未随包分发：{RuntimeId}（{Kind} / {Rid}，应在 {Root}）",
                    runtime.Id,
                    runtime.Kind,
                    package.Rid,
                    _paths.BundledRuntimeDirectory);
                continue;
            }

            if (await _uninstalled.IsMarkedAsync(runtime.Id, runtime.Version, token).ConfigureAwait(false))
            {
                _logger.LogDebug(
                    "跳过用户已移除的随包运行时：{RuntimeId} v{Version}", runtime.Id, runtime.Version);
                continue;
            }

            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                // 等锁期间可能刚被在线安装/导入补上，再确认一次。
                if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
                {
                    continue;
                }

                var staging = Path.Combine(
                    _paths.DataDirectory,
                    "tools",
                    ".staging",
                    runtime.Kind,
                    $"{package.Rid}-{Guid.NewGuid():N}");

                var watch = Stopwatch.StartNew();
                try
                {
                    Directory.CreateDirectory(staging);
                    await CopyDirectoryAsync(source, staging, token).ConfigureAwait(false);
                    EnsureUnixExecutableModes(staging);
                    EnsureLibrarySonameLinks(staging);

                    await File.WriteAllTextAsync(
                        Path.Combine(staging, InstallMetadataFileName),
                        JsonSerializer.Serialize(
                            // 随包目录不带后端信息：Backend 留空，避免把打包者放进去的 GPU 版谎报成 catalog 的默认后端。
                            new RuntimeInstallInfo(
                                runtime.Id,
                                runtime.Kind,
                                runtime.Version,
                                package.Rid,
                                string.Empty,
                                "bundled",
                                DateTimeOffset.UtcNow),
                            JsonOptions),
                        new UTF8Encoding(false),
                        token).ConfigureAwait(false);

                    TryDeleteDirectory(target);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    Directory.Move(staging, target);

                    _logger.LogInformation(
                        "随包运行时已就位：{RuntimeId} v{Version}（{Kind} / {Rid}）→ {Target}（{Elapsed} ms）",
                        runtime.Id,
                        runtime.Version,
                        runtime.Kind,
                        package.Rid,
                        target,
                        watch.ElapsedMilliseconds);
                }
                catch (OperationCanceledException)
                {
                    TryDeleteDirectory(staging);
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // 复制失败只影响“免下载”，仍可在线安装或导入：记警告后继续下一个运行时。
                    TryDeleteDirectory(staging);
                    _logger.LogWarning(
                        ex,
                        "随包运行时复制失败：{RuntimeId}（{Source} → {Target}）",
                        runtime.Id,
                        source,
                        target);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    public async Task<RuntimePackageResult> ExportAsync(
        string runtimeId,
        string destinationPath,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var resolved = Resolve(runtimeId);
        if (resolved.Runtime is null)
        {
            return RuntimePackageResult.Fail("Runtime.Error.NotFound", runtimeId);
        }

        if (resolved.Package is null)
        {
            return RuntimePackageResult.Fail("Runtime.Error.Unsupported", _platform.RuntimeIdentifier);
        }

        var runtime = resolved.Runtime;
        var package = resolved.Package;
        var source = TargetDirectory(runtime.Kind, package.Rid);
        if (!Directory.Exists(source) || !Directory.EnumerateFileSystemEntries(source).Any())
        {
            return RuntimePackageResult.Fail("Runtime.Error.NotInstalled", runtimeId);
        }

        // 导出以本地实际安装为准：用户导入的可能是别的构建号/后端，不能按清单重写。
        var installed = await GetInstalledAsync(runtimeId, token).ConfigureAwait(false);
        var version = string.IsNullOrWhiteSpace(installed?.Version) ? runtime.Version : installed!.Version;
        var backend = string.IsNullOrWhiteSpace(installed?.Backend) ? null : installed!.Backend;

        var tempPath = destinationPath + ".tmp";
        var watch = Stopwatch.StartNew();
        try
        {
            progress?.Report(new ModelInstallProgress(ModelInstallState.Verifying, 0, null));

            var entries = Directory
                .EnumerateFiles(source, "*", SearchOption.AllDirectories)
                .Select(path => (FullPath: path, Relative: ToRelative(source, path)))
                // runtime.json 记的是「这份运行时从哪来」（来源地址、安装时间），属于本机状态。
                // 打进分发包装到别的机器上会让来源信息串味，导入端本来也会重新生成一份。
                .Where(item => !string.Equals(item.Relative, InstallMetadataFileName, StringComparison.Ordinal))
                .OrderBy(item => item.Relative, StringComparer.Ordinal)
                .ToArray();

            var totalBytes = entries.Sum(item => new FileInfo(item.FullPath).Length);
            var files = new List<RuntimePackageFile>(entries.Length);
            long scanned = 0;
            foreach (var (fullPath, relative) in entries)
            {
                token.ThrowIfCancellationRequested();
                var size = new FileInfo(fullPath).Length;
                var sha256 = await ModelPackageService.ComputeSha256Async(fullPath, token).ConfigureAwait(false);
                files.Add(new RuntimePackageFile(relative, size, sha256));

                scanned += size;
                if (totalBytes > 0)
                {
                    progress?.Report(new ModelInstallProgress(
                        ModelInstallState.Verifying, 0.3 * scanned / totalBytes, null));
                }
            }

            var manifest = new RuntimePackageManifest(
                PackageFormatName,
                PackageFormatVersion,
                runtime.Id,
                runtime.Kind,
                version,
                package.Rid,
                DateTimeOffset.UtcNow,
                files)
            {
                Backend = backend
            };

            var directory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            TryDelete(tempPath);

            long written = 0;
            using (var archive = await ZipFile.OpenAsync(tempPath, ZipArchiveMode.Create, token).ConfigureAwait(false))
            {
                var manifestEntry = archive.CreateEntry(PackageManifestFileName, CompressionLevel.Optimal);
                await using (var stream = await manifestEntry.OpenAsync(token).ConfigureAwait(false))
                {
                    await JsonSerializer.SerializeAsync(stream, manifest, JsonOptions, token).ConfigureAwait(false);
                }

                foreach (var (fullPath, relative) in entries)
                {
                    token.ThrowIfCancellationRequested();
                    var size = new FileInfo(fullPath).Length;
                    var level = size >= CompressionSkipThreshold
                        ? CompressionLevel.NoCompression
                        : CompressionLevel.Fastest;

                    var entry = archive.CreateEntry(PackagePayloadPrefix + relative, level);
                    await using var sourceStream = new FileStream(
                        fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                        bufferSize: 262_144, useAsync: true);
                    await using var target = await entry.OpenAsync(token).ConfigureAwait(false);

                    var buffer = new byte[262_144];
                    int read;
                    while ((read = await sourceStream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                        written += read;
                        if (totalBytes > 0)
                        {
                            progress?.Report(new ModelInstallProgress(
                                ModelInstallState.Installing, 0.3 + 0.7 * written / totalBytes, null));
                        }
                    }
                }
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            progress?.Report(new ModelInstallProgress(ModelInstallState.Installed, 1, null));
            _logger.LogInformation(
                "运行时包已导出：{RuntimeId} v{Version}（{Rid}）→ {Path}（{Elapsed} ms）",
                runtime.Id,
                version,
                package.Rid,
                destinationPath,
                watch.ElapsedMilliseconds);

            return RuntimePackageResult.Ok(runtime.Id, version, new FileInfo(destinationPath).Length);
        }
        catch (OperationCanceledException)
        {
            TryDelete(tempPath);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            TryDelete(tempPath);
            _logger.LogError(ex, "导出运行时包失败：{RuntimeId}", runtimeId);
            return RuntimePackageResult.Fail("Runtime.Error.ExportFailed", ex.Message);
        }
    }

    public async Task<RuntimePackageResult> ImportAsync(
        string packagePath,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);

        if (!File.Exists(packagePath))
        {
            return RuntimePackageResult.Fail("Package.Error.PackageMissing", packagePath);
        }

        ObjectDisposedException.ThrowIf(_disposed, this);

        ZipArchive archive;
        try
        {
            archive = await ZipFile.OpenAsync(packagePath, ZipArchiveMode.Read, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "打开运行时包失败：{Path}", packagePath);
            return RuntimePackageResult.Fail("Package.Error.InvalidFormat", ex.Message);
        }

        using (archive)
        {
            var manifestEntry = archive.GetEntry(PackageManifestFileName);
            if (manifestEntry is null)
            {
                return RuntimePackageResult.Fail("Package.Error.InvalidFormat", PackageManifestFileName);
            }

            RuntimePackageManifest? manifest;
            try
            {
                await using var stream = await manifestEntry.OpenAsync(token).ConfigureAwait(false);
                manifest = await JsonSerializer
                    .DeserializeAsync<RuntimePackageManifest>(stream, JsonOptions, token)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
            {
                _logger.LogError(ex, "解析运行时包清单失败：{Path}", packagePath);
                return RuntimePackageResult.Fail("Package.Error.InvalidFormat", ex.Message);
            }

            if (manifest is null
                || !IsSupportedPackageManifest(
                    manifest.Format,
                    manifest.FormatVersion,
                    manifest.RuntimeId,
                    manifest.Kind,
                    manifest.Version,
                    manifest.Rid))
            {
                return RuntimePackageResult.Fail("Package.Error.InvalidFormat", PackageManifestFileName);
            }

            // 运行时包按平台区分：跨平台包导入后不会被当前平台使用，直接拒绝并说明原因。
            if (!string.Equals(manifest.Rid, _platform.RuntimeIdentifier, StringComparison.OrdinalIgnoreCase))
            {
                return RuntimePackageResult.Fail(
                    "Runtime.Error.RidMismatch",
                    $"{manifest.Rid} ≠ {_platform.RuntimeIdentifier}");
            }

            var resolved = Resolve(manifest.RuntimeId);
            if (resolved.Runtime is null)
            {
                return RuntimePackageResult.Fail("Runtime.Error.NotFound", manifest.RuntimeId);
            }

            if (!string.Equals(manifest.Kind, resolved.Runtime.Kind, StringComparison.Ordinal))
            {
                return RuntimePackageResult.Fail("Package.Error.InvalidFormat", manifest.Kind);
            }

            var target = TargetDirectory(manifest.Kind, manifest.Rid);
            var staging = Path.Combine(
                _paths.DataDirectory,
                "tools",
                ".staging",
                manifest.Kind,
                $"{manifest.Rid}-{Guid.NewGuid():N}");

            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var watch = Stopwatch.StartNew();
                _logger.LogDebug(
                    "开始导入运行时包：{RuntimeId} v{Version}（{Rid}，{Count} 个文件，包 {Bytes} 字节）",
                    manifest.RuntimeId,
                    manifest.Version,
                    manifest.Rid,
                    manifest.Files.Count,
                    new FileInfo(packagePath).Length);

                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, recursive: true);
                }

                Directory.CreateDirectory(staging);
                progress?.Report(new ModelInstallProgress(ModelInstallState.Installing, 0, null));

                // 解压 payload：0 → 70%
                var payloadEntries = archive.Entries
                    .Where(entry => entry.FullName.StartsWith(PackagePayloadPrefix, StringComparison.Ordinal)
                                    && entry.FullName.Length > PackagePayloadPrefix.Length
                                    && !entry.FullName.EndsWith('/'))
                    .ToArray();
                var totalBytes = payloadEntries.Sum(entry => entry.Length);
                long extracted = 0;

                foreach (var entry in payloadEntries)
                {
                    token.ThrowIfCancellationRequested();
                    var relative = entry.FullName[PackagePayloadPrefix.Length..];
                    var filePath = ModelPackageService.ResolveInside(staging, relative);
                    if (filePath is null)
                    {
                        // 防路径穿越：包内出现越界路径直接判为非法包。
                        TryDeleteDirectory(staging);
                        return RuntimePackageResult.Fail("Package.Error.InvalidFormat", entry.FullName);
                    }

                    var parent = Path.GetDirectoryName(filePath);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }

                    await using var source = await entry.OpenAsync(token).ConfigureAwait(false);
                    await using var destination = new FileStream(
                        filePath, FileMode.Create, FileAccess.Write, FileShare.None,
                        bufferSize: 262_144, useAsync: true);
                    await source.CopyToAsync(destination, 262_144, token).ConfigureAwait(false);

                    extracted += entry.Length;
                    if (totalBytes > 0)
                    {
                        progress?.Report(new ModelInstallProgress(
                            ModelInstallState.Installing, 0.7 * extracted / totalBytes, null));
                    }
                }

                // 解压可能丢可执行位，统一兜底恢复（macOS/Linux 上 llama-server 必需）。
                EnsureUnixExecutableModes(staging);
                // 导入包是 zip，SONAME 软链接统一按文件名补回（导出端也无法保存链接）。
                EnsureLibrarySonameLinks(staging);

                // 校验包内清单：文件必须齐全、大小与 sha256 一致（70% → 95%）
                progress?.Report(new ModelInstallProgress(ModelInstallState.Verifying, 0.7, null));
                var verified = 0;
                foreach (var file in manifest.Files)
                {
                    token.ThrowIfCancellationRequested();
                    var filePath = ModelPackageService.ResolveInside(staging, file.Path);
                    if (filePath is null || !File.Exists(filePath))
                    {
                        TryDeleteDirectory(staging);
                        return RuntimePackageResult.Fail("Package.Error.Corrupt", file.Path);
                    }

                    var info = new FileInfo(filePath);
                    if (file.Size > 0 && info.Length != file.Size)
                    {
                        TryDeleteDirectory(staging);
                        return RuntimePackageResult.Fail("Package.Error.Corrupt", file.Path);
                    }

                    if (!string.IsNullOrWhiteSpace(file.Sha256))
                    {
                        var actual = await ModelPackageService.ComputeSha256Async(filePath, token).ConfigureAwait(false);
                        if (!string.Equals(actual, file.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            TryDeleteDirectory(staging);
                            return RuntimePackageResult.Fail("Package.Error.Corrupt", file.Path);
                        }
                    }

                    verified++;
                    progress?.Report(new ModelInstallProgress(
                        ModelInstallState.Verifying, 0.7 + 0.25 * verified / Math.Max(manifest.Files.Count, 1), null));
                }

                // 与在线安装、随包复制对齐：发行包常带一层根目录（llama-b12675/），这里上移一层，
                // 保证「在线安装 / 导入 / 随包」三种来源装出来的目录结构一致。
                // 旧包会把上一台机器的 runtime.json 一起带过来，先删掉：既避免来源串味，
                // 也不让这个多余文件挡掉下面的单层根目录判断。
                TryDelete(Path.Combine(staging, InstallMetadataFileName));
                FlattenSingleRoot(staging);

                progress?.Report(new ModelInstallProgress(ModelInstallState.Installing, 0.95, null));

                // 写安装元数据：与在线安装一致，后续按目录内容判断“已安装”。
                await File.WriteAllTextAsync(
                    Path.Combine(staging, InstallMetadataFileName),
                    JsonSerializer.Serialize(
                        new RuntimeInstallInfo(
                            manifest.RuntimeId,
                            manifest.Kind,
                            manifest.Version,
                            manifest.Rid,
                            string.Empty,
                            "imported",
                            DateTimeOffset.UtcNow)
                        {
                            Backend = string.IsNullOrWhiteSpace(manifest.Backend) ? null : manifest.Backend
                        },
                        JsonOptions),
                    new UTF8Encoding(false),
                    token).ConfigureAwait(false);

                TryDeleteDirectory(target);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(staging, target);
                await _uninstalled.ClearAsync(manifest.RuntimeId, CancellationToken.None).ConfigureAwait(false);

                progress?.Report(new ModelInstallProgress(ModelInstallState.Installed, 1, null));
                _logger.LogInformation(
                    "运行时包已导入：{RuntimeId} v{Version}（{Kind} / {Rid}）← {Path}（{Elapsed} ms）",
                    manifest.RuntimeId,
                    manifest.Version,
                    manifest.Kind,
                    manifest.Rid,
                    packagePath,
                    watch.ElapsedMilliseconds);

                return RuntimePackageResult.Ok(manifest.RuntimeId, manifest.Version, new FileInfo(packagePath).Length);
            }
            catch (OperationCanceledException)
            {
                TryDeleteDirectory(staging);
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                TryDeleteDirectory(staging);
                _logger.LogError(ex, "导入运行时包失败：{Path}", packagePath);
                return RuntimePackageResult.Fail("Runtime.Error.ImportFailed", ex.Message);
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <summary>包清单格式校验；版本高于当前实现时拒绝，避免误读新格式。</summary>
    internal static bool IsSupportedPackageManifest(
        string? format,
        int formatVersion,
        string? runtimeId,
        string? kind,
        string? version,
        string? rid) =>
        string.Equals(format, PackageFormatName, StringComparison.Ordinal)
        && formatVersion is >= 1 and <= PackageFormatVersion
        && !string.IsNullOrWhiteSpace(runtimeId)
        && !string.IsNullOrWhiteSpace(kind)
        && !string.IsNullOrWhiteSpace(version)
        && !string.IsNullOrWhiteSpace(rid);

    /// <summary>
    /// 运行时不在独立注册表里：从任一引用它的引擎描述中取回共享运行时条目
    /// （同一 runtimeId 的各引擎持有的实例内容一致）。
    /// </summary>
    private (RuntimeComponentDescriptor? Runtime, EngineRuntimePackage? Package) Resolve(
        string runtimeId, string? backend = null)
    {
        if (string.IsNullOrWhiteSpace(runtimeId))
        {
            return (null, null);
        }

        var runtime = _registry.GetEngines()
            .Select(engine => engine.Runtime)
            .FirstOrDefault(item => item is not null && string.Equals(item.Id, runtimeId, StringComparison.Ordinal));
        return (runtime, runtime?.ForRid(_platform.RuntimeIdentifier, backend));
    }

    private string TargetDirectory(string kind, string rid) =>
        Path.Combine(_paths.DataDirectory, "tools", kind, rid);

    /// <summary>清单里出现过的共享运行时（按 runtimeId 去重：多引擎引用同一运行时只装一份）。</summary>
    private IEnumerable<RuntimeComponentDescriptor> EnumerateRuntimes() =>
        _registry.GetEngines()
            .Select(engine => engine.Runtime)
            .Where(runtime => runtime is not null)
            .Select(runtime => runtime!)
            .DistinctBy(runtime => runtime.Id, StringComparer.Ordinal);

    /// <summary>
    /// 随包运行时源目录：<c>{App}/bundled-runtimes/{kind}/{rid}/</c>（只读，随安装包分发）。
    /// 不存在或为空返回 null。
    /// </summary>
    private string? BundledSourceDirectory(string kind, string rid)
    {
        var directory = Path.Combine(_paths.BundledRuntimeDirectory, kind, rid);
        if (!Directory.Exists(directory))
        {
            return null;
        }

        return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Any()
            ? directory
            : null;
    }

    private static async Task CopyDirectoryAsync(string source, string destination, CancellationToken token)
    {
        Directory.CreateDirectory(destination);

        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();

            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            await using var input = new FileStream(
                file, FileMode.Open, FileAccess.Read, FileShare.Read, 131_072, useAsync: true);
            await using var output = new FileStream(
                target, FileMode.Create, FileAccess.Write, FileShare.None, 131_072, useAsync: true);
            await input.CopyToAsync(output, 131_072, token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 确保运行时目录里的可执行文件带执行位（macOS / Linux 必需）。
    /// zip 解压、跨文件系统复制、Windows 侧打的包都可能丢掉 0755，
    /// 表现为 <c>Permission denied</c>；这里按“源模式已有执行位，或名字像可执行文件”补上用户执行位。
    /// Windows 上无操作。
    /// </summary>
    private static void EnsureUnixExecutableModes(string root)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            try
            {
                var mode = File.GetUnixFileMode(path);
                var hasExecute = (mode & (UnixFileMode.UserExecute
                                          | UnixFileMode.GroupExecute
                                          | UnixFileMode.OtherExecute)) != 0;
                if (!hasExecute && !LooksExecutable(path))
                {
                    continue;
                }

                File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 权限位设置失败不影响文件本身，运行时启动时会给出更具体的错误。
            }
        }
    }

    /// <summary>可执行文件特征：llama.cpp 的 <c>llama-*</c> 与脚本文件。</summary>
    private static bool LooksExecutable(string path)
    {
        var name = Path.GetFileName(path);
        return name.StartsWith("llama-", StringComparison.Ordinal)
               || Path.GetExtension(name).Equals(".sh", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 在解压目录内重建 tar 里的符号/硬链接；目标越出解压目录的条目直接丢弃（防路径穿越）。
    /// </summary>
    private static void CreateLinkInside(string root, string linkPath, string? linkTarget)
    {
        if (string.IsNullOrWhiteSpace(linkTarget))
        {
            return;
        }

        var parent = Path.GetDirectoryName(linkPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        try
        {
            var resolved = Path.GetFullPath(
                Path.IsPathRooted(linkTarget) ? linkTarget : Path.Combine(parent ?? root, linkTarget));
            if (!resolved.StartsWith(root, StringComparison.Ordinal))
            {
                return;
            }

            if (Path.Exists(linkPath))
            {
                File.Delete(linkPath);
            }

            File.CreateSymbolicLink(linkPath, linkTarget);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 建不出链接不影响解压本身：EnsureLibrarySonameLinks 会按文件名再补一次 SONAME。
        }
    }

    /// <summary>
    /// Unix 上补齐 <c>libX.so.N</c>（SONAME）链接。
    /// llama.cpp 发行包是「带完整版本号的实体文件 + SONAME 软链接」，而 tar 解压曾跳过软链接、
    /// zip 又根本不保存软链接，于是 <c>libllama.so.0</c> 缺失，动态加载器加载
    /// <c>libllama-server-impl.so</c> 时直接失败，<c>llama-server</c> 启动即退出。
    /// 这里按 <c>libX.so.N.M.K</c> 的文件名推导出 SONAME，已存在的跳过。Windows 上无操作。
    /// </summary>
    /// <returns>新建的链接数量。</returns>
    internal static int EnsureLibrarySonameLinks(string root)
    {
        if (OperatingSystem.IsWindows() || !Directory.Exists(root))
        {
            return 0;
        }

        var created = 0;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (!TryGetSoname(name, out var soname))
            {
                continue;
            }

            var linkPath = Path.Combine(Path.GetDirectoryName(file)!, soname);
            if (Path.Exists(linkPath))
            {
                continue;
            }

            try
            {
                File.CreateSymbolicLink(linkPath, name);
                created++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // 只读目录（例如随包运行时在 squashfs 里）无法补链接，留给启动时的具体报错。
            }
        }

        return created;
    }

    /// <summary>
    /// 从库文件名推导 SONAME：<c>libllama.so.0.8.0</c> → <c>libllama.so.0</c>。
    /// 没有多段版本号（<c>libllama.so.0</c>）或不是 <c>lib*.so.*</c> 时返回 false。
    /// </summary>
    internal static bool TryGetSoname(string fileName, out string soname)
    {
        soname = string.Empty;

        const string Marker = ".so.";
        if (!fileName.StartsWith("lib", StringComparison.Ordinal))
        {
            return false;
        }

        var marker = fileName.IndexOf(Marker, StringComparison.Ordinal);
        if (marker <= 0)
        {
            return false;
        }

        var version = fileName[(marker + Marker.Length)..];
        var dot = version.IndexOf('.');
        if (dot <= 0)
        {
            return false;   // 只有主版本号，文件名本身就是 SONAME
        }

        soname = string.Concat(fileName.AsSpan(0, marker + 3), ".", version.AsSpan(0, dot));
        return true;
    }

    /// <summary>启动时修复已安装运行时的库链接（历史版本解压丢掉的 SONAME 无法靠重装前自动恢复）。</summary>
    private void RepairLibraryLinks(string directory, string runtimeId)
    {
        try
        {
            var created = EnsureLibrarySonameLinks(directory);
            if (created > 0)
            {
                _logger.LogInformation(
                    "已补齐运行时缺失的库链接：{RuntimeId} → {Count} 个（{Directory}）",
                    runtimeId,
                    created,
                    directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "补齐运行时库链接失败：{RuntimeId}（{Directory}）", runtimeId, directory);
        }
    }

    private static void Extract(string packagePath, string format, string destination)
    {
        if (string.Equals(format, "tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            ExtractTarGz(packagePath, destination);
        }
        else
        {
            ZipFile.ExtractToDirectory(packagePath, destination, overwriteFiles: true);
        }

        FlattenSingleRoot(destination);
    }

    /// <summary>
    /// 去掉发行包自带的一层根目录：llama.cpp 官方包都是 <c>llama-bXXXX/{llama-server, *.so}</c>，
    /// 直接解压会让运行时目录多一层，二进制与服务端库彼此分离，启动时报找不到 .so。
    /// 仅在「解压结果恰好只有一个子目录、没有其他文件」时上移，正常布局不受影响。
    /// </summary>
    private static void FlattenSingleRoot(string destination)
    {
        var entries = Directory.EnumerateFileSystemEntries(destination).ToList();
        if (entries.Count != 1 || !Directory.Exists(entries[0]))
        {
            return;
        }

        var root = entries[0];
        foreach (var entry in Directory.EnumerateFileSystemEntries(root).ToList())
        {
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (Directory.Exists(entry))
            {
                Directory.Move(entry, target);
            }
            else
            {
                File.Move(entry, target);
            }
        }

        Directory.Delete(root, recursive: true);
    }

    /// <summary>
    /// tar.gz 解压：阻止路径穿越；符号/硬链接在 Unix 上照原样重建，Windows 上跳过（创建链接需特权）。
    /// </summary>
    private static void ExtractTarGz(string packagePath, string destination)
    {
        var root = Path.GetFullPath(destination);
        using var file = File.OpenRead(packagePath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);

        while (reader.GetNextEntry() is { } entry)
        {
            var target = Path.GetFullPath(Path.Combine(root, entry.Name));
            if (!target.StartsWith(root, StringComparison.Ordinal))
            {
                continue;
            }

            if (entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
            {
                // llama.cpp 的 .so 是「带完整版本号的实体文件 + SONAME 软链接」（libllama.so.0 → libllama.so.0.8.0）。
                // 跳过链接会让 llama-server 一启动就报 “error while loading shared libraries: libllama.so.0”。
                if (!OperatingSystem.IsWindows())
                {
                    CreateLinkInside(root, target, entry.LinkName);
                }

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

    private static string ToRelative(string root, string path) =>
        Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>运行时包清单（<c>glyphix-runtime.json</c>）：rid 决定目标目录，也用于跨平台校验。</summary>
    private sealed record RuntimePackageManifest(
        string Format,
        int FormatVersion,
        string RuntimeId,
        string Kind,
        string Version,
        string Rid,
        DateTimeOffset CreatedAt,
        IReadOnlyList<RuntimePackageFile> Files)
    {
        /// <summary>后端变体（旧版本导出的包没有该字段，导入后不做后端比对）。</summary>
        public string? Backend { get; init; }
    }

    private sealed record RuntimePackageFile(string Path, long Size, string Sha256);
}
