using Glyphix.Core.Manifests;
using Glyphix.Media.PaddleOcrVl;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 共享运行时清单（<c>runtimes.json</c>，按 RID 分发的 llama.cpp 包）解析、
/// 引擎 <c>runtimeId</c> 解析与本地定位：多个引擎共用同一份运行时安装。
/// </summary>
public sealed class RuntimeInstallTests
{
    private const string Sha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private const string RuntimesJson = $$"""
    {
      "schemaVersion": 1,
      "runtimes": [
        {
          "id": "llama-cpp",
          "kind": "llama.cpp",
          "version": "b11960",
          "packages": [
            {
              "rid": "win-x64",
              "url": "https://example.com/llama-win-x64.zip",
              "size": 1024,
              "sha256": "{{Sha256}}",
              "format": "zip"
            },
            {
              "rid": "osx-arm64",
              "url": "https://example.com/llama-macos-arm64.tar.gz",
              "size": 2048,
              "sha256": "{{Sha256}}",
              "format": "tar.gz"
            }
          ]
        }
      ]
    }
    """;

    [Fact]
    public void ParseRuntimes_ReadsSharedRuntimePackages()
    {
        var result = ManifestParser.ParseRuntimes(RuntimesJson);

        Assert.True(result.IsSuccess);
        var runtime = Assert.Single(result.Value!);
        Assert.Equal("llama-cpp", runtime.Id);
        Assert.Equal("llama.cpp", runtime.Kind);
        Assert.Equal("b11960", runtime.Version);
        Assert.Equal(2, runtime.Packages.Count);
        Assert.Equal("tar.gz", runtime.Packages[1].Format);
    }

    [Fact]
    public void ParseRuntimes_DropsInvalidPackages()
    {
        var json = $$"""
        {
          "schemaVersion": 1,
          "runtimes": [
            {
              "id": "llama-cpp",
              "kind": "llama.cpp",
              "version": "b11960",
              "packages": [
                { "rid": "win-x64", "url": "packages/relative.zip", "size": 1, "sha256": "{{Sha256}}", "format": "zip" },
                { "rid": "win-x64", "url": "https://example.com/a.zip", "size": 1, "sha256": "abc", "format": "zip" },
                { "rid": "win-x64", "url": "https://example.com/ok.zip", "size": 1, "sha256": "{{Sha256}}", "format": "unknown" }
              ]
            }
          ]
        }
        """;

        var result = ManifestParser.ParseRuntimes(json);

        Assert.True(result.IsSuccess);
        var runtime = Assert.Single(result.Value!);
        var package = Assert.Single(runtime.Packages);
        Assert.Equal("https://example.com/ok.zip", package.Url);
        // 未知格式按 zip 兜底，避免解压分支缺失
        Assert.Equal("zip", package.Format);
    }

