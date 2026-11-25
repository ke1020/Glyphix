using Glyphix.Core.Manifests;
using Xunit;

namespace Glyphix.Tests;

/// <summary>合并后的三份清单（catalog / engines / models）解析测试。</summary>
public sealed class ManifestParserTests
{
    private const string Sha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void ParseCatalog_ReadsSingleFileReferences()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "engines": "engines.json",
          "models": "models.json"
        }
        """;

        var result = ManifestParser.ParseCatalog(json);

        Assert.True(result.IsSuccess, Describe(result));
        Assert.Equal("engines.json", result.Value!.EnginesManifest);
        Assert.Equal("models.json", result.Value.ModelsManifest);
        Assert.Null(result.Value.RuntimesManifest);
    }

    [Fact]
    public void ParseCatalog_WithoutManifestReferences_Fails()
    {
        const string json = """{ "schemaVersion": 1 }""";

        var result = ManifestParser.ParseCatalog(json);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, error => error.Detail == "engines");
    }

    [Fact]
    public void ParseEngines_SkipsInvalidEntries()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "engines": [
            {
              "schemaVersion": 1,
              "id": "ppocr-v6",
              "displayNameKey": "Engine.PpOcrV6.Name",
              "version": "6.0.0",
              "runtimeKind": "NativeCpu",
              "capabilities": ["PrintedText"],
              "supportedRids": ["win-x64"],
              "models": ["ppocr-v6-tiny"],
              "distribution": "OnDemand",
              "adapter": "ppocr-onnx"
            },
            { "schemaVersion": 1, "id": "broken" }
          ]
        }
        """;

        var result = ManifestParser.ParseEngines(json);

        Assert.True(result.IsSuccess, Describe(result));
        var engine = Assert.Single(result.Value!);
        Assert.Equal("ppocr-v6", engine.Id);
        Assert.Equal("ppocr-onnx", engine.Adapter);
        Assert.Equal(["ppocr-v6-tiny"], engine.Models);
    }

    [Fact]
    public void ParseModels_ReadsMultiplePackageUrlsInOrder()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "models": [
            {
              "schemaVersion": 1,
              "modelId": "ppocr-v6-tiny",
              "engineId": "ppocr-v6",
              "version": "6.0.0",
              "displayNameKey": "Model.PpOcrV6Tiny.Name",
              "languages": ["zh-CN"],
              "requirements": { "minimumRamBytes": 536870912 },
              "packages": [
                {
                  "rid": "win-x64",
                  "urls": [
                    "https://models.example.com/glyphix/packages/ppocr-v6-tiny/6.0.0/win-x64.zip",
                    "https://mirror.example.com/ppocr-v6-tiny/win-x64.zip"
                  ],
                  "size": 1024,
                  "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                  "format": "zip",
                  "runtime": "onnx"
                }
              ]
            }
          ]
        }
        """;

        var result = ManifestParser.ParseModels(json);

        Assert.True(result.IsSuccess, Describe(result));
        var model = Assert.Single(result.Value!);
        Assert.Equal("ppocr-v6-tiny", model.ModelId);
        var package = Assert.Single(model.Packages);
        Assert.Equal(
            [
                "https://models.example.com/glyphix/packages/ppocr-v6-tiny/6.0.0/win-x64.zip",
                "https://mirror.example.com/ppocr-v6-tiny/win-x64.zip"
            ],
            package.Urls);
        Assert.Equal(Sha256, package.Sha256);
    }

    [Fact]
    public void ParseModels_RejectsRelativePackageUrl()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "models": [
            {
              "schemaVersion": 1,
              "modelId": "ppocr-v6-tiny",
              "engineId": "ppocr-v6",
              "version": "6.0.0",
              "languages": ["zh-CN"],
              "requirements": { "minimumRamBytes": 536870912 },
              "packages": [
                {
                  "rid": "win-x64",
                  "urls": ["packages/ppocr-v6-tiny/6.0.0/win-x64.zip"],
                  "size": 1024,
                  "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                  "format": "zip",
                  "runtime": "onnx"
                }
              ]
            }
          ]
        }
        """;

        var result = ManifestParser.ParseModels(json);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, error => error.MessageKey == "Catalog.Error.InvalidUrl");
    }

    [Fact]
    public void ParseModels_ReadsFileListForOnDemandModel()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "models": [
            {
              "schemaVersion": 1,
              "modelId": "ppocr-v6-tiny",
              "engineId": "ppocr-v6",
              "version": "6.0.0",
              "languages": ["zh-CN"],
              "requirements": { "minimumRamBytes": 536870912 },
              "files": [
                {
                  "path": "det.onnx",
                  "urls": [
                    "https://huggingface.co/PaddlePaddle/PP-OCRv6_tiny_det_onnx/resolve/main/inference.onnx?download=true",
                    "https://hf-mirror.example.com/PaddlePaddle/PP-OCRv6_tiny_det_onnx/resolve/main/inference.onnx?download=true"
                  ],
                  "size": 1866465
                },
                {
                  "path": "keys.txt",
                  "urls": ["https://models.example.com/glyphix/inference.yml"],
                  "size": 56934,
                  "transform": "paddle-charset"
                }
              ]
            }
          ]
        }
        """;

        var result = ManifestParser.ParseModels(json);

        Assert.True(result.IsSuccess, Describe(result));
        var model = Assert.Single(result.Value!);
        Assert.Empty(model.Packages);
        Assert.Equal(2, model.Files.Count);

        var det = model.Files[0];
        Assert.Equal("det.onnx", det.Path);
        Assert.Equal(1866465, det.Size);
        Assert.Null(det.Sha256);
        Assert.Equal(
            [
                "https://huggingface.co/PaddlePaddle/PP-OCRv6_tiny_det_onnx/resolve/main/inference.onnx?download=true",
                "https://hf-mirror.example.com/PaddlePaddle/PP-OCRv6_tiny_det_onnx/resolve/main/inference.onnx?download=true"
            ],
            det.Urls);

        var charset = model.Files[1];
        Assert.True(charset.IsPaddleCharset);
        Assert.Equal(["https://models.example.com/glyphix/inference.yml"], charset.Urls);
    }

    [Fact]
    public void ParseModels_ReadsBundledFlagAndKeepsItOnDescriptor()
    {
        const string engines = """
        {
          "schemaVersion": 1,
          "engines": [
            {
              "schemaVersion": 1,
              "id": "ppocr-v6",
              "displayNameKey": "Engine.Test.Name",
              "version": "6.0.0",
              "runtimeKind": "Onnx",
              "capabilities": ["PrintedText"],
              "supportedRids": ["win-x64"],
              "models": ["ppocr-v6-tiny"],
              "adapter": "paddle-ocr"
            }
          ]
        }
        """;

        const string models = """
        {
          "schemaVersion": 1,
          "models": [
            {
              "schemaVersion": 1,
              "modelId": "ppocr-v6-tiny",
              "engineId": "ppocr-v6",
              "version": "6.0.0",
              "bundled": true,
              "languages": ["zh-CN"],
              "requirements": { "minimumRamBytes": 536870912 },
              "files": [
                {
                  "path": "det.onnx",
                  "urls": ["https://huggingface.co/PaddlePaddle/PP-OCRv6_tiny_det_onnx/resolve/main/inference.onnx?download=true"],
                  "size": 1866465
                }
              ]
            }
          ]
        }
        """;

        var modelResult = ManifestParser.ParseModels(models);
        Assert.True(modelResult.IsSuccess, Describe(modelResult));
        Assert.True(Assert.Single(modelResult.Value!).Bundled);

        var engineManifest = Assert.Single(ManifestParser.ParseEngines(engines).Value!);
        var descriptor = ManifestParser.ToDescriptor(
            engineManifest,
            modelResult.Value!,
            "win-x64",
            new Dictionary<string, RuntimeComponentManifest>(StringComparer.Ordinal));

        Assert.True(Assert.Single(descriptor.Models).Bundled);
    }

    [Fact]
    public void ParseModels_ReadsLicenseFieldsAndKeepsThemOnDescriptor()
    {
        const string engines = """
        {
          "schemaVersion": 1,
          "engines": [
            {
              "schemaVersion": 1,
              "id": "ppocr-v6",
              "displayNameKey": "Engine.Test.Name",
              "version": "6.0.0",
              "runtimeKind": "Onnx",
              "capabilities": ["PrintedText"],
              "supportedRids": ["win-x64"],
              "models": ["ppocr-v6-tiny"],
              "adapter": "paddle-ocr"
            }
          ]
        }
        """;

        const string models = """
        {
          "schemaVersion": 1,
          "models": [
            {
              "schemaVersion": 1,
              "modelId": "ppocr-v6-tiny",
              "engineId": "ppocr-v6",
              "version": "6.0.0",
              "license": "Apache-2.0",
              "licenseUrl": "https://huggingface.co/PaddlePaddle/PP-OCRv6_tiny_det_onnx",
              "languages": ["zh-CN"],
              "requirements": { "minimumRamBytes": 536870912 },
              "files": [
                {
                  "path": "det.onnx",
                  "urls": ["https://huggingface.co/PaddlePaddle/PP-OCRv6_tiny_det_onnx/resolve/main/inference.onnx?download=true"],
                  "size": 1866465
                }
              ]
            }
          ]
        }
        """;

        var modelResult = ManifestParser.ParseModels(models);
        Assert.True(modelResult.IsSuccess, Describe(modelResult));
        var manifest = Assert.Single(modelResult.Value!);
        Assert.Equal("Apache-2.0", manifest.License);
        Assert.Equal("https://huggingface.co/PaddlePaddle/PP-OCRv6_tiny_det_onnx", manifest.LicenseUrl);

        var descriptor = ManifestParser.ToDescriptor(
            Assert.Single(ManifestParser.ParseEngines(engines).Value!),
            modelResult.Value!,
            "win-x64",
            new Dictionary<string, RuntimeComponentManifest>(StringComparer.Ordinal));

        var model = Assert.Single(descriptor.Models);
        Assert.Equal("Apache-2.0", model.License);
        Assert.Equal("https://huggingface.co/PaddlePaddle/PP-OCRv6_tiny_det_onnx", model.LicenseUrl);
    }

    [Fact]
    public void ParseModels_RejectsTraversalPathInFileList()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "models": [
            {
              "schemaVersion": 1,
              "modelId": "ppocr-v6-tiny",
              "engineId": "ppocr-v6",
              "version": "6.0.0",
              "languages": ["zh-CN"],
              "requirements": { "minimumRamBytes": 1 },
              "files": [{ "path": "../evil.onnx", "urls": ["https://example.com/a.onnx"] }]
            }
          ]
        }
        """;

        var result = ManifestParser.ParseModels(json);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, error => error.Detail == "files[].path");
    }

    [Fact]
    public void ParseModels_DropsInvalidUrlsFromList()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "models": [
            {
              "schemaVersion": 1,
              "modelId": "ppocr-v6-tiny",
              "engineId": "ppocr-v6",
              "version": "6.0.0",
              "languages": ["zh-CN"],
              "requirements": { "minimumRamBytes": 536870912 },
              "packages": [
                {
                  "rid": "win-x64",
                  "urls": [
                    "not-a-url",
                    "https://models.example.com/glyphix/packages/a.zip",
                    "https://models.example.com/glyphix/packages/a.zip"
                  ],
                  "size": 1024,
                  "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                  "format": "zip",
                  "runtime": "onnx"
                }
              ]
            }
          ]
        }
        """;

        var result = ManifestParser.ParseModels(json);

        Assert.True(result.IsSuccess, Describe(result));
        var package = Assert.Single(Assert.Single(result.Value!).Packages);
        // 非法项丢弃、重复项去重，仅保留可用地址
        Assert.Equal(["https://models.example.com/glyphix/packages/a.zip"], package.Urls);
    }

    [Fact]
    public void PaddleCharsetExtractor_ReadsCharacterDictBlock()
    {
        const string yaml = """
        PostProcess:
          name: CTCLabelDecode
          character_dict:
          - '!'
          - ''''
          - 中
          - ' '
        Global:
          model_name: demo
        """;

        var ok = PaddleCharsetExtractor.TryExtract(yaml, out var charset);

        Assert.True(ok);
        Assert.Equal(4, charset.Count);
        Assert.Equal("!", charset[0]);
        Assert.Equal("'", charset[1]);
        Assert.Equal("中", charset[2]);
        Assert.Equal(" ", charset[3]);
        Assert.EndsWith("\n$\n", PaddleCharsetExtractor.ToKeysFile(["a", "$"]).Replace("\r\n", "\n"));
    }

    private static string Describe<T>(ManifestResult<T> result)
        where T : class =>
        string.Join("; ", result.Errors.Select(error => $"{error.MessageKey}:{error.Detail}"));
}
