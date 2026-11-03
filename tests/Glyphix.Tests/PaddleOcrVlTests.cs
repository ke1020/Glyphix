using Glyphix.Core.Domain;
using Glyphix.Media.LlamaCpp;
using Glyphix.Media.PaddleOcrVl;
using Xunit;

namespace Glyphix.Tests;

/// <summary>PaddleOCR-VL 接入中不依赖模型权重与 llama-server 的部分（解析、参数、定位）。</summary>
public sealed class PaddleOcrVlTests
{
    [Fact]
    public void Parse_SplitsTitleParagraphTableAndFormula()
    {
        const string markdown = """
            # 合同标题

            第一段正文
            第二行正文

            | 项目 | 金额 |
            | --- | --- |
            | 服务费 | 100 |

            $$
            E = mc^2
            $$
            """;

        var blocks = PaddleOcrVlOutputParser.Parse(markdown, 1000, 1400);

        Assert.Equal(4, blocks.Count);
        Assert.Equal(OcrBlockKind.Title, blocks[0].Kind);
        Assert.Equal("合同标题", blocks[0].Text);
        Assert.Equal(OcrBlockKind.Text, blocks[1].Kind);
        Assert.Contains("第二行正文", blocks[1].Text, StringComparison.Ordinal);
        Assert.Equal(OcrBlockKind.Table, blocks[2].Kind);
        Assert.DoesNotContain("---", blocks[2].Text, StringComparison.Ordinal);
        Assert.Equal(OcrBlockKind.Formula, blocks[3].Kind);
        Assert.Contains("E = mc^2", blocks[3].Text, StringComparison.Ordinal);

        // 版面按阅读顺序纵向堆叠，后一块的 Y 必须大于前一块
        Assert.True(blocks[1].Y > blocks[0].Y);
        Assert.True(blocks[2].Y > blocks[1].Y);
        Assert.True(blocks[3].Y > blocks[2].Y);
    }

    [Fact]
    public void Parse_EmptyOutput_ReturnsNoBlocks()
    {
        Assert.Empty(PaddleOcrVlOutputParser.Parse(null, 1000, 1000));
        Assert.Empty(PaddleOcrVlOutputParser.Parse("   \n\n", 1000, 1000));
    }

    [Fact]
    public void Parse_SingleLineFormula_StaysOneBlock()
    {
        var blocks = PaddleOcrVlOutputParser.Parse("$$x^2$$", 800, 600);

        var block = Assert.Single(blocks);
        Assert.Equal(OcrBlockKind.Formula, block.Kind);
        Assert.Equal("$$x^2$$", block.Text);
    }

    [Fact]
    public void Arguments_IncludeProjectorGreedyDecodingAndPort()
    {
        var arguments = LlamaServerArguments.Build(
            "model.gguf",
            "mmproj.gguf",
            8123,
            new LlamaServerOptions { ContextSize = 4096, GpuLayers = 0, Threads = 4 });

        var list = arguments.ToList();
        Assert.Equal("model.gguf", list[list.IndexOf("-m") + 1]);
        Assert.Equal("mmproj.gguf", list[list.IndexOf("--mmproj") + 1]);
        Assert.Equal("8123", list[list.IndexOf("--port") + 1]);
        Assert.Equal("0", list[list.IndexOf("--temp") + 1]);
        Assert.Equal("4096", list[list.IndexOf("-c") + 1]);
        Assert.Equal("0", list[list.IndexOf("-ngl") + 1]);
        Assert.Equal("4", list[list.IndexOf("-t") + 1]);
        Assert.Equal(LlamaServerArguments.LoopbackHost, list[list.IndexOf("--host") + 1]);
    }

    [Fact]
    public void Arguments_AppendExtraArgs()
    {
        var arguments = LlamaServerArguments.Build(
            "model.gguf",
            "mmproj.gguf",
            9000,
            new LlamaServerOptions { ExtraArgs = ["--no-warmup"] });

        Assert.Contains("--no-warmup", arguments);
    }

    [Fact]
    public void ExtractContent_ReadsMessageContent()
    {
        const string json = """
            {"choices":[{"message":{"role":"assistant","content":"# 标题\n正文"}}]}
            """;

        Assert.Equal("# 标题\n正文", PaddleOcrVlClient.ExtractContent(json));
    }

    [Fact]
    public void ExtractContent_JoinsContentParts()
    {
        const string json = """
            {"choices":[{"message":{"content":[{"type":"text","text":"第一段"},{"type":"text","text":"第二段"}]}}]}
            """;

        Assert.Equal("第一段第二段", PaddleOcrVlClient.ExtractContent(json));
    }

