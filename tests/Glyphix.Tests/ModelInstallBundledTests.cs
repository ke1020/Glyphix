using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Desktop.Services;
using Glyphix.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 随包模型（设计文档 §13.4）：判定以「应用目录里确实有这一版权重」为准，
/// 不依赖清单的 <c>bundled</c> 声明，否则打包脚本挑了清单没标记的模型就永远显示未安装。
/// </summary>
public sealed class ModelInstallBundledTests
{
    private const string EngineId = "minicpm-ocr";
    private const string ModelId = "minicpm-ocr-1-0-q4km";
    private const string Version = "1.0.0";

    [Fact]
    public async Task EnsureBundledModels_CopiesWeightsWithoutBundledFlag()
    {
        var root = NewTempRoot();
        try
        {
            var paths = new FakePaths(root);
            await WriteBundledWeightsAsync(paths, "model.gguf");

            var service = NewService(paths);

            // 复制前：清单没有 bundled 标记，只当作普通待下载模型。
            Assert.Equal(
                ModelInstallState.NotInstalled,
                await service.GetStateAsync(ModelId, CancellationToken.None));

            await service.EnsureBundledModelsAsync(CancellationToken.None);

            Assert.Equal(
                ModelInstallState.Installed,
                await service.GetStateAsync(ModelId, CancellationToken.None));
            Assert.True(File.Exists(Path.Combine(paths.ModelDirectory, EngineId, ModelId, Version, "model.gguf")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Uninstall_MarksBundledModel_AndEnsureKeepsItRemoved()
    {
        var root = NewTempRoot();
        try
        {
            var paths = new FakePaths(root);
            await WriteBundledWeightsAsync(paths, "model.gguf");

            var service = NewService(paths);
            await service.EnsureBundledModelsAsync(CancellationToken.None);
            Assert.Equal(
                ModelInstallState.Installed,
                await service.GetStateAsync(ModelId, CancellationToken.None));

            await service.UninstallAsync(ModelId, CancellationToken.None);
            Assert.False(Directory.Exists(Path.Combine(paths.ModelDirectory, EngineId, ModelId)));

            // 再启动一次：卸载标记应让自动复制跳过，否则用户永远删不掉随包模型。
            await service.EnsureBundledModelsAsync(CancellationToken.None);
            Assert.NotEqual(
                ModelInstallState.Installed,
                await service.GetStateAsync(ModelId, CancellationToken.None));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ModelInstallService NewService(FakePaths paths) => new(
        new FakeRegistry([Engine()]),
        new FakeDownloads(),
        paths,
        new FakePlatform(),
        NullLogger<ModelInstallService>.Instance);

    private static Task WriteBundledWeightsAsync(FakePaths paths, string fileName)
    {
        var directory = Path.Combine(paths.BundledModelDirectory, EngineId, ModelId, Version);
        Directory.CreateDirectory(directory);
        return File.WriteAllTextAsync(Path.Combine(directory, fileName), "weights");
    }

    private static EngineDescriptor Engine() => new(
        EngineId,
        "Engine.MiniCpm.Name",
        "1.0.0",
        EngineCapability.PrintedText,
        [
            // 关键：Bundled 保持 false —— 随包由打包脚本决定，清单不参与判定。
            new ModelDescriptor(
                ModelId,
                EngineId,
                Version,
                1024,
                new string('0', 64),
                ["https://example.com/model.zip"],
                ["zh"],
                new ModelRequirements(0, false, null, null),
                ["win-x64"])
        ],
        EngineRuntimeKind.QuantizedLlm,
        ["win-x64"]);

    private static string NewTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "glyphix-model-bundled-" + Guid.NewGuid().ToString("N"));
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

    private sealed class FakePlatform : IPlatformService
    {
        public PlatformKind Kind => PlatformKind.Windows;

        public System.Runtime.InteropServices.Architecture Architecture =>
            System.Runtime.InteropServices.Architecture.X64;

        public string RuntimeIdentifier => "win-x64";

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
            throw new NotSupportedException("随包模型不应走网络");
    }
}
