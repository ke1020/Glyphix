using Glyphix.Media.Orientation;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 方向分类输出归一化：PaddleOCR 的 doc_ori 导出在图内已做 softmax，输出本身就是概率；
/// 再套一次 softmax 会把 0.92 压到 0.45，使「转正后 P(0) ≥ 0.5」恒不成立、方向分类静默失效。
/// </summary>
public sealed class DocOrientationClassifierTests
{
    [Fact]
    public void ToProbabilities_AlreadySoftmaxedOutput_KeepsValues()
    {
        var probabilities = DocOrientationClassifier.ToProbabilities([0.924f, 0.025f, 0.026f, 0.026f]);

        Assert.Equal(0.924f, probabilities[0], 3);
        Assert.Equal(1f, probabilities.Sum(), 2);
    }

    [Fact]
    public void ToProbabilities_RawLogits_AreSoftmaxed()
    {
        var probabilities = DocOrientationClassifier.ToProbabilities([12.5f, -3f, 1f, 0f]);

        Assert.Equal(1f, probabilities.Sum(), 3);
        Assert.Equal(0, Array.IndexOf(probabilities, probabilities.Max()));
        Assert.True(probabilities[0] > 0.99f);
    }

    [Fact]
    public void ToProbabilities_NegativeValues_AreTreatedAsLogits()
    {
        var probabilities = DocOrientationClassifier.ToProbabilities([-1f, -1f, -1f, -1f]);

        Assert.All(probabilities, value => Assert.Equal(0.25f, value, 4));
    }
}
