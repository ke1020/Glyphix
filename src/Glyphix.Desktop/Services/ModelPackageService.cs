using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Glyphix.Platform;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 模型包导出/导入：把已安装模型打成单文件 zip 供离线分发，或从 zip 还原到本机模型目录。
/// </summary>
/// <remarks>
/// 包结构：
/// <code>
/// glyphix-model.json          // 清单：engineId / modelId / version / files[path,size,sha256]
/// payload/...                 // 版本目录内容，相对路径原样保留
/// </code>
/// 导入与在线安装共用“staging → 校验 → 原子切换 → 写 active.json”的路径，
/// 差别是文件来源为包内 payload，且不写下载缓存。
/// </remarks>
public sealed class ModelPackageService : IModelPackageService
{
    internal const string ManifestFileName = "glyphix-model.json";
    internal const string PayloadPrefix = "payload/";
    internal const string FormatName = "glyphix-model-package";
    internal const int FormatVersion = 1;

    /// <summary>超过该大小的单文件不再压缩：gguf 已压缩过，压缩只浪费时间。</summary>
    private const long CompressionSkipThreshold = 64L * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly IEngineRegistry _registry;
    private readonly IAppPaths _paths;
    private readonly ILogger<ModelPackageService> _logger;

    public ModelPackageService(
        IEngineRegistry registry,
        IAppPaths paths,
        ILogger<ModelPackageService> logger)
    {
        _registry = registry;
        _paths = paths;
        _logger = logger;
    }

