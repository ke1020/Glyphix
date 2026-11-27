using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Desktop.Services;
using Glyphix.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 共享运行时包（llama.cpp 等）的导出/导入：包内清单记录 rid，
/// 同平台可还原，跨平台拒绝；拖入时按清单文件名区分模型包与运行时包。
/// </summary>
public sealed class RuntimePackageTests
{
    private const string Sha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task ExportThenImport_RestoresInstalledRuntime()
    {
        var root = NewTempRoot();
        try
        {
            var paths = new FakePaths(root);
            using var service = NewService(paths, "win-x64");
            var source = RuntimeDirectory(paths, "win-x64");
            Directory.CreateDirectory(Path.Combine(source, "build", "bin"));
            await File.WriteAllTextAsync(Path.Combine(source, "build", "bin", "llama-server.exe"), "binary");
            await File.WriteAllTextAsync(Path.Combine(source, "README.md"), "runtime files");

            var package = Path.Combine(root, "llama-cpp-win-x64.zip");
            var exported = await service.ExportAsync("llama-cpp", package, null, CancellationToken.None);

            Assert.True(exported.Success, exported.ErrorMessageKey);
            Assert.Equal("llama-cpp", exported.RuntimeId);
            Assert.Equal("b11960", exported.Version);
            Assert.True(File.Exists(package));

            Directory.Delete(source, recursive: true);
            Assert.Equal(ModelInstallState.NotInstalled, await service.GetStateAsync("llama-cpp", CancellationToken.None));

            var imported = await service.ImportAsync(package, null, CancellationToken.None);

            Assert.True(imported.Success, imported.ErrorMessageKey);
            Assert.Equal(ModelInstallState.Installed, await service.GetStateAsync("llama-cpp", CancellationToken.None));
            Assert.Equal(
                "binary",
                await File.ReadAllTextAsync(Path.Combine(source, "build", "bin", "llama-server.exe")));
            Assert.Equal("runtime files", await File.ReadAllTextAsync(Path.Combine(source, "README.md")));
            Assert.True(File.Exists(Path.Combine(source, "runtime.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ForRid_SelectsBackendVariant()
    {
        var runtime = new RuntimeComponentDescriptor(
            "llama-cpp",
            "llama.cpp",
            "b12675",
            null,
            [
                new EngineRuntimePackage("win-x64", ["https://example.com/cpu.zip"], 1, Sha256, "zip"),
                new EngineRuntimePackage(
                    "win-x64", ["https://example.com/cuda.zip"], 2, Sha256, "zip", "cuda-12.4")
            ]);

        // 不指定后端时取清单里的第一个变体（默认 CPU）。
        Assert.Equal("cpu", runtime.ForRid("win-x64")!.Backend);
        Assert.Equal("cuda-12.4", runtime.ForRid("win-x64", "CUDA-12.4")!.Backend);
        Assert.Null(runtime.ForRid("win-x64", "vulkan"));
        Assert.Equal(2, runtime.PackagesForRid("win-x64").Count);
        Assert.Null(runtime.ForRid("linux-x64"));
    }

    [Fact]
    public async Task GetInstalledAsync_ReportsActualVersionAndBackend()
    {
        var root = NewTempRoot();
        try
        {
            var paths = new FakePaths(root);
            using var service = NewService(paths, "win-x64");
            var source = RuntimeDirectory(paths, "win-x64");
            Directory.CreateDirectory(source);
            await File.WriteAllTextAsync(Path.Combine(source, "llama-server.exe"), "binary");
            await File.WriteAllTextAsync(
                Path.Combine(source, "runtime.json"),
                """
                {
                  "id": "llama-cpp",
                  "kind": "llama.cpp",
                  "version": "b99999",
                  "rid": "win-x64",
                  "sha256": "",
                  "url": "imported",
                  "installedAt": "2026-01-01T00:00:00+00:00",
                  "backend": "cuda-12.4"
                }
                """);

            var info = await service.GetInstalledAsync("llama-cpp", CancellationToken.None);

            // 界面按本地 runtime.json 显示「实际导入的是哪个版本/后端」，不看清单版本。
            Assert.NotNull(info);
            Assert.Equal("b99999", info!.Version);
            Assert.Equal("cuda-12.4", info.Backend);
            // 目录里装的是 cuda-12.4：cpu 那一行应显示「未安装」，才能提供覆盖安装入口。
            Assert.Equal(
                ModelInstallState.NotInstalled,
                await service.GetStateAsync("llama-cpp", "cpu", CancellationToken.None));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InstallAsync_MergesCudartLibraryIntoRuntimeDirectory()
    {
        var root = NewTempRoot();
        try
        {
            var paths = new FakePaths(root);
            var main = CreateZipArchive(root, "main", "llama-b12675/llama-server.exe", "llama-b12675/ggml.dll");
            var cudart = CreateZipArchive(root, "cudart", "cudart-llama/cudart64_12.dll", "cudart-llama/cublas64_12.dll");

            var engine = new EngineDescriptor(
                "demo-engine",
                "Engine.Demo.Name",
                "1.0.0",
                EngineCapability.PrintedText,
                [],
                EngineRuntimeKind.QuantizedLlm,
                ["win-x64"])
            {
                RuntimeId = "llama-cpp",
                Runtime = new RuntimeComponentDescriptor(
                    "llama-cpp",
                    "llama.cpp",
                    "b12675",
                    null,
                    [
                        new EngineRuntimePackage(
                            "win-x64", ["https://example.com/llama-cuda.zip"], 100, Sha256, "zip", "cuda-12.4")
                        {
                            Libraries =
                            [
                                new EngineRuntimeLibrary(
                                    ["https://example.com/cudart.zip"], 50, Sha256, "zip")
                            ]
                        }
                    ])
            };

            using var service = new RuntimeInstallService(
                new FakeRegistry([engine]),
                new FakeArchiveDownloads(main, cudart),
                paths,
                new FakePlatform("win-x64"),
                NullLogger<RuntimeInstallService>.Instance);

            await service.InstallAsync("llama-cpp", "cuda-12.4", null, CancellationToken.None);

            var directory = RuntimeDirectory(paths, "win-x64");
            // 主包摊平单层根目录后，cudart 的 DLL 与 llama-server 落在同一层（自动适配主包）。
            Assert.True(File.Exists(Path.Combine(directory, "llama-server.exe")));
            Assert.True(File.Exists(Path.Combine(directory, "cudart64_12.dll")));
            Assert.True(File.Exists(Path.Combine(directory, "cublas64_12.dll")));

            var info = await service.GetInstalledAsync("llama-cpp", CancellationToken.None);
            Assert.NotNull(info);
            Assert.Equal("cuda-12.4", info!.Backend);
            Assert.Equal("b12675", info.Version);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>造一个带单层根目录的 zip（与 llama.cpp 官方发行包同构）。</summary>
    private static string CreateZipArchive(string root, string name, params string[] entries)
    {
        var path = Path.Combine(root, name + ".zip");
        using var archive = System.IO.Compression.ZipFile.Open(
            path, System.IO.Compression.ZipArchiveMode.Create);
        foreach (var entry in entries)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry).Open());
            writer.Write("payload");
        }

        return path;
    }

    [Fact]
    public async Task Import_LegacyPackageWithLinkSizedEntries_VerifiesByHash()
    {
        // 旧导出端把符号链接的链接文本长度当文件大小写进清单（libllama.so 记 13 字节），
        // 内容其实是链接目标（几 MB）。导入必须按哈希放行，否则 Linux 运行时包全部报「校验失败」。
        var root = NewTempRoot();
        try
        {
            var paths = new FakePaths(root);
            using var service = NewService(paths, "linux-x64");
            var payload = "shared library content";
            var sha256 = Convert.ToHexStringLower(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload)));

            var package = Path.Combine(root, "llama-cpp-linux-x64.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(
                package, System.IO.Compression.ZipArchiveMode.Create))
            {
                var manifest = archive.CreateEntry(RuntimeInstallService.PackageManifestFileName);
                await using (var stream = await manifest.OpenAsync())
                await using (var writer = new StreamWriter(stream))
                {
                    await writer.WriteAsync(
                        $$"""
                        {
                          "format": "glyphix-runtime-package",
                          "formatVersion": 1,
                          "runtimeId": "llama-cpp",
                          "kind": "llama.cpp",
                          "version": "b12675",
                          "rid": "linux-x64",
                          "createdAt": "2026-11-27T09:21:00+00:00",
                          "files": [
                            { "path": "libllama.so", "size": 13, "sha256": "{{sha256}}" }
                          ]
                        }
                        """);
                }

                var entry = archive.CreateEntry("payload/libllama.so");
                await using var target = await entry.OpenAsync();
                await using var buffer = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(payload));
                await buffer.CopyToAsync(target);
            }

            var result = await service.ImportAsync(package, null, CancellationToken.None);

            Assert.True(result.Success, result.ErrorMessageKey);
            Assert.Equal(
                payload,
                await File.ReadAllTextAsync(
                    Path.Combine(RuntimeDirectory(paths, "linux-x64"), "libllama.so")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Import_MismatchedSizeWithoutHash_IsRejected()
    {
        // 没有哈希可复核时仍按大小判定损坏，避免把截断的包放行。
        var root = NewTempRoot();
        try
        {
            var paths = new FakePaths(root);
            using var service = NewService(paths, "linux-x64");
            var package = Path.Combine(root, "broken-linux-x64.zip");

            using (var archive = System.IO.Compression.ZipFile.Open(
                package, System.IO.Compression.ZipArchiveMode.Create))
            {
                var manifest = archive.CreateEntry(RuntimeInstallService.PackageManifestFileName);
                await using (var stream = await manifest.OpenAsync())
                await using (var writer = new StreamWriter(stream))
                {
                    await writer.WriteAsync(
                        """
                        {
                          "format": "glyphix-runtime-package",
                          "formatVersion": 1,
                          "runtimeId": "llama-cpp",
                          "kind": "llama.cpp",
                          "version": "b12675",
                          "rid": "linux-x64",
                          "createdAt": "2026-11-27T09:21:00+00:00",
                          "files": [
                            { "path": "libllama.so", "size": 13 }
                          ]
                        }
                        """);
                }

                var entry = archive.CreateEntry("payload/libllama.so");
                await using var target = await entry.OpenAsync();
                await using var buffer = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("truncated"));
                await buffer.CopyToAsync(target);
            }

            var result = await service.ImportAsync(package, null, CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal("Package.Error.Corrupt", result.ErrorMessageKey);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportThenImport_NormalizesLayoutAndDropsInstallMetadata()
    {
        var root = NewTempRoot();
        try
        {
            var paths = new FakePaths(root);
            using var service = NewService(paths, "win-x64");

            // 真实形态：发行包解压后带一层根目录，安装流程在同级写了 runtime.json。
            var source = RuntimeDirectory(paths, "win-x64");
            var nested = Path.Combine(source, "llama-b11960");
            Directory.CreateDirectory(nested);
            await File.WriteAllTextAsync(Path.Combine(nested, "llama-server"), "binary");
            await File.WriteAllTextAsync(
                Path.Combine(source, "runtime.json"),
                """{"id":"llama-cpp","url":"https://example.com/old","installedAt":"2020-01-01T00:00:00+00:00"}""");

            var package = Path.Combine(root, "llama-cpp-win-x64.zip");
            Assert.True((await service.ExportAsync("llama-cpp", package, null, CancellationToken.None)).Success);

            // 导出包只含运行时内容：本机的来源地址、安装时间不跟着走。
            using (var archive = System.IO.Compression.ZipFile.OpenRead(package))
            {
                Assert.Null(archive.GetEntry("payload/runtime.json"));
                Assert.NotNull(archive.GetEntry("payload/llama-b11960/llama-server"));
            }

            Directory.Delete(source, recursive: true);
            Assert.True((await service.ImportAsync(package, null, CancellationToken.None)).Success);

            // 导入后与在线安装同构：单层根目录被压平，元数据重新生成且不带外部来源。
            Assert.True(File.Exists(Path.Combine(source, "llama-server")));
            Assert.False(Directory.Exists(Path.Combine(source, "llama-b11960")));
            var metadata = await File.ReadAllTextAsync(Path.Combine(source, "runtime.json"));
            Assert.Contains("imported", metadata);
            Assert.DoesNotContain("example.com", metadata);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Export_WithoutInstalledRuntime_Fails()
    {
        var root = NewTempRoot();
        try
        {
            using var service = NewService(new FakePaths(root), "win-x64");

            var result = await service.ExportAsync(
                "llama-cpp", Path.Combine(root, "out.zip"), null, CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal("Runtime.Error.NotInstalled", result.ErrorMessageKey);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Import_ForeignPlatformPackage_IsRejected()
    {
        var root = NewTempRoot();
        try
        {
            var paths = new FakePaths(root);
            using var macService = NewService(paths, "osx-arm64");
            var macDirectory = RuntimeDirectory(paths, "osx-arm64");
            Directory.CreateDirectory(macDirectory);
            await File.WriteAllTextAsync(Path.Combine(macDirectory, "llama-server"), "mac binary");

            var package = Path.Combine(root, "llama-cpp-osx-arm64.zip");
            Assert.True((await macService.ExportAsync("llama-cpp", package, null, CancellationToken.None)).Success);

            using var winService = NewService(paths, "win-x64");
            var result = await winService.ImportAsync(package, null, CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal("Runtime.Error.RidMismatch", result.ErrorMessageKey);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Import_ModelPackage_IsRejectedAsInvalidRuntimePackage()
    {
        var root = NewTempRoot();
        try
        {
            using var service = NewService(new FakePaths(root), "win-x64");
            var modelPackage = Path.Combine(root, "model.zip");
            await using (var archive = System.IO.Compression.ZipFile.Open(
                modelPackage, System.IO.Compression.ZipArchiveMode.Create))
            {
                archive.CreateEntry(ModelPackageService.ManifestFileName);
            }

            var result = await service.ImportAsync(modelPackage, null, CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal("Package.Error.InvalidFormat", result.ErrorMessageKey);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(RuntimeInstallService.PackageManifestFileName, "Runtime")]
    [InlineData(ModelPackageService.ManifestFileName, "Model")]
    [InlineData("README.txt", "Unknown")]
    public void PackageSniffer_DetectsPackageKindByManifest(string entryName, string expected)
    {
        var root = NewTempRoot();
        try
        {
            var path = Path.Combine(root, "package.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(
                path, System.IO.Compression.ZipArchiveMode.Create))
            {
                archive.CreateEntry(entryName);
            }

            Assert.Equal(expected, PackageSniffer.Detect(path).ToString());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static RuntimeInstallService NewService(FakePaths paths, string rid) => new(
        new FakeRegistry([Engine()]),
        new FakeDownloads(),
        paths,
        new FakePlatform(rid),
        NullLogger<RuntimeInstallService>.Instance);

    private static string RuntimeDirectory(FakePaths paths, string rid) =>
        Path.Combine(paths.DataDirectory, "tools", "llama.cpp", rid);

    private static EngineDescriptor Engine() => new(
        "demo-engine",
        "Engine.Demo.Name",
        "1.0.0",
        EngineCapability.PrintedText,
        [],
        EngineRuntimeKind.QuantizedLlm,
        ["win-x64", "osx-arm64"])
    {
        RuntimeId = "llama-cpp",
        Runtime = new RuntimeComponentDescriptor(
            "llama-cpp",
            "llama.cpp",
            "b11960",
            "Engine.Runtime.Name",
            [
                new EngineRuntimePackage(
                    "win-x64", ["https://example.com/llama-win-x64.zip"], 100, Sha256, "zip"),
                new EngineRuntimePackage(
                    "osx-arm64", ["https://example.com/llama-osx-arm64.tar.gz"], 200, Sha256, "tar.gz")
            ])
    };

    private static string NewTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "glyphix-runtime-package-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private sealed class FakePaths(string root) : IAppPaths
    {
        public string ConfigDirectory => Path.Combine(root, "config");

        public string DataDirectory => Path.Combine(root, "data");

        public string CacheDirectory => Path.Combine(root, "cache");

        public string LogDirectory => Path.Combine(root, "logs");

        public string ModelDirectory => Path.Combine(root, "models");



        public string DownloadDirectory => Path.Combine(root, "downloads");

        public string StagingDirectory => Path.Combine(ModelDirectory, ".staging");
    }

    private sealed class FakePlatform(string rid) : IPlatformService
    {
        public PlatformKind Kind => PlatformKind.Windows;

        public System.Runtime.InteropServices.Architecture Architecture =>
            System.Runtime.InteropServices.Architecture.X64;

        public string RuntimeIdentifier => rid;

        public PlatformCapabilities Capabilities => PlatformCapabilities.None;
    }

    private sealed class FakeRegistry(IReadOnlyList<EngineDescriptor> engines) : IEngineRegistry
    {
        public IReadOnlyList<EngineDescriptor> GetEngines() => engines;

        public EngineDescriptor? Find(string engineId) =>
            engines.FirstOrDefault(engine => string.Equals(engine.Id, engineId, StringComparison.Ordinal));

        public IOcrEngine? Resolve(string engineId) => null;
    }

    private sealed class FakeDownloads : IDownloadService
    {
        public Task<DownloadResult> DownloadAsync(
            DownloadRequest request,
            IProgress<DownloadProgress>? progress,
            CancellationToken token) =>
            throw new NotSupportedException("运行时包导入/导出不访问网络");
    }

    /// <summary>把预置的压缩包按 URL 关键字（cudart / main）拷到下载路径，模拟在线安装。</summary>
    private sealed class FakeArchiveDownloads(params string[] archives) : IDownloadService
    {
        public Task<DownloadResult> DownloadAsync(
            DownloadRequest request,
            IProgress<DownloadProgress>? progress,
            CancellationToken token)
        {
            var url = request.Url.ToString();
            var source = url.Contains("cudart", StringComparison.OrdinalIgnoreCase)
                ? archives.FirstOrDefault(item => item.Contains("cudart", StringComparison.Ordinal))
                : archives.FirstOrDefault(item => item.Contains("main", StringComparison.Ordinal));

            if (source is null || !File.Exists(source))
            {
                return Task.FromResult<DownloadResult>(
                    new(false, null, null, 0, null, "Download.Error.Network"));
            }

            var directory = Path.GetDirectoryName(request.DestinationPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.Copy(source, request.DestinationPath, overwrite: true);
            return Task.FromResult<DownloadResult>(
                new(true, request.DestinationPath, request.ExpectedSha256, new FileInfo(source).Length, null, null));
        }
    }
}
