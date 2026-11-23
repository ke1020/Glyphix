using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Core.Manifests;
using Glyphix.Core.Services;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 模型安装（设计文档 §10.3、§13.4）：下载 → 校验 → 解压到 staging → 原子切换 → 清理旧版本。
/// 目录布局：{ModelDirectory}/{engineId}/{modelId}/{version}/ + active.json。
/// 随包模型（Distribution=Bundled）在首次启动时写入安装标记（真实权重随安装包分发）；
/// 用户主动卸载后记录标记，下次启动不再自动复制回来。
/// </summary>
public sealed class ModelInstallService : IModelInstallService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>随包模型卸载标记文件名：放在模型目录的 <c>.state</c> 下，随模型目录一起迁移。</summary>
    private const string UninstallMarkerFileName = "uninstalled-bundled.json";

    private readonly IEngineRegistry _registry;
    private readonly IDownloadService _downloads;
    private readonly IAppPaths _paths;
    private readonly IPlatformService _platform;
    private readonly ILogger<ModelInstallService> _logger;
    private readonly BundledUninstallMarkers _uninstalled;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ModelInstallService(
        IEngineRegistry registry,
        IDownloadService downloads,
        IAppPaths paths,
        IPlatformService platform,
        ILogger<ModelInstallService> logger)
    {
        _registry = registry;
        _downloads = downloads;
        _paths = paths;
        _platform = platform;
        _logger = logger;
        _uninstalled = new BundledUninstallMarkers(
            Path.Combine(paths.ModelDirectory, ".state", UninstallMarkerFileName),
            logger);
    }

    public async Task<ModelInstallState> GetStateAsync(string modelId, CancellationToken token)
    {
        var (engine, model) = Find(modelId);
        if (engine is null || model is null)
        {
            return ModelInstallState.NotInstalled;
        }

        var root = ModelRoot(engine.Id, model.ModelId);
        var active = await ReadActiveAsync(root, token).ConfigureAwait(false);
        if (active?.Version is { Length: > 0 } installedVersion)
        {
            return VersionComparer.IsNewer(model.Version, installedVersion)
                ? ModelInstallState.UpdateAvailable
                : ModelInstallState.Installed;
        }

        // 手工 sideload（把模型文件直接放到目录里）没有 active.json，
        // 此时文件已存在就应视为可用，避免“能识别但界面显示未安装”的矛盾。
        if (HasModelFiles(root))
        {
            return ModelInstallState.Installed;
        }

        // 随包模型（model.Bundled / 引擎级 Bundled）没有下载地址也不算“平台不支持”：
        // 卸载后仍可通过随包目录重新安装。
        return model.Files.Count == 0
               && model.DownloadUrls.Count == 0
               && engine.Distribution != EngineDistribution.Bundled
               && !model.Bundled
            ? ModelInstallState.Unsupported
            : ModelInstallState.NotInstalled;
    }

    private static bool HasModelFiles(string root) =>
        Directory.Exists(root) &&
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any();

    public async Task InstallAsync(
        string modelId,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var (engine, model) = Find(modelId);
            if (engine is null || model is null)
            {
                throw new ModelInstallException("Install.Error.ModelNotFound", detail: modelId);
            }

            _logger.LogDebug(
                "开始安装模型：{ModelId} v{Version}（引擎 {EngineId}，{FileCount} 个文件，{Bytes} 字节，RID {Rid}）",
                model.ModelId,
                model.Version,
                engine.Id,
                model.Files.Count,
                model.PackageSize,
                _platform.RuntimeIdentifier);

            // 随包模型：权重在安装包里，直接复制到模型目录，不走下载。
            // 判定以「应用目录里确实有这一版权重」为准，不依赖清单的 bundled 声明——
            // 打包脚本可以按需只挑几个模型随包，清单不必为每次出包改写。
            if (BundledSourceDirectory(engine.Id, model) is { } bundledSource)
            {
                await InstallBundledAsync(engine, model, bundledSource, progress, token).ConfigureAwait(false);
                return;
            }

            if (model.Files.Count == 0 && model.DownloadUrls.Count == 0)
            {
                if (engine.Distribution == EngineDistribution.Bundled)
                {
                    await MarkBundledAsync(engine, model, token).ConfigureAwait(false);
                    progress?.Report(new ModelInstallProgress(ModelInstallState.Installed, 1, null));
                    return;
                }

                throw new ModelInstallException("Install.Error.PackageMissing", detail: model.ModelId);
            }

            var root = ModelRoot(engine.Id, model.ModelId);
            var staging = Path.Combine(_paths.StagingDirectory, model.ModelId, model.Version);

            // 清单声明 files 时按文件逐个下载（det/rec/字典），否则回落到整包 zip 流程。
            if (model.Files.Count > 0)
            {
                await InstallFilesAsync(engine, model, root, staging, progress, token).ConfigureAwait(false);
                return;
            }

            var packagePath = Path.Combine(
                _paths.DownloadDirectory,
                FileNameSanitizer.Sanitize($"{model.ModelId}-{model.Version}.zip", FileNamePlatformOf(_platform.Kind)));

            try
            {
                progress?.Report(new ModelInstallProgress(ModelInstallState.Downloading, 0, null));

                var downloadProgress = new Progress<DownloadProgress>(value =>
                    progress?.Report(new ModelInstallProgress(ModelInstallState.Downloading, value.Progress, null)));

                var attempt = await MultiUrlDownloader.DownloadAsync(
                    _downloads,
                    model.DownloadUrls,
                    packagePath,
                    string.IsNullOrWhiteSpace(model.Sha256) ? null : model.Sha256,
                    downloadProgress,
                    token,
                    _platform.RuntimeIdentifier,
                    (url, result) => _logger.LogWarning(
                        "下载地址失败，尝试下一个：{Url}（{ModelId}，{Error}）",
                        url,
                        model.ModelId,
                        result.ErrorMessageKey)).ConfigureAwait(false);

                var downloaded = attempt.Result;
                if (!downloaded.Success)
                {
                    throw new ModelInstallException(downloaded.ErrorMessageKey ?? "Install.Error.DownloadFailed");
                }

                if (attempt.SuccessfulUrl is { } usedUrl
                    && !string.Equals(usedUrl, model.DownloadUrls[0], StringComparison.Ordinal))
                {
                    _logger.LogInformation("已切换到备用下载地址：{Url}（{ModelId}）", usedUrl, model.ModelId);
                }

                progress?.Report(new ModelInstallProgress(ModelInstallState.Verifying, 0.85, null));

                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, recursive: true);
                }

                Directory.CreateDirectory(staging);
                ZipFile.ExtractToDirectory(packagePath, staging, overwriteFiles: true);

                var metadata = new InstallMetadata(
                    model.ModelId, engine.Id, model.Version, downloaded.Sha256 ?? model.Sha256, false, DateTimeOffset.UtcNow);
                await File.WriteAllTextAsync(
                    Path.Combine(staging, "install.json"),
                    JsonSerializer.Serialize(metadata, JsonOptions),
                    new UTF8Encoding(false),
                    token).ConfigureAwait(false);

                progress?.Report(new ModelInstallProgress(ModelInstallState.Installing, 0.92, null));

                var versionDirectory = Path.Combine(root, model.Version);
                if (Directory.Exists(versionDirectory))
                {
                    Directory.Delete(versionDirectory, recursive: true);
                }

                Directory.CreateDirectory(root);
                Directory.Move(staging, versionDirectory);

                await WriteActiveAsync(root, model.Version, token).ConfigureAwait(false);
                CleanupOldVersions(root, model.Version);

                TryDelete(packagePath);
                progress?.Report(new ModelInstallProgress(ModelInstallState.Installed, 1, null));
                _logger.LogInformation("模型安装完成：{ModelId} v{Version}", model.ModelId, model.Version);
            }
            catch (OperationCanceledException)
            {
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
                _logger.LogError(ex, "模型安装失败：{ModelId}", model.ModelId);
                throw new ModelInstallException("Install.Error.ExtractFailed", detail: ex.Message);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 按清单声明的 files 逐文件安装：下载到下载目录（保留 .part 以支持断点续传）→
    /// 校验 SHA-256 → 转换（Paddle 字典）→ 复制到 staging → 原子切换。
    /// </summary>
    private async Task InstallFilesAsync(
        EngineDescriptor engine,
        ModelDescriptor model,
        string root,
        string staging,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token)
    {
        var cacheRoot = Path.Combine(
            _paths.DownloadDirectory,
            FileNameSanitizer.Sanitize($"{model.ModelId}-{model.Version}", FileNamePlatformOf(_platform.Kind)));

        var installed = new List<InstalledFile>(model.Files.Count);
        var totalBytes = model.Files.Sum(static file => Math.Max(file.Size, 0));
        var completedBytes = 0d;
        var filesWatch = Stopwatch.StartNew();

        try
        {
            progress?.Report(new ModelInstallProgress(ModelInstallState.Downloading, 0, null));
            Directory.CreateDirectory(cacheRoot);

            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }

            Directory.CreateDirectory(staging);

            for (var index = 0; index < model.Files.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var file = model.Files[index];
                var fileWatch = Stopwatch.StartNew();

                var localPath = Path.Combine(cacheRoot, file.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);

                var start = completedBytes;
                var fileBytes = Math.Max(file.Size, 0);
                var lastReported = -1d;

                // 每个文件按 90% 下载 + 10% 落盘分配进度区间，文件切换时进度条不会长时间不动。
                const double downloadShare = 0.9;

                void Report(double within, double fallback)
                {
                    var fraction = totalBytes > 0
                        ? Math.Clamp((start + within) / totalBytes, 0, 1)
                        : Math.Clamp(fallback, 0, 1);

                    // 下载层每 80KB 回调一次，直接转发会把 UI 线程淹没（进度条卡住后跳变）。
                    if (fraction < 1 && Math.Abs(fraction - lastReported) < 0.005)
                    {
                        return;
                    }

                    lastReported = fraction;
                    progress?.Report(new ModelInstallProgress(ModelInstallState.Downloading, fraction, null));
                }

                var fileProgress = new SyncProgress<DownloadProgress>(value =>
                {
                    // 服务端不返回 Content-Length 时 DownloadService 的 Progress 恒为 0，
                    // 用清单声明的大小按已收字节兜底，避免进度条一直停在 0%。
                    var received = value.Progress > 0
                        ? value.Progress * fileBytes
                        : fileBytes > 0
                            ? Math.Min(value.BytesReceived, fileBytes)
                            : 0;

                    Report(received * downloadShare, value.Progress);
                });

                var attempt = await MultiUrlDownloader.DownloadAsync(
                    _downloads,
                    file.Urls,
                    localPath,
                    file.Sha256,
                    fileProgress,
                    token,
                    onAttemptFailed: (url, result) => _logger.LogWarning(
                        "下载地址失败，尝试下一个：{Url}（{File}，{Error}）",
                        url,
                        file.Path,
                        result.ErrorMessageKey)).ConfigureAwait(false);

                var downloaded = attempt.Result;
                if (!downloaded.Success)
                {
                    throw new ModelInstallException(
                        downloaded.ErrorMessageKey ?? "Install.Error.DownloadFailed",
                        detail: file.Path);
                }

                _logger.LogDebug(
                    "文件下载完成：{File}（{Bytes} 字节，sha256 {Sha}，耗时 {Elapsed} ms）",
                    file.Path,
                    downloaded.BytesWritten,
                    downloaded.Sha256 ?? "未声明",
                    fileWatch.ElapsedMilliseconds);

                Report(fileBytes * downloadShare, downloadShare);

                var targetPath = Path.Combine(staging, file.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                var copyWatch = Stopwatch.StartNew();

                if (file.IsPaddleCharset)
                {
                    // inference.yml 内联 character_dict，转成每行一个 token 的字典。
                    var yaml = await File.ReadAllTextAsync(localPath, Encoding.UTF8, token).ConfigureAwait(false);
                    if (!PaddleCharsetExtractor.TryExtract(yaml, out var charset))
                    {
                        throw new ModelInstallException("Install.Error.ExtractFailed", detail: file.Path);
                    }

                    await File.WriteAllTextAsync(
                        targetPath,
                        PaddleCharsetExtractor.ToKeysFile(charset),
                        new UTF8Encoding(false),
                        token).ConfigureAwait(false);
                }
                else
                {
                    // 同步 File.Copy 会阻塞调用线程（安装通常仍在 UI 线程），大模型会卡住进度条。
                    await CopyFileAsync(
                        localPath,
                        targetPath,
                        copied => Report(
                            fileBytes * downloadShare + copied * (1 - downloadShare),
                            fileBytes > 0 ? (double)copied / fileBytes : 0),
                        token).ConfigureAwait(false);
                }

                _logger.LogDebug(
                    "文件落盘：{File}（复制耗时 {Elapsed} ms）",
                    file.Path,
                    copyWatch.ElapsedMilliseconds);

                installed.Add(new InstalledFile(file.Path, downloaded.Sha256 ?? string.Empty, new FileInfo(targetPath).Length));
                completedBytes += fileBytes;
                Report(fileBytes, 1);
            }

            progress?.Report(new ModelInstallProgress(ModelInstallState.Verifying, 0.85, null));

            var metadata = new InstallMetadata(
                model.ModelId, engine.Id, model.Version, string.Empty, false, DateTimeOffset.UtcNow)
            {
                Files = installed
            };

            await File.WriteAllTextAsync(
                Path.Combine(staging, "install.json"),
                JsonSerializer.Serialize(metadata, JsonOptions),
                new UTF8Encoding(false),
                token).ConfigureAwait(false);

            progress?.Report(new ModelInstallProgress(ModelInstallState.Installing, 0.92, null));

            var versionDirectory = Path.Combine(root, model.Version);
            if (Directory.Exists(versionDirectory))
            {
                Directory.Delete(versionDirectory, recursive: true);
            }

            Directory.CreateDirectory(root);
            Directory.Move(staging, versionDirectory);

            await WriteActiveAsync(root, model.Version, token).ConfigureAwait(false);
            CleanupOldVersions(root, model.Version);

            TryDeleteDirectory(cacheRoot);
            progress?.Report(new ModelInstallProgress(ModelInstallState.Installed, 1, null));
            _logger.LogInformation(
                "模型安装完成（按文件）：{ModelId} v{Version}，{Count} 个文件",
                model.ModelId,
                model.Version,
                installed.Count);
            _logger.LogDebug(
                "模型安装总耗时：{Elapsed} ms（{Bytes} 字节，目标 {Directory}）",
                filesWatch.ElapsedMilliseconds,
                totalBytes,
                versionDirectory);
        }
        catch (OperationCanceledException)
        {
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
            _logger.LogError(ex, "模型安装失败：{ModelId}", model.ModelId);
            throw new ModelInstallException("Install.Error.ExtractFailed", detail: ex.Message);
        }
    }

    public Task UpdateAsync(string modelId, IProgress<ModelInstallProgress>? progress, CancellationToken token) =>
        InstallAsync(modelId, progress, token);

    public async Task UninstallAsync(string modelId, CancellationToken token)
    {
        var (engine, model) = Find(modelId);
        if (engine is null || model is null)
        {
            return;
        }

        var root = ModelRoot(engine.Id, model.ModelId);
        try
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }

            _logger.LogInformation("模型已卸载：{ModelId}", model.ModelId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "卸载模型失败：{ModelId}", model.ModelId);
            throw new ModelInstallException("Install.Error.UninstallFailed", detail: ex.Message);
        }

        // 随包模型：记下“用户主动卸载”，启动时的自动复制不再把它装回来。
        // 标记写盘不跟随取消：文件已经删掉，标记丢了反而会在下次启动被装回来。
        if (model.Bundled
            || engine.Distribution == EngineDistribution.Bundled
            || BundledSourceDirectory(engine.Id, model) is not null)
        {
            await _uninstalled.MarkAsync(model.ModelId, model.Version, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    public async Task EnsureBundledModelsAsync(CancellationToken token)
    {
        foreach (var engine in _registry.GetEngines())
        {
            foreach (var model in engine.Models)
            {
                var bundledSource = BundledSourceDirectory(engine.Id, model);

                // 用户主动卸载过的随包模型不再自动复制；随包版本更新后标记失效，仍会自动就位。
                if (await _uninstalled.IsMarkedAsync(model.ModelId, model.Version, token).ConfigureAwait(false))
                {
                    _logger.LogDebug(
                        "跳过用户已卸载的随包模型：{ModelId} v{Version}", model.ModelId, model.Version);
                    continue;
                }

                // 应用目录里有这一版权重就是随包模型——不看清单 bundled 标记，
                // 这样打包脚本挑哪几个模型都行，清单不用跟着改。
                if (bundledSource is not null)
                {
                    try
                    {
                        await InstallBundledAsync(engine, model, bundledSource, progress: null, token)
                            .ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModelInstallException)
                    {
                        // 复制失败不阻断启动：界面上仍是「未安装」，用户可点安装重试。
                        _logger.LogError(
                            ex, "随包模型就位失败：{ModelId}（源 {Source}）", model.ModelId, bundledSource);
                    }

                    continue;
                }

                // 清单声明随包、安装包里却没有权重：多半是打包时漏了 bundled-models 目录。
                if (model.Bundled)
                {
                    _logger.LogWarning(
                        "随包模型缺少权重：{EngineId}/{ModelId}/{Version}（应在 {Root}）",
                        engine.Id,
                        model.ModelId,
                        model.Version,
                        _paths.BundledModelDirectory);
                    continue;
                }

                // 兼容旧清单：引擎级 Bundled 但没有随包权重，只写安装标记。
                if (engine.Distribution != EngineDistribution.Bundled)
                {
                    continue;
                }

                var root = ModelRoot(engine.Id, model.ModelId);
                if (await ReadActiveAsync(root, token).ConfigureAwait(false) is not null)
                {
                    continue;
                }

                await MarkBundledAsync(engine, model, token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 把随包权重复制到模型目录：先写 staging 再整体移动，避免半复制留下坏目录。
    /// 复制是流式的，几十/上百 MB 也不会卡住 UI 线程。
    /// </summary>
    private async Task InstallBundledAsync(
        EngineDescriptor engine,
        ModelDescriptor model,
        string source,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token)
    {
        if (await IsInstalledAsync(engine.Id, model, token).ConfigureAwait(false))
        {
            return;
        }

        progress?.Report(new ModelInstallProgress(ModelInstallState.Installing, 0, null));

        var root = ModelRoot(engine.Id, model.ModelId);
        var staging = Path.Combine(_paths.StagingDirectory, model.ModelId, model.Version);

        try
        {
            TryDeleteDirectory(staging);
            Directory.CreateDirectory(staging);

            var files = Directory
                .EnumerateFiles(source, "*", SearchOption.AllDirectories)
                .OrderBy(static path => path, StringComparer.Ordinal)
                .ToList();
            var totalBytes = files.Sum(static file => new FileInfo(file).Length);
            long copiedBytes = 0;

            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                var target = Path.Combine(staging, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                var before = copiedBytes;
                await CopyFileAsync(file, target, bytes =>
                {
                    var done = before + bytes;
                    progress?.Report(new ModelInstallProgress(
                        ModelInstallState.Installing,
                        totalBytes == 0 ? 1 : (double)done / totalBytes,
                        null));
                }, token).ConfigureAwait(false);

                copiedBytes = before + new FileInfo(file).Length;
            }

            var versionDirectory = Path.Combine(root, model.Version);
            TryDeleteDirectory(versionDirectory);
            Directory.CreateDirectory(root);
            Directory.Move(staging, versionDirectory);

            await WriteInstallMetadataAsync(versionDirectory, engine.Id, model, token).ConfigureAwait(false);
            await WriteActiveAsync(root, model.Version, token).ConfigureAwait(false);
            CleanupOldVersions(root, model.Version);
            await _uninstalled.ClearAsync(model.ModelId, CancellationToken.None).ConfigureAwait(false);

            progress?.Report(new ModelInstallProgress(ModelInstallState.Installed, 1, null));
            _logger.LogInformation(
                "随包模型已复制就位：{ModelId} v{Version}（{Count} 个文件，{Bytes} 字节）",
                model.ModelId,
                model.Version,
                files.Count,
                totalBytes);
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(staging);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteDirectory(staging);
            _logger.LogError(ex, "随包模型复制失败：{ModelId}", model.ModelId);
            throw new ModelInstallException("Install.Error.CopyBundledFailed", detail: ex.Message);
        }
    }

    /// <summary>随包权重目录：<c>{App}/bundled-models/{engineId}/{modelId}/{version}/</c>；不存在或为空返回 null。</summary>
    private string? BundledSourceDirectory(string engineId, ModelDescriptor model)
    {
        var directory = Path.Combine(
            _paths.BundledModelDirectory, engineId, model.ModelId, model.Version);
        if (!Directory.Exists(directory))
        {
            return null;
        }

        return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Any()
            ? directory
            : null;
    }

    private async Task<bool> IsInstalledAsync(string engineId, ModelDescriptor model, CancellationToken token)
    {
        var root = ModelRoot(engineId, model.ModelId);
        var active = await ReadActiveAsync(root, token).ConfigureAwait(false);
        if (active?.Version is not { Length: > 0 } version)
        {
            return false;
        }

        return !VersionComparer.IsNewer(model.Version, version)
               && HasModelFiles(Path.Combine(root, version));
    }

    private async Task WriteInstallMetadataAsync(
        string versionDirectory,
        string engineId,
        ModelDescriptor model,
        CancellationToken token)
    {
        var metadata = new InstallMetadata(
            model.ModelId, engineId, model.Version, model.Sha256, true, DateTimeOffset.UtcNow);
        await File.WriteAllTextAsync(
            Path.Combine(versionDirectory, "install.json"),
            JsonSerializer.Serialize(metadata, JsonOptions),
            new UTF8Encoding(false),
            token).ConfigureAwait(false);
    }

    private async Task MarkBundledAsync(EngineDescriptor engine, ModelDescriptor model, CancellationToken token)
    {
        var root = ModelRoot(engine.Id, model.ModelId);
        var versionDirectory = Path.Combine(root, model.Version);
        Directory.CreateDirectory(versionDirectory);

        await WriteInstallMetadataAsync(versionDirectory, engine.Id, model, token).ConfigureAwait(false);
        await WriteActiveAsync(root, model.Version, token).ConfigureAwait(false);
        await _uninstalled.ClearAsync(model.ModelId, CancellationToken.None).ConfigureAwait(false);
        _logger.LogInformation("随包模型标记为已安装：{ModelId} v{Version}", model.ModelId, model.Version);
    }

    private static async Task<ActiveModel?> ReadActiveAsync(string root, CancellationToken token)
    {
        var path = Path.Combine(root, "active.json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var text = await File.ReadAllTextAsync(path, Encoding.UTF8, token).ConfigureAwait(false);
            return JsonSerializer.Deserialize<ActiveModel>(text, JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    private static Task WriteActiveAsync(string root, string version, CancellationToken token)
    {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "active.json");
        var payload = new ActiveModel(version, DateTimeOffset.UtcNow);
        return File.WriteAllTextAsync(
            path,
            JsonSerializer.Serialize(payload, JsonOptions),
            new UTF8Encoding(false),
            token);
    }

    private void CleanupOldVersions(string root, string keepVersion)
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                if (!string.Equals(Path.GetFileName(directory), keepVersion, StringComparison.Ordinal))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 旧版本清理失败不影响新版本可用（规范 §14）。
            _logger.LogWarning(ex, "清理旧模型版本失败：{Root}", root);
        }
    }

    private (EngineDescriptor? Engine, ModelDescriptor? Model) Find(string modelId)
    {
        foreach (var engine in _registry.GetEngines())
        {
            var model = engine.Models.FirstOrDefault(
                item => string.Equals(item.ModelId, modelId, StringComparison.Ordinal));
            if (model is not null)
            {
                return (engine, model);
            }
        }

        return (null, null);
    }

    private string ModelRoot(string engineId, string modelId) =>
        Path.Combine(_paths.ModelDirectory, engineId, modelId);

    private static FileNamePlatform FileNamePlatformOf(PlatformKind kind) => kind switch
    {
        PlatformKind.Windows => FileNamePlatform.Windows,
        PlatformKind.MacOS => FileNamePlatform.MacOS,
        _ => FileNamePlatform.Linux
    };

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
            // 忽略：下次安装会覆盖。
        }
    }

    /// <summary>流式异步复制，避免大模型安装时阻塞 UI 线程；逐块回调已复制字节数以驱动进度。</summary>
    private static async Task CopyFileAsync(
        string source,
        string destination,
        Action<long>? onProgress,
        CancellationToken token)
    {
        const int bufferSize = 81920;

        await using var input = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, useAsync: true);
        await using var output = new FileStream(
            destination, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize, useAsync: true);

        var buffer = new byte[bufferSize];
        long copied = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            copied += read;
            onProgress?.Invoke(copied);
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
            // 忽略：staging 由后续安装清理。
        }
    }

    /// <summary>
    /// 同步转发的进度实现：下载线程直接调用，不再经过 <see cref="Progress{T}"/> 的同步上下文投递，
    /// 避免“下载线程 → UI → 再投递”的双重排队把 UI 卡住。
    /// </summary>
    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed record ActiveModel(string Version, DateTimeOffset InstalledAt);

    private sealed record InstallMetadata(
        string ModelId,
        string EngineId,
        string Version,
        string Sha256,
        bool Bundled,
        DateTimeOffset InstalledAt)
    {
        /// <summary>按文件安装时记录每个文件的哈希与落盘大小；整包安装为 null。</summary>
        public IReadOnlyList<InstalledFile>? Files { get; init; }
    }

    private sealed record InstalledFile(string Path, string Sha256, long Size);
}
