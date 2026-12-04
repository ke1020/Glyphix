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
              "urls": [
                "https://example.com/llama-win-x64.zip",
                "https://mirror.example.com/llama-win-x64.zip"
              ],
              "size": 1024,
              "sha256": "{{Sha256}}",
              "format": "zip"
            },
            {
              "rid": "osx-arm64",
              "urls": ["https://example.com/llama-macos-arm64.tar.gz"],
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
        Assert.Equal(
            ["https://example.com/llama-win-x64.zip", "https://mirror.example.com/llama-win-x64.zip"],
            runtime.Packages[0].Urls);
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
                { "rid": "win-x64", "urls": ["packages/relative.zip"], "size": 1, "sha256": "{{Sha256}}", "format": "zip" },
                { "rid": "win-x64", "urls": ["https://example.com/a.zip"], "size": 1, "sha256": "abc", "format": "zip" },
                { "rid": "win-x64", "urls": ["https://example.com/ok.zip"], "size": 1, "sha256": "{{Sha256}}", "format": "unknown" }
              ]
            }
          ]
        }
        """;

        var result = ManifestParser.ParseRuntimes(json);

        Assert.True(result.IsSuccess);
        var runtime = Assert.Single(result.Value!);
        var package = Assert.Single(runtime.Packages);
        Assert.Equal(["https://example.com/ok.zip"], package.Urls);
        // 未知格式按 zip 兜底，避免解压分支缺失
        Assert.Equal("zip", package.Format);
    }

    [Fact]
    public void ParseRuntimes_KeepsBackendVariantsAndDropsDuplicate()
    {
        var json = $$"""
        {
          "schemaVersion": 1,
          "runtimes": [
            {
              "id": "llama-cpp",
              "kind": "llama.cpp",
              "version": "b12675",
              "packages": [
                { "rid": "win-x64", "urls": ["https://example.com/cpu.zip"], "size": 1, "sha256": "{{Sha256}}", "format": "zip" },
                { "rid": "win-x64", "backend": "cuda-12.4", "urls": ["https://example.com/cuda.zip"], "size": 2, "sha256": "{{Sha256}}", "format": "zip" },
                { "rid": "win-x64", "backend": "CUDA-12.4", "urls": ["https://example.com/dup.zip"], "size": 3, "sha256": "{{Sha256}}", "format": "zip" },
                { "rid": "win-x64", "backend": "bad backend", "urls": ["https://example.com/bad.zip"], "size": 4, "sha256": "{{Sha256}}", "format": "zip" }
              ]
            }
          ]
        }
        """;

        var result = ManifestParser.ParseRuntimes(json);

        Assert.True(result.IsSuccess);
        var packages = Assert.Single(result.Value!).Packages;
        // 同一 (rid, backend) 只保留第一个；非法后端直接丢弃。
        Assert.Equal(["cpu", "cuda-12.4"], packages.Select(package => package.Backend));
        Assert.Equal(
            ["https://example.com/cpu.zip", "https://example.com/cuda.zip"],
            packages.Select(package => package.Urls[0]));
    }

    [Fact]
    public void ParseRuntimes_ReadsCompanionLibraries()
    {
        var json = $$"""
        {
          "schemaVersion": 1,
          "runtimes": [
            {
              "id": "llama-cpp",
              "kind": "llama.cpp",
              "version": "b12675",
              "packages": [
                {
                  "rid": "win-x64",
                  "backend": "cuda-12.4",
                  "urls": ["https://example.com/llama-cuda.zip"],
                  "size": 10,
                  "sha256": "{{Sha256}}",
                  "format": "zip",
                  "libraries": [
                    { "urls": ["https://example.com/cudart.zip"], "size": 5, "sha256": "{{Sha256}}", "format": "zip" },
                    { "urls": ["https://example.com/broken.zip"], "size": 7, "sha256": "nope", "format": "zip" }
                  ]
                }
              ]
            }
          ]
        }
        """;

        var result = ManifestParser.ParseRuntimes(json);

        Assert.True(result.IsSuccess);
        var package = Assert.Single(Assert.Single(result.Value!).Packages);
        var library = Assert.Single(package.Libraries);
        Assert.Equal(["https://example.com/cudart.zip"], library.Urls);
        Assert.Equal(15, package.TotalSize);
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
        Assert.Equal("b12675", runtime.Version);

        // 只分发 x64：同一 RID 可以有多个后端变体（cpu / cuda / vulkan / rocm / sycl / openvino）。
        Assert.All(runtime.Packages, package =>
            Assert.True(package.Rid.EndsWith("-x64", StringComparison.Ordinal), package.Rid));
        Assert.Equal(16, runtime.Packages.Count);
        Assert.Equal(7, runtime.Packages.Count(package => package.Rid == "win-x64"));
        Assert.Equal(8, runtime.Packages.Count(package => package.Rid == "linux-x64"));
        Assert.Equal(16, runtime.Packages.Select(package => $"{package.Rid}/{package.Backend}").Distinct().Count());

        // 每个 RID 的第一个是默认变体：Windows/Linux 是 CPU，macOS 官方构建自带 Metal。
        Assert.Equal("cpu", runtime.Packages.First(package => package.Rid == "win-x64").Backend);
        Assert.Equal("metal", runtime.Packages.Single(package => package.Rid == "osx-x64").Backend);

        // CUDA 变体自带 cudart 运行库，安装时与主包合并到同一目录。
        var cuda = runtime.Packages.First(package => package.Rid == "win-x64" && package.Backend == "cuda-12.4");
        var cudart = Assert.Single(cuda.Libraries);
        Assert.Contains("cudart-llama-", cudart.Urls[0], StringComparison.Ordinal);
        Assert.Equal(cuda.Size + cudart.Size, cuda.TotalSize);
        Assert.All(
            runtime.Packages.Where(package => package.Backend.StartsWith("cuda", StringComparison.Ordinal)),
            package => Assert.NotEmpty(package.Libraries));

        var engines = ManifestParser.ParseEngines(File.ReadAllText(Path.Combine(root, "catalog", "engines.json")));
        Assert.True(engines.IsSuccess);

        // 多个 llama.cpp 引擎引用同一运行时，清单里不再各自重复一份包
        var sharing = engines.Value!
            .Where(engine => engine.RuntimeId == "llama-cpp")
            .Select(engine => engine.Id)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["minicpm-ocr", "paddleocr-vl-16", "paddleocr-vl-18", "xiaomi-ocr-0"], sharing);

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

    [Fact]
    public void RepositoryCatalog_XiaomiGgufSeries()
    {
        var root = FindRepositoryRoot();
        if (root is null)
        {
            return;
        }

        var engines = ManifestParser.ParseEngines(File.ReadAllText(Path.Combine(root, "catalog", "engines.json")));
        var models = ManifestParser.ParseModels(File.ReadAllText(Path.Combine(root, "catalog", "models.json")));
        Assert.True(engines.IsSuccess);
        Assert.True(models.IsSuccess);

        var xiaomi = engines.Value!.First(engine => engine.Id == "xiaomi-ocr-0");
        Assert.Equal("xiaomi-ocr-llamacpp", xiaomi.Adapter);

        var series = xiaomi.Models
            .Where(id => id.StartsWith("xiaomi-ocr-0-gguf-", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(3, series.Length);

        foreach (var modelId in series)
        {
            var model = models.Value!.First(item => item.ModelId == modelId);
            Assert.Equal("xiaomi-ocr-0", model.EngineId);
            Assert.Equal(2, model.Files.Count);
            Assert.Contains(model.Files, file => file.Path.Contains("mmproj", StringComparison.OrdinalIgnoreCase));
            Assert.All(model.Files, file => Assert.Equal(64, file.Sha256?.Length ?? 0));
        }

        // 定位器取清单中第一个可用模型：默认量化是体积最小、够用的 Q4_K_M
        Assert.Equal("xiaomi-ocr-0-gguf-q4km", xiaomi.Models[0]);
    }

    [Fact]
    public void RepositoryCatalog_MiniCpmAndPaddleQuantSeries()
    {
        var root = FindRepositoryRoot();
        if (root is null)
        {
            return;
        }

        var engines = ManifestParser.ParseEngines(File.ReadAllText(Path.Combine(root, "catalog", "engines.json")));
        var models = ManifestParser.ParseModels(File.ReadAllText(Path.Combine(root, "catalog", "models.json")));
        Assert.True(engines.IsSuccess);
        Assert.True(models.IsSuccess);

        // 每个量化包 = 主模型 GGUF + 视觉投影 mmproj，两个地址（镜像 + 官方）齐全
        foreach (var (engineId, expectedCount, defaultModelId) in new[]
        {
            ("minicpm-ocr", 4, "minicpm-ocr-1-0-q4km"),
            ("paddleocr-vl-16", 4, "paddleocr-vl-16-gguf-q4km")
        })
        {
            var engine = engines.Value!.First(item => item.Id == engineId);
            Assert.Equal(expectedCount, engine.Models.Count);
            Assert.Equal(defaultModelId, engine.Models[0]);

            foreach (var modelId in engine.Models)
            {
                var model = models.Value!.First(item => item.ModelId == modelId);
                Assert.Equal(engineId, model.EngineId);
                Assert.Equal(2, model.Files.Count);
                Assert.Single(model.Files, file => file.Path.Contains("mmproj", StringComparison.OrdinalIgnoreCase));
                Assert.All(model.Files, file => Assert.Equal(64, file.Sha256?.Length ?? 0));
                Assert.All(model.Files, file => Assert.Equal(2, file.Urls.Count));
            }
        }
    }

    [Fact]
    public void RepositoryCatalog_Paddle18AndDocLayoutV4()
    {
        var root = FindRepositoryRoot();
        if (root is null)
        {
            return;
        }

        var engines = ManifestParser.ParseEngines(File.ReadAllText(Path.Combine(root, "catalog", "engines.json")));
        var models = ManifestParser.ParseModels(File.ReadAllText(Path.Combine(root, "catalog", "models.json")));
        Assert.True(engines.IsSuccess);
        Assert.True(models.IsSuccess);

        // PaddleOCR-VL 1.8 与 1.6 并存：复用 llama.cpp 适配器与同一个共享运行时。
        var paddle18 = engines.Value!.First(engine => engine.Id == "paddleocr-vl-18");
        Assert.Equal("paddleocr-vl-llamacpp", paddle18.Adapter);
        Assert.Equal("llama-cpp", paddle18.RuntimeId);
        Assert.False(paddle18.Auxiliary);

        var paddle18Model = models.Value!.Single(item => item.ModelId == "paddleocr-vl-18-gguf");
        Assert.Equal("paddleocr-vl-18", paddle18Model.EngineId);
        Assert.Equal(2, paddle18Model.Files.Count);
        Assert.Single(paddle18Model.Files, file => file.Path.Contains("mmproj", StringComparison.OrdinalIgnoreCase));
        Assert.All(paddle18Model.Files, file => Assert.Equal(64, file.Sha256?.Length ?? 0));
        Assert.All(paddle18Model.Files, file => Assert.Equal(2, file.Urls.Count));

        // PP-DocLayoutV4 与 V3 并存，都是辅助组件（只参与安装，不出现在引擎下拉）。
        var layout4 = engines.Value!.First(engine => engine.Id == "ppdoclayout-v4");
        Assert.True(layout4.Auxiliary);
        Assert.Equal("ppdoclayout-onnx", layout4.Adapter);

        var layout4Model = models.Value!.Single(item => item.ModelId == "ppdoclayout-v4-onnx");
        Assert.Equal("ppdoclayout-v4", layout4Model.EngineId);
        var layoutFile = Assert.Single(layout4Model.Files);
        Assert.Equal("layout.onnx", layoutFile.Path);
        Assert.Equal(64, layoutFile.Sha256?.Length ?? 0);
        Assert.Equal(2, layoutFile.Urls.Count);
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
