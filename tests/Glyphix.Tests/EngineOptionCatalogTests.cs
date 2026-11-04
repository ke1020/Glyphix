using Glyphix.Core.Domain;
using Glyphix.Media.PpOcr;
using Xunit;

namespace Glyphix.Tests;

/// <summary>引擎推理参数面板：只声明当前引擎需要调整的键，并与引擎侧覆盖共用同一套键名。</summary>
public sealed class EngineOptionCatalogTests
{
    [Theory]
    [InlineData("paddleocr-vl-llamacpp")]
    [InlineData("minicpm-ocr-llamacpp")]
    [InlineData("xiaomi-ocr-llamacpp")]
    public void ForAdapter_LlamaCppEnginesExposeSamplingAndPrompt(string adapter)
    {
        var keys = EngineOptionCatalog.ForAdapter(adapter).Select(spec => spec.Key).ToList();

        Assert.Contains("prompt", keys);
        Assert.Contains("temperature", keys);
        Assert.Contains("topP", keys);
        Assert.Contains("topK", keys);
        Assert.Contains("repeatPenalty", keys);
        Assert.Contains("maxTokens", keys);
        Assert.Contains("layoutThreshold", keys);

        // 普通用户无需调：像素边界、随机种子留在模型 meta.json
        Assert.DoesNotContain("minPixels", keys);
        Assert.DoesNotContain("maxPixels", keys);
        Assert.DoesNotContain("seed", keys);
    }

    [Fact]
    public void ForAdapter_PpOcrExposesOnlyThresholdsAndHidesSampling()
    {
        var keys = EngineOptionCatalog.ForAdapter("ppocr-onnx").Select(spec => spec.Key).ToList();

        Assert.Equal(2, keys.Count);
        Assert.Contains("detBoxThreshold", keys);
        Assert.Contains("layoutThreshold", keys);
        Assert.DoesNotContain("temperature", keys);
        Assert.DoesNotContain("prompt", keys);
        Assert.Empty(EngineOptionCatalog.ForAdapter("unknown"));
        Assert.Empty(EngineOptionCatalog.ForAdapter(null));
    }

    [Fact]
    public void SupportsRegionOptions_OnlyForLlamaCppMultiModalEngines()
    {
        Assert.True(EngineOptionCatalog.SupportsRegionOptions("paddleocr-vl-llamacpp"));
        Assert.False(EngineOptionCatalog.SupportsRegionOptions("ppocr-onnx"));
        Assert.False(EngineOptionCatalog.SupportsRegionOptions(null));
    }

    [Fact]
    public void PpOcrOptions_ApplyOverrides_ClampsAndIgnoresInvalidValues()
    {
        var options = new PpOcrOptions().ApplyOverrides(new Dictionary<string, string>
        {
            ["detBoxThreshold"] = "9",
            ["maxBoxes"] = "-3",
            ["recMaxWidth"] = "not-a-number"
        });

        Assert.Equal(0.99f, options.DetBoxThreshold);
        Assert.Equal(1, options.MaxBoxes);
        Assert.Equal(640, options.RecMaxWidth);
    }
}
