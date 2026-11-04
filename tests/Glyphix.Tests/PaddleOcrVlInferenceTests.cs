using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Glyphix.Media.LlamaCpp;
using Glyphix.Media.PaddleOcrVl;
using Xunit;

namespace Glyphix.Tests;

/// <summary>任务队列「引擎推理参数」：批次级覆盖如何落到请求体与模型选项。</summary>
public sealed class PaddleOcrVlInferenceTests
{
    [Fact]
    public void ApplyOverrides_UsesBatchValues()
    {
        var request = new PaddleOcrVlRequest
        {
            Model = "minicpm-ocr",
            Prompt = "Text Recognition:",
            Temperature = 0.01,
            TopP = 0.001,
            TopK = 1,
            RepeatPenalty = 1.0,
            MaxTokens = 2048
        };

        var overridden = request.ApplyOverrides(new Dictionary<string, string>
        {
            ["prompt"] = "Recognition: Table in HTML format",
            ["temperature"] = "0.7",
            ["topP"] = "0.8",
            ["topK"] = "40",
            ["repeatPenalty"] = "1.2",
            ["maxTokens"] = "4096"
        });

        Assert.Equal("Recognition: Table in HTML format", overridden.Prompt);
        Assert.Equal(0.7, overridden.Temperature, 6);
        Assert.Equal(0.8, overridden.TopP, 6);
        Assert.Equal(40, overridden.TopK);
        Assert.Equal(1.2, overridden.RepeatPenalty, 6);
        Assert.Equal(4096, overridden.MaxTokens);
    }

    [Fact]
    public void ApplyOverrides_IgnoresInvalidAndEmptyValues()
    {
        var request = new PaddleOcrVlRequest { Model = "m", Temperature = 0.01, TopP = 0.001, TopK = 1, MaxTokens = 2048 };

        var overridden = request.ApplyOverrides(new Dictionary<string, string>
        {
            ["temperature"] = "abc",
            ["topP"] = "   ",
            ["topK"] = "99999",
            ["maxTokens"] = "-5"
        });

        Assert.Equal(0.01, overridden.Temperature, 6);
        Assert.Equal(0.001, overridden.TopP, 6);
        Assert.Equal(1024, overridden.TopK);   // 上限 1024
        Assert.Equal(64, overridden.MaxTokens); // 下限 64
    }

    [Fact]
    public void ApplyOverrides_WithoutOptions_KeepsOriginal()
    {
        var request = new PaddleOcrVlRequest { Model = "m", Temperature = 0.25 };

        Assert.Equal(0.25, request.ApplyOverrides(null).Temperature, 6);
        Assert.Equal(0.25, request.ApplyOverrides(new Dictionary<string, string>()).Temperature, 6);
    }

    [Fact]
    public void Payload_IncludesTopKOnlyWhenSet()
    {
        var request = new PaddleOcrVlRequest { Model = "minicpm-ocr", TopK = 1, TopP = 0.001, Temperature = 0.01 };

        var payload = PaddleOcrVlClient.BuildPayload(request, []);
        Assert.Contains("\"top_k\":1", payload, StringComparison.Ordinal);
        Assert.Contains("\"top_p\":0.001", payload, StringComparison.Ordinal);
        Assert.Contains("\"temperature\":0.01", payload, StringComparison.Ordinal);

        var without = PaddleOcrVlClient.BuildPayload(request with { TopK = 0 }, []);
        Assert.DoesNotContain("top_k", without, StringComparison.Ordinal);
    }

    [Fact]
    public void Options_LoadKeepsOfficialRecommendedValues()
    {
        var root = Path.Combine(Path.GetTempPath(), "glyphix-inf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(
                Path.Combine(root, "minicpm-ocr.meta.json"),
                """{"temperature": 0.01, "topP": 0.001, "topK": 1, "maxTokens": 2048}""");

            var options = LlamaServerOptions.Load(root, "minicpm-ocr.meta.json", new LlamaServerOptions());

            Assert.Equal(0.01, options.Temperature, 6);
            Assert.Equal(0.001, options.TopP, 6);
            Assert.Equal(1, options.TopK);
            Assert.Equal(2048, options.MaxTokens);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MergeService_PassesBatchEngineOptionsThrough()
    {
        var merge = new ParameterMergeService();

        var effective = merge.Merge(
            new OcrParameterOverride(),
            new OcrParameterOverride(),
            null,
            null,
            applicationEngineOptions: new Dictionary<string, string> { ["temperature"] = "0.01" },
            batchEngineOptions: new Dictionary<string, string> { ["temperature"] = "0.5", ["maxTokens"] = "2048" });

        Assert.Equal("0.5", effective.EngineOptions["temperature"]);
        Assert.Equal("2048", effective.EngineOptions["maxTokens"]);
    }

    [Fact]
    public void MergeService_BatchPreserveLayoutOverridesEngineDefault()
    {
        var merge = new ParameterMergeService();

        // 清单里各引擎默认 preserveLayout=true；批次关掉必须能盖过它
        var effective = merge.Merge(
            new OcrParameterOverride(PreserveLayout: true),
            new OcrParameterOverride(PreserveLayout: true),
            new OcrParameterOverride(PreserveLayout: false),
            null);

        Assert.False(effective.PreserveLayout);
    }
}