    public async Task<ModelPackageResult> ExportAsync(
        string modelId,
        string destinationPath,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var (engine, model) = Find(modelId);
        if (engine is null || model is null)
        {
            return ModelPackageResult.Fail("Package.Error.UnknownModel", modelId);
        }

        var root = ModelRoot(engine.Id, model.ModelId);
        var installed = ResolveInstalled(root, model.Version);
        if (installed is null)
        {
            return ModelPackageResult.Fail("Package.Error.NotInstalled", modelId);
        }

        var (sourceDirectory, version) = installed.Value;
        var tempPath = destinationPath + ".tmp";

        try
        {
            progress?.Report(new ModelInstallProgress(ModelInstallState.Verifying, 0, null));

            var files = new List<PackageFile>();
            var entries = Directory
                .EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories)
                .Select(path => (FullPath: path, Relative: ToRelative(sourceDirectory, path)))
                // install.json 是本机的安装记录（随包标记、来源、安装时间），属于本机状态而不是模型内容。
                // 跟着分发会把导出方的「随包」标记带过去，卸载语义随之改变；导入端会重新生成。
                .Where(item => !string.Equals(item.Relative, ModelInstallMetadata.FileName, StringComparison.Ordinal))
                .OrderBy(item => item.Relative, StringComparer.Ordinal)
                .ToArray();

            var totalBytes = entries.Sum(item => ContentLength(item.FullPath));
            var exportWatch = Stopwatch.StartNew();

            _logger.LogDebug(
                "开始导出模型包：{ModelId} v{Version}（{Count} 个文件，{Bytes} 字节，来源 {Directory}）",
                model.ModelId,
                version,
                entries.Length,
                totalBytes,
                sourceDirectory);

            // 扫描 + 哈希：0 → 30%
            long scanned = 0;
            foreach (var (fullPath, relative) in entries)
            {
                token.ThrowIfCancellationRequested();
                var size = ContentLength(fullPath);
                var sha256 = await ComputeSha256Async(fullPath, token).ConfigureAwait(false);
                files.Add(new PackageFile(relative, size, sha256));

                scanned += size;
                if (totalBytes > 0)
                {
                    progress?.Report(new ModelInstallProgress(
                        ModelInstallState.Verifying, 0.3 * scanned / totalBytes, null));
                }
            }

            _logger.LogDebug("导出哈希完成：{Elapsed} ms", exportWatch.ElapsedMilliseconds);

            var manifest = new PackageManifest(
                FormatName,
                FormatVersion,
                engine.Id,
                model.ModelId,
                version,
                DateTimeOffset.UtcNow,
                files,
                model.License,
                model.LicenseUrl);

            var directory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            TryDelete(tempPath);

            long written = 0;
            using (var archive = await ZipFile.OpenAsync(tempPath, ZipArchiveMode.Create, token).ConfigureAwait(false))
            {
                var manifestEntry = archive.CreateEntry(ManifestFileName, CompressionLevel.Optimal);
                await using (var stream = await manifestEntry.OpenAsync(token).ConfigureAwait(false))
                {
                    await JsonSerializer.SerializeAsync(stream, manifest, JsonOptions, token).ConfigureAwait(false);
                }

                foreach (var (fullPath, relative) in entries)
                {
                    token.ThrowIfCancellationRequested();
                    var size = ContentLength(fullPath);
                    var level = size >= CompressionSkipThreshold
                        ? CompressionLevel.NoCompression
                        : CompressionLevel.Fastest;

                    var entry = archive.CreateEntry(PayloadPrefix + relative, level);
                    await using var source = new FileStream(
                        fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                        bufferSize: 262_144, useAsync: true);
                    await using var target = await entry.OpenAsync(token).ConfigureAwait(false);

                    var buffer = new byte[262_144];
                    int read;
                    while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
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
            _logger.LogInformation("模型包已导出：{ModelId} v{Version} → {Path}", model.ModelId, version, destinationPath);
            _logger.LogDebug(
                "导出完成：{Bytes} 字节，总耗时 {Elapsed} ms",
                new FileInfo(destinationPath).Length,
                exportWatch.ElapsedMilliseconds);
            return ModelPackageResult.Ok(model.ModelId, version, new FileInfo(destinationPath).Length);
        }
        catch (OperationCanceledException)
        {
            TryDelete(tempPath);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            TryDelete(tempPath);
            _logger.LogError(ex, "导出模型包失败：{ModelId}", modelId);
            return ModelPackageResult.Fail("Package.Error.WriteFailed", ex.Message);
        }
    }

    public async Task<ModelPackageResult> ImportAsync(
        string packagePath,
        IProgress<ModelInstallProgress>? progress,
        CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);

        if (!File.Exists(packagePath))
        {
            return ModelPackageResult.Fail("Package.Error.PackageMissing", packagePath);
        }

        PackageManifest? manifest;
        ZipArchive archive;
        try
        {
            archive = await ZipFile.OpenAsync(packagePath, ZipArchiveMode.Read, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "打开模型包失败：{Path}", packagePath);
            return ModelPackageResult.Fail("Package.Error.InvalidFormat", ex.Message);
        }

        using (archive)
        {
            var manifestEntry = archive.GetEntry(ManifestFileName);
            if (manifestEntry is null)
            {
                return ModelPackageResult.Fail("Package.Error.InvalidFormat", ManifestFileName);
            }

            try
            {
                await using var stream = await manifestEntry.OpenAsync(token).ConfigureAwait(false);
                manifest = await JsonSerializer
                    .DeserializeAsync<PackageManifest>(stream, JsonOptions, token)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
            {
                _logger.LogError(ex, "解析模型包清单失败：{Path}", packagePath);
                return ModelPackageResult.Fail("Package.Error.InvalidFormat", ex.Message);
            }

            if (manifest is null || !IsSupportedManifest(manifest.Format, manifest.FormatVersion, manifest.EngineId, manifest.ModelId, manifest.Version))
            {
                return ModelPackageResult.Fail("Package.Error.InvalidFormat", ManifestFileName);
            }

            var (engine, model) = Find(manifest.ModelId);
            if (engine is null || model is null)
            {
                return ModelPackageResult.Fail("Package.Error.UnknownModel", manifest.ModelId);
            }

            var root = ModelRoot(engine.Id, model.ModelId);
            var staging = Path.Combine(_paths.StagingDirectory, model.ModelId, manifest.Version);

            var importWatch = Stopwatch.StartNew();
            _logger.LogDebug(
                "开始导入模型包：{ModelId} v{Version}（{Count} 个文件，创建于 {CreatedAt}，包 {Bytes} 字节）",
                manifest.ModelId,
                manifest.Version,
                manifest.Files.Count,
                manifest.CreatedAt,
                new FileInfo(packagePath).Length);

            try
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, recursive: true);
                }

                Directory.CreateDirectory(staging);
                progress?.Report(new ModelInstallProgress(ModelInstallState.Installing, 0, null));

                // 解压 payload：0 → 70%
                var payloadEntries = archive.Entries
                    .Where(entry => entry.FullName.StartsWith(PayloadPrefix, StringComparison.Ordinal)
                                    && entry.FullName.Length > PayloadPrefix.Length
                                    && !entry.FullName.EndsWith('/'))
                    .ToArray();
                var totalBytes = payloadEntries.Sum(entry => entry.Length);
                long extracted = 0;

                foreach (var entry in payloadEntries)
                {
                    token.ThrowIfCancellationRequested();
                    var relative = entry.FullName[PayloadPrefix.Length..];
                    var target = ResolveInside(staging, relative);
                    if (target is null)
                    {
                        // 防路径穿越：包内出现越界路径直接判为非法包。
                        TryDeleteDirectory(staging);
                        return ModelPackageResult.Fail("Package.Error.InvalidFormat", entry.FullName);
                    }

                    var targetDirectory = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(targetDirectory))
                    {
                        Directory.CreateDirectory(targetDirectory);
                    }

                    await using var source = await entry.OpenAsync(token).ConfigureAwait(false);
                    await using var destination = new FileStream(
                        target, FileMode.Create, FileAccess.Write, FileShare.None,
                        bufferSize: 262_144, useAsync: true);
                    await source.CopyToAsync(destination, 262_144, token).ConfigureAwait(false);

                    extracted += entry.Length;
                    if (totalBytes > 0)
                    {
                        progress?.Report(new ModelInstallProgress(
                            ModelInstallState.Installing, 0.7 * extracted / totalBytes, null));
                    }
                }

