using System.Text.Json;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Desktop.Services;
using Glyphix.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 模型包导出/导入的往返契约：安装元数据（<c>install.json</c>）属于本机状态，
/// 导出时不进包，导入时按本次导入的事实重新生成。
/// </summary>
public sealed class ModelPackageRoundTripTests
{
    private const string Sha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task ExportThenImport_DropsInstallMetadataAndRegeneratesIt()
    {
        var root = NewTempRoot();
        try
        {
            var paths = new FakePaths(root);
            var service = new ModelPackageService(
                new FakeRegistry([Engine()]),
                paths,
                NullLogger<ModelPackageService>.Instance);

            // 导出机器上的版本目录：随包安装来的，install.json 里带着随包标记与旧时间戳。
            var modelRoot = Path.Combine(paths.ModelDirectory, "demo-engine", "demo-model");
            var versionDirectory = Path.Combine(modelRoot, "1.0.0");
            Directory.CreateDirectory(versionDirectory);
            await File.WriteAllTextAsync(Path.Combine(versionDirectory, "weights.gguf"), "weights");
            await File.WriteAllTextAsync(
                Path.Combine(versionDirectory, ModelInstallMetadata.FileName),
                """
                {"modelId":"demo-model","engineId":"demo-engine","version":"1.0.0",
                 "sha256":"deadbeef","bundled":true,"installedAt":"2020-01-01T00:00:00+00:00"}
                """);
            await File.WriteAllTextAsync(
                Path.Combine(modelRoot, "active.json"),
                """{"version":"1.0.0","installedAt":"2020-01-01T00:00:00+00:00"}""");

            var package = Path.Combine(root, "demo-model.zip");
            var exported = await service.ExportAsync("demo-model", package, null, CancellationToken.None);
            Assert.True(exported.Success, exported.ErrorMessageKey);

            using (var archive = System.IO.Compression.ZipFile.OpenRead(package))
            {
                Assert.Null(archive.GetEntry(ModelPackageService.PayloadPrefix + ModelInstallMetadata.FileName));
                Assert.NotNull(archive.GetEntry(ModelPackageService.PayloadPrefix + "weights.gguf"));
            }

            Directory.Delete(versionDirectory, recursive: true);
            var imported = await service.ImportAsync(package, null, CancellationToken.None);
            Assert.True(imported.Success, imported.ErrorMessageKey);

            var metadata = JsonSerializer.Deserialize<ModelInstallMetadata>(
                await File.ReadAllTextAsync(Path.Combine(versionDirectory, ModelInstallMetadata.FileName)),
                new JsonSerializerOptions(JsonSerializerDefaults.Web));

            Assert.NotNull(metadata);
            Assert.False(metadata.Bundled);              // 导入的包不算随包，卸载语义与在线安装一致
            Assert.Equal(string.Empty, metadata.Sha256); // 包里没有整包哈希，按文件安装同样是空串
            Assert.Equal("demo-model", metadata.ModelId);
            Assert.Equal("1.0.0", metadata.Version);
            Assert.NotEqual("2020-01-01T00:00:00+00:00", metadata.InstalledAt.ToString("yyyy-MM-ddTHH:mm:sszzz"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static EngineDescriptor Engine() => new(
        "demo-engine",
        "Engine.Demo.Name",
        "1.0.0",
        EngineCapability.PrintedText,
        [
            new ModelDescriptor(
                "demo-model",
                "demo-engine",
                "1.0.0",
                7,
                Sha256,
                ["https://example.com/demo-model.zip"],
                ["zh-CN"],
                new ModelRequirements(0, false, null, null),
                ["win-x64"])
        ],
        EngineRuntimeKind.QuantizedLlm,
        ["win-x64"]);

    private static string NewTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "glyphix-model-package-" + Guid.NewGuid().ToString("N"));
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

        public string BundledModelDirectory => Path.Combine(root, "bundled-models");

        public string BundledRuntimeDirectory => Path.Combine(root, "bundled-runtimes");

        public string DownloadDirectory => Path.Combine(root, "downloads");

        public string StagingDirectory => Path.Combine(ModelDirectory, ".staging");
    }

    private sealed class FakeRegistry(IReadOnlyList<EngineDescriptor> engines) : IEngineRegistry
    {
        public IReadOnlyList<EngineDescriptor> GetEngines() => engines;

        public EngineDescriptor? Find(string engineId) =>
            engines.FirstOrDefault(engine => string.Equals(engine.Id, engineId, StringComparison.Ordinal));

        public IOcrEngine? Resolve(string engineId) => null;
    }
}
