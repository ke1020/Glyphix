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
          "downloadBaseUrl": "https://models.example.com/glyphix/",
          "mirrors": ["https://mirror1.example.com/glyphix/"],
          "mirrorRules": [{ "from": "https://huggingface.co/", "to": "https://hf-mirror.com/" }],
          "engines": "engines.json",
          "models": "models.json"
        }
        """;

        var result = ManifestParser.ParseCatalog(json);

        Assert.True(result.IsSuccess, Describe(result));
        Assert.Equal("engines.json", result.Value!.EnginesManifest);
        Assert.Equal("models.json", result.Value.ModelsManifest);
        Assert.Single(result.Value.Mirrors);
        var rule = Assert.Single(result.Value.MirrorRules);
        Assert.Equal("https://huggingface.co/", rule.From);
        Assert.Equal("https://hf-mirror.com/", rule.To);
    }

    [Fact]
    public void BuildMirrors_AppliesGlobalRulesToAbsoluteUrls()
    {
        MirrorRule[] rules = [new("https://huggingface.co/", "https://hf-mirror.com/")];
        string[] mirrors = ["https://mirror1.example.com/glyphix/"];

        var hf = ManifestParser.BuildMirrors(
            "https://huggingface.co/PaddlePaddle/x/resolve/main/inference.onnx",
            "https://models.example.com/glyphix/",
            mirrors,
            rules);
        Assert.Equal(["https://hf-mirror.com/PaddlePaddle/x/resolve/main/inference.onnx"], hf);

        var primary = ManifestParser.BuildMirrors(
            "https://models.example.com/glyphix/packages/a.zip",
            "https://models.example.com/glyphix/",
            mirrors,
            rules);
        Assert.Equal(["https://mirror1.example.com/glyphix/packages/a.zip"], primary);

        var external = ManifestParser.BuildMirrors(
            "https://example.com/x.zip",
            "https://models.example.com/glyphix/",
            mirrors,
            rules);
        Assert.Empty(external);
    }

    [Fact]
    public void ParseCatalog_WithoutManifestReferences_Fails()
    {
        const string json = """{ "schemaVersion": 1, "downloadBaseUrl": "https://example.com/" }""";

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
    public void ParseModels_ResolvesRelativePackageUrl()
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
                  "url": "packages/ppocr-v6-tiny/6.0.0/win-x64.zip",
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

        var result = ManifestParser.ParseModels(json, "https://models.example.com/glyphix/");

        Assert.True(result.IsSuccess, Describe(result));
        var model = Assert.Single(result.Value!);
        Assert.Equal("ppocr-v6-tiny", model.ModelId);
        var package = Assert.Single(model.Packages);
        Assert.Equal("https://models.example.com/glyphix/packages/ppocr-v6-tiny/6.0.0/win-x64.zip", package.Url);
        Assert.Equal(Sha256, package.Sha256);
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
                  "url": "https://huggingface.co/PaddlePaddle/PP-OCRv6_tiny_det_onnx/resolve/main/inference.onnx?download=true",
                  "size": 1866465
                },
                {
                  "path": "keys.txt",
                  "url": "inference.yml",
                  "size": 56934,
                  "transform": "paddle-charset"
                }
              ]
            }
          ]
        }
        """;

        MirrorRule[] rules = [new("https://huggingface.co/", "https://hf-mirror.com/")];
        var result = ManifestParser.ParseModels(json, "https://mirror.example.com/glyphix/", null, rules);

        Assert.True(result.IsSuccess, Describe(result));
        var model = Assert.Single(result.Value!);
        Assert.Empty(model.Packages);
        Assert.Equal(2, model.Files.Count);

        var det = model.Files[0];
        Assert.Equal("det.onnx", det.Path);
        Assert.Equal(1866465, det.Size);
        Assert.Null(det.Sha256);
        Assert.Equal(
            ["https://hf-mirror.com/PaddlePaddle/PP-OCRv6_tiny_det_onnx/resolve/main/inference.onnx?download=true"],
            det.Mirrors);

        var charset = model.Files[1];
        Assert.True(charset.IsPaddleCharset);
        Assert.Equal("https://mirror.example.com/glyphix/inference.yml", charset.Url);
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
              "files": [{ "path": "../evil.onnx", "url": "https://example.com/a.onnx" }]
            }
          ]
        }
        """;

        var result = ManifestParser.ParseModels(json);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, error => error.Detail == "files[].path");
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