    [Fact]
    public void ParseRuntimes_WithoutInstallablePackages_Fails()
    {
        var json = """
        {
          "schemaVersion": 1,
          "runtimes": [
            { "id": "llama-cpp", "kind": "llama.cpp", "version": "b11960", "packages": [] }
          ]
        }
        """;

        var result = ManifestParser.ParseRuntimes(json);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, error => error.Detail == "runtimes");
    }

    [Fact]
    public void ParseEngines_ReadsRuntimeId()
    {
        var result = ManifestParser.ParseEngines(EnginesJson(("llama-cpp", "paddleocr-vl-16")));

        Assert.True(result.IsSuccess);
        var engine = Assert.Single(result.Value!);
        Assert.Equal("llama-cpp", engine.RuntimeId);
    }

    [Fact]
    public void ParseEngines_RejectsInvalidRuntimeId()
    {
        var result = ManifestParser.ParseEngines(EnginesJson(("Llama_CPP", "paddleocr-vl-16")));

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void ToDescriptor_ResolvesSameSharedRuntimeForBothEngines()
    {
        var runtimes = ManifestParser.ParseRuntimes(RuntimesJson).Value!
            .ToDictionary(runtime => runtime.Id, StringComparer.Ordinal);

        var engines = ManifestParser.ParseEngines(
            EnginesJson(("llama-cpp", "paddleocr-vl-16"), ("llama-cpp", "minicpm-ocr"))).Value!;

        var descriptors = engines
            .Select(engine => ManifestParser.ToDescriptor(engine, [], "win-x64", runtimes))
            .ToList();

        Assert.Equal(2, descriptors.Count);
        Assert.All(descriptors, descriptor =>
        {
            Assert.Equal("llama-cpp", descriptor.RuntimeId);
            Assert.NotNull(descriptor.Runtime);
            Assert.Equal("b11960", descriptor.Runtime!.Version);
            Assert.NotNull(descriptor.Runtime.ForRid("WIN-X64"));
            // 共享运行时只有一份安装落点：目录名取 kind，与引擎无关
            Assert.Equal("llama.cpp", descriptor.Runtime.Kind);
        });
    }

    [Fact]
    public void ToDescriptor_WithoutRuntimeManifest_HasNullRuntime()
    {
        var engine = Assert.Single(
            ManifestParser.ParseEngines(EnginesJson(("llama-cpp", "ppocr-v6"))).Value!);

        var descriptor = ManifestParser.ToDescriptor(engine, [], "win-x64");

        Assert.Equal("llama-cpp", descriptor.RuntimeId);
        Assert.Null(descriptor.Runtime);
    }

    [Fact]
    public void ToDescriptor_WithoutRuntimeId_HasNoRuntime()
    {
        var engine = Assert.Single(
            ManifestParser.ParseEngines(EnginesJson((null, "ppocr-v6"))).Value!);

        var descriptor = ManifestParser.ToDescriptor(engine, [], "win-x64");

        Assert.Null(descriptor.RuntimeId);
        Assert.Null(descriptor.Runtime);
    }

    [Fact]
    public void ServerLocator_FindsRuntimeInstalledUnderToolsDirectory()
    {
        var tools = CreateTempDirectory();
        try
        {
            // 引擎中心安装落点：tools/llama.cpp/{rid}/{build}/，压缩包保留顶层目录
            var directory = Path.Combine(tools, "llama.cpp", "win-x64", "b11960");
            Directory.CreateDirectory(directory);
            var executable = Path.Combine(directory, LlamaServerLocator.ExecutableName);
            File.WriteAllBytes(executable, [0]);

            var resolved = LlamaServerLocator.Resolve(null, null, null, tools);

            Assert.Equal(executable, resolved);
        }
        finally
        {
            Directory.Delete(tools, recursive: true);
        }
    }

    [Fact]
    public void RepositoryCatalog_SharesSingleLlamaCppRuntime()
    {
        var root = FindRepositoryRoot();
        if (root is null)
        {
            return;
        }

        var catalog = ManifestParser.ParseCatalog(File.ReadAllText(Path.Combine(root, "catalog", "catalog.json")));
        Assert.True(catalog.IsSuccess);
        Assert.Equal("runtimes.json", catalog.Value!.RuntimesManifest);

        var runtimes = ManifestParser.ParseRuntimes(
            File.ReadAllText(Path.Combine(root, "catalog", "runtimes.json")));
        Assert.True(runtimes.IsSuccess);
        var runtime = Assert.Single(runtimes.Value!);
        Assert.Equal("llama-cpp", runtime.Id);
        Assert.Equal(6, runtime.Packages.Count);

        var engines = ManifestParser.ParseEngines(File.ReadAllText(Path.Combine(root, "catalog", "engines.json")));
        Assert.True(engines.IsSuccess);

        // 两个 llama.cpp 引擎引用同一运行时，清单里不再各自重复一份包
        var sharing = engines.Value!
            .Where(engine => engine.RuntimeId == "llama-cpp")
            .Select(engine => engine.Id)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["minicpm-ocr", "paddleocr-vl-16"], sharing);

        var models = ManifestParser.ParseModels(File.ReadAllText(Path.Combine(root, "catalog", "models.json")));
        Assert.True(models.IsSuccess);

        var paddle = ManifestParser.ToDescriptor(
            engines.Value!.First(engine => engine.Id == "paddleocr-vl-16"),
            [.. models.Value!],
            "win-x64",
            runtimes.Value!.ToDictionary(item => item.Id, StringComparer.Ordinal));
        Assert.NotNull(paddle.Runtime);
        Assert.Equal("llama.cpp", paddle.Runtime!.Kind);

        var miniCpmModel = models.Value!.First(item => item.ModelId == "minicpm-ocr-1-0-q4km");
        Assert.Equal(2, miniCpmModel.Files.Count);

        var paddleModel = models.Value!.First(item => item.ModelId == "paddleocr-vl-16-gguf");
        Assert.Equal(2, paddleModel.Files.Count);
        Assert.All(paddleModel.Files, file => Assert.Equal(64, file.Sha256?.Length ?? 0));
    }

    /// <summary>生成引擎清单；runtimeId 为 null 时不声明运行时依赖。</summary>
    private static string EnginesJson(params (string? RuntimeId, string EngineId)[] engines)
    {
        var items = string.Join(",\n", engines.Select(engine => EngineJson(engine.RuntimeId, engine.EngineId)));
        return $$"""
        {
          "schemaVersion": 1,
          "engines": [
        {{items}}
          ]
        }
        """;
    }

    private static string EngineJson(string? runtimeId, string engineId)
    {
        var runtimeLine = runtimeId is null ? string.Empty : $",\n      \"runtimeId\": \"{runtimeId}\"";
        return $$"""
            {
              "schemaVersion": 1,
              "id": "{{engineId}}",
              "displayNameKey": "Engine.Test.Name",
              "version": "1.0.0",
              "runtimeKind": "QuantizedLlm",
              "capabilities": ["PrintedText"],
              "supportedRids": ["win-x64"],
              "models": ["test-model"],
              "adapter": "paddleocr-vl-llamacpp"{{runtimeLine}}
            }
        """;
    }

    private static string? FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "catalog", "engines.json")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "glyphix-runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
