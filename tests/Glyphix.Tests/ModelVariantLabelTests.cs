using Glyphix.Desktop.ViewModels;
using Xunit;

namespace Glyphix.Tests;

/// <summary>批次引擎下拉的档位短名：同一引擎的多个量化档共用 displayNameKey，只能靠模型 id 尾缀区分。</summary>
public sealed class ModelVariantLabelTests
{
    [Theory]
    [InlineData("minicpm-ocr-1-0-q4km", "Q4_K_M")]
    [InlineData("minicpm-ocr-1-0-q6k", "Q6_K")]
    [InlineData("minicpm-ocr-1-0-q8", "Q8_0")]
    [InlineData("minicpm-ocr-1-0-f16", "F16")]
    [InlineData("xiaomi-ocr-0-gguf-bf16", "BF16")]
    [InlineData("paddleocr-vl-16-gguf-Q4KM", "Q4_K_M")]
    public void FromModelId_MapsKnownQuantizationSuffix(string modelId, string expected) =>
        Assert.Equal(expected, ModelVariantLabel.FromModelId(modelId));

    [Theory]
    [InlineData("ppocr-v6-medium")]
    [InlineData("ppocr-v6-small")]
    [InlineData("ppdoclayout-v3-onnx")]
    [InlineData("")]
    [InlineData(null)]
    public void FromModelId_ReturnsNullWhenSuffixIsNotAQuantization(string? modelId) =>
        Assert.Null(ModelVariantLabel.FromModelId(modelId));
}