                _logger.LogDebug(
                    "解压完成：{Bytes} 字节，耗时 {Elapsed} ms",
                    extracted,
                    importWatch.ElapsedMilliseconds);

                // 校验包内清单：文件必须齐全、大小与 sha256 一致（70% → 95%）
                progress?.Report(new ModelInstallProgress(ModelInstallState.Verifying, 0.7, null));
                var verifyWatch = Stopwatch.StartNew();
                var verified = 0;
                foreach (var file in manifest.Files)
                {
                    token.ThrowIfCancellationRequested();
                    var target = ResolveInside(staging, file.Path);
                    if (target is null || !File.Exists(target))
                    {
                        TryDeleteDirectory(staging);
                        return ModelPackageResult.Fail("Package.Error.Corrupt", file.Path);
                    }

                    var info = new FileInfo(target);
                    if (file.Size > 0 && info.Length != file.Size)
                    {
                        // 旧包会把符号链接的长度（链接文本字节数）当成文件大小记进清单，
                        // 内容其实是目标文件。这里不据此判死：下面按 sha256 复核，
                        // 哈希一致即证明内容完整，只有哈希缺失或不符才算损坏。
                        _logger.LogDebug(
                            "包内条目大小与清单不符，改用哈希复核：{Path}（实际 {Actual}，清单 {Expected}）",
                            file.Path,
                            info.Length,
                            file.Size);

                        if (string.IsNullOrWhiteSpace(file.Sha256))
                        {
                            TryDeleteDirectory(staging);
                            return ModelPackageResult.Fail("Package.Error.Corrupt", file.Path);
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(file.Sha256))
                    {
                        var actual = await ComputeSha256Async(target, token).ConfigureAwait(false);
                        if (!string.Equals(actual, file.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            TryDeleteDirectory(staging);
                            return ModelPackageResult.Fail("Package.Error.Corrupt", file.Path);
                        }
                    }

                    verified++;
                    progress?.Report(new ModelInstallProgress(
                        ModelInstallState.Verifying, 0.7 + 0.25 * verified / Math.Max(manifest.Files.Count, 1), null));
                }

                _logger.LogDebug(
                    "校验完成：{Count} 个文件，耗时 {Elapsed} ms",
                    manifest.Files.Count,
                    verifyWatch.ElapsedMilliseconds);

                progress?.Report(new ModelInstallProgress(ModelInstallState.Installing, 0.95, null));

                // 与运行时包同构：安装元数据不进包，导入时按本次导入的事实重新生成（不属于随包，
                // 也没有整包哈希——按文件安装同样用空串）。旧包若带着导出方的 install.json，这里覆盖掉。
                await File.WriteAllTextAsync(
                    Path.Combine(staging, ModelInstallMetadata.FileName),
                    JsonSerializer.Serialize(
                        new ModelInstallMetadata(
                            manifest.ModelId,
                            manifest.EngineId,
                            manifest.Version,
                            string.Empty,
                            DateTimeOffset.UtcNow),
                        JsonOptions),
                    new UTF8Encoding(false),
                    token).ConfigureAwait(false);

                var versionDirectory = Path.Combine(root, manifest.Version);
                if (Directory.Exists(versionDirectory))
                {
                    Directory.Delete(versionDirectory, recursive: true);
                }

                Directory.CreateDirectory(root);
                Directory.Move(staging, versionDirectory);
                await WriteActiveAsync(root, manifest.Version, token).ConfigureAwait(false);
                CleanupOtherVersions(root, manifest.Version);

                progress?.Report(new ModelInstallProgress(ModelInstallState.Installed, 1, null));
                _logger.LogInformation(
                    "模型包已导入：{ModelId} v{Version} ← {Path}",
                    manifest.ModelId,
                    manifest.Version,
                    packagePath);
                _logger.LogDebug("导入完成：总耗时 {Elapsed} ms", importWatch.ElapsedMilliseconds);

                return ModelPackageResult.Ok(manifest.ModelId, manifest.Version, new FileInfo(packagePath).Length);
            }
            catch (OperationCanceledException)
            {
                TryDeleteDirectory(staging);
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                TryDeleteDirectory(staging);
                _logger.LogError(ex, "导入模型包失败：{Path}", packagePath);
                return ModelPackageResult.Fail("Package.Error.ImportFailed", ex.Message);
            }
        }
    }

    /// <summary>
    /// 把包内相对路径解析到 <paramref name="root"/> 之内；越界（绝对路径、<c>..</c>、盘符）返回 null。
    /// 纯函数，便于单测。
    /// </summary>
    internal static string? ResolveInside(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(relative))
        {
            return null;
        }

        var normalized = relative.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains(':'))
        {
            return null;
        }

        var parts = normalized.Split('/');
        if (parts.Any(part => part.Length == 0 || part is "." or ".."))
        {
            return null;
        }

        var rootFull = Path.GetFullPath(root);
        if (!rootFull.EndsWith(Path.DirectorySeparatorChar))
        {
            rootFull += Path.DirectorySeparatorChar;
        }

        var combined = Path.GetFullPath(Path.Combine(rootFull, Path.Combine(parts)));
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        return combined.StartsWith(rootFull, comparison) ? combined : null;
    }

    /// <summary>包清单格式校验；版本高于当前实现时拒绝，避免误读新格式。</summary>
    internal static bool IsSupportedManifest(
        string? format,
        int formatVersion,
        string? engineId,
        string? modelId,
        string? version) =>
        string.Equals(format, FormatName, StringComparison.Ordinal)
        && formatVersion is >= 1 and <= FormatVersion
        && !string.IsNullOrWhiteSpace(engineId)
        && !string.IsNullOrWhiteSpace(modelId)
        && !string.IsNullOrWhiteSpace(version);

    /// <summary>定位已安装目录：优先 active.json 指向的版本，其次最新版本目录，最后扁平布局。</summary>
    private static (string Directory, string Version)? ResolveInstalled(string root, string fallbackVersion)
    {
        if (!Directory.Exists(root))
        {
            return null;
        }

        var activePath = Path.Combine(root, "active.json");
        if (File.Exists(activePath))
        {
            try
            {
                var active = JsonSerializer.Deserialize<ActiveModel>(
                    File.ReadAllText(activePath, Encoding.UTF8), JsonOptions);
                if (active?.Version is { Length: > 0 } version)
                {
                    var directory = Path.Combine(root, version);
                    if (Directory.Exists(directory))
                    {
                        return (directory, version);
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                // active.json 损坏时继续按目录结构推断。
            }
        }

        var versioned = Directory
            .EnumerateDirectories(root)
            .OrderByDescending(Path.GetFileName, Comparer<string?>.Create(VersionComparer.Compare))
            .FirstOrDefault(directory => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Any());
        if (versioned is not null)
        {
            return (versioned, Path.GetFileName(versioned));
        }

        // 扁平布局（手动安置）：文件直接放在 modelId 目录下。
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any()
            ? (root, fallbackVersion)
            : null;
    }

    private void CleanupOtherVersions(string root, string keepVersion)
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                if (string.Equals(Path.GetFileName(directory), keepVersion, StringComparison.Ordinal))
                {
                    continue;
                }

                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "清理旧版本失败：{Root}", root);
        }
    }

    private static Task WriteActiveAsync(string root, string version, CancellationToken token)
    {
        Directory.CreateDirectory(root);
        var payload = new ActiveModel(version, DateTimeOffset.UtcNow);
        return File.WriteAllTextAsync(
            Path.Combine(root, "active.json"),
            JsonSerializer.Serialize(payload, JsonOptions),
            new UTF8Encoding(false),
            token);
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

    private static string ToRelative(string root, string path) =>
        Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>计算文件 SHA-256（十六进制小写）；运行时包导出/导入复用同一实现。</summary>
    internal static async Task<string> ComputeSha256Async(string path, CancellationToken token)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 262_144, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>
    /// 取「实际内容长度」，符号链接跟到最终目标。
    /// <para>
    /// Linux 运行时有 <c>libX.so → libX.so.1 → libX.so.1.0.0</c> 这类 SONAME 链接：
    /// <see cref="FileInfo.Length"/> 返回的是链接文本长度（十几个字节），而打包/哈希读到的是
    /// 目标文件的完整内容（几 MB）。清单若照链接长度记录，导入端的大小校验必然失败（哈希却是对的）。
    /// </para>
    /// 取不到（链接悬空、无权读取）时返回 0：调用方按「大小未知、只校验哈希」处理。
    /// </summary>
    internal static long ContentLength(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is null)
            {
                return info.Length;
            }

            return info.ResolveLinkTarget(returnFinalTarget: true) is { Exists: true } target
                ? new FileInfo(target.FullName).Length
                : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return 0;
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
            // 残留的 .tmp 只占磁盘，下一次导出会覆盖。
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
            // 同上，不影响主流程的错误回报。
        }
    }

    /// <summary>
    /// 模型包清单（<c>glyphix-model.json</c>）：导入时据此校验每个文件的长度与哈希。
    /// <c>license</c> / <c>licenseUrl</c> 随包带上模型许可，避免离线分发后丢失授权信息。
    /// </summary>
    private sealed record PackageManifest(
        string Format,
        int FormatVersion,
        string EngineId,
        string ModelId,
        string Version,
        DateTimeOffset CreatedAt,
        IReadOnlyList<PackageFile> Files,
        string? License = null,
        string? LicenseUrl = null);

    private sealed record PackageFile(string Path, long Size, string Sha256);

    private sealed record ActiveModel(string Version, DateTimeOffset InstalledAt);
}