    [Fact]
    public void ExtractContent_InvalidJson_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, PaddleOcrVlClient.ExtractContent("not json"));
        Assert.Equal(string.Empty, PaddleOcrVlClient.ExtractContent(string.Empty));
        Assert.Equal(string.Empty, PaddleOcrVlClient.ExtractContent("""{"choices":[]}"""));
    }

    [Fact]
    public void FitWithin_RespectsPixelBudgetAndAspectRatio()
    {
        var (width, height) = PaddleOcrVlImage.FitWithin(6000, 4000, 1_003_520);

        Assert.True((long)width * height <= 1_003_520, $"{width}x{height} 超过像素上限");
        Assert.InRange((double)width / height, 1.49, 1.51);

        var unchanged = PaddleOcrVlImage.FitWithin(800, 600, 1_003_520);
        Assert.Equal((800, 600), unchanged);
    }

    [Fact]
    public void ModelLocator_FindsModelAndProjectorInVersionDirectory()
    {
        var root = CreateTempDirectory();
        try
        {
            var versionDirectory = Path.Combine(root, "paddleocr-vl-16", "paddleocr-vl-16-gguf", "1.6.0");
            Directory.CreateDirectory(versionDirectory);
            File.WriteAllBytes(Path.Combine(versionDirectory, "PaddleOCR-VL-1.6-GGUF.gguf"), new byte[4096]);
            File.WriteAllBytes(Path.Combine(versionDirectory, "PaddleOCR-VL-1.6-GGUF-mmproj.gguf"), new byte[1024]);

            var files = PaddleOcrVlModelLocator.Resolve(root, CreateEngineDescriptor());

            Assert.NotNull(files);
            Assert.Equal("PaddleOCR-VL-1.6-GGUF.gguf", Path.GetFileName(files!.ModelPath));
            Assert.Equal("PaddleOCR-VL-1.6-GGUF-mmproj.gguf", Path.GetFileName(files.ProjectorPath));
            Assert.Equal(versionDirectory, files.Directory);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ModelLocator_MissingProjector_ReturnsNull()
    {
        var root = CreateTempDirectory();
        try
        {
            var directory = Path.Combine(root, "paddleocr-vl-16", "paddleocr-vl-16-gguf", "1.6.0");
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, "PaddleOCR-VL-1.6-GGUF.gguf"), new byte[2048]);

            Assert.Null(PaddleOcrVlModelLocator.Resolve(root, CreateEngineDescriptor()));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Options_LoadClampsOutOfRangeValues()
    {
        var root = CreateTempDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(root, "paddleocr-vl.meta.json"),
                """{"contextSize": 1, "maxImagePixels": 1, "prompt": "  ", "gpuLayers": -5}""");

            var options = LlamaServerOptions.Load(
                root,
                "paddleocr-vl.meta.json",
                new LlamaServerOptions { Alias = "paddleocr-vl", Prompt = "OCR:" });

            Assert.Equal(2048, options.ContextSize);
            Assert.Equal(65_536, options.MaxImagePixels);
            Assert.Equal(0, options.GpuLayers);
            // 文件里 prompt 为空白 → 沿用引擎默认提示词
            Assert.Equal("OCR:", options.Prompt);
            // 文件里没写 alias → 沿用引擎别名
            Assert.Equal("paddleocr-vl", options.Alias);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Options_MissingFile_ReturnsDefaults()
    {
        var root = CreateTempDirectory();
        try
        {
            var options = LlamaServerOptions.Load(
                root,
                "minicpm-ocr.meta.json",
                new LlamaServerOptions { Alias = "minicpm-ocr", Prompt = "OCR:" });

            Assert.Equal("OCR:", options.Prompt);
            Assert.Equal("minicpm-ocr", options.Alias);
            Assert.Equal(1_003_520, options.MaxImagePixels);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Arguments_ForJinjaRuntime_AddAliasJinjaAndReasoningOff()
    {
        var arguments = LlamaServerArguments.Build(
            "model.gguf",
            "mmproj.gguf",
            18499,
            new LlamaServerOptions
            {
                Alias = "minicpm-ocr",
                EnableJinja = true,
                DisableReasoning = true
            });

        var list = arguments.ToList();
        Assert.Equal("minicpm-ocr", list[list.IndexOf("--alias") + 1]);
        Assert.Contains("--jinja", list);
        Assert.Equal("off", list[list.IndexOf("--reasoning") + 1]);
    }

    [Fact]
    public void Arguments_DefaultRuntime_OmitsJinjaAndReasoning()
    {
        var arguments = LlamaServerArguments.Build(
            "model.gguf",
            "mmproj.gguf",
            8080,
            new LlamaServerOptions { Alias = "paddleocr-vl" });

        Assert.DoesNotContain("--jinja", arguments);
        Assert.DoesNotContain("--reasoning", arguments);
        Assert.Equal("paddleocr-vl", arguments[arguments.ToList().IndexOf("--alias") + 1]);
    }

    [Fact]
    public void ServerLocator_PrefersExplicitPath()
    {
        var root = CreateTempDirectory();
        try
        {
            var executable = Path.Combine(root, LlamaServerLocator.ExecutableName);
            File.WriteAllBytes(executable, [0]);

            var resolved = LlamaServerLocator.Resolve(executable, null, root);

            Assert.Equal(Path.GetFullPath(executable), resolved);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static EngineDescriptor CreateEngineDescriptor()
    {
        var model = new ModelDescriptor(
            "paddleocr-vl-16-gguf",
            "paddleocr-vl-16",
            "1.6.0",
            0,
            string.Empty,
            string.Empty,
            ["zh-CN", "en-US"],
            new ModelRequirements(0, false, null, null),
            ["win-x64"]);

        return new EngineDescriptor(
            "paddleocr-vl-16",
            "Engine.PaddleOcrVl.Name",
            "1.6.0",
            EngineCapability.PrintedText | EngineCapability.MultiLanguage,
            [model],
            EngineRuntimeKind.QuantizedLlm,
            ["win-x64"])
        {
            Adapter = "paddleocr-vl-llamacpp"
        };
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "glyphix-pvl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
