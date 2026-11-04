using Glyphix.Media.PaddleOcrVl;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 引擎只返回 Markdown、没有坐标时的版面估算：不能一句一块（几百条整页宽横条），
/// 也不能让估算高度溢出页面。
/// </summary>
public sealed class PaddleOcrVlLayoutEstimateTests
{
    [Fact]
    public void Parse_NoBlankLines_MergesSentencesIntoParagraphs()
    {
        // 10 句、每句约 25 字，整篇没有空行（PaddleOCR-VL 的典型输出）
        var text = string.Concat(Enumerable.Range(1, 10)
            .Select(index => $"这是第{index}句识别出来的正文内容，长度大约二十五字左右。"));

        var blocks = PaddleOcrVlOutputParser.Parse(text, 1000, 1400);

        Assert.NotEmpty(blocks);
        // 一句一块会产生 10 个块；按段落合并后应明显更少
        Assert.True(blocks.Count < 10, $"期望合并成段落，实际 {blocks.Count} 个块");
        Assert.Contains(blocks, block => block.Text.Length > 60);
    }

    [Fact]
    public void Parse_ManyBlocks_FitInsidePageHeight()
    {
        var text = string.Join(
            "\n\n",
            Enumerable.Range(1, 200).Select(index => $"第 {index} 段正文内容。"));

        var blocks = PaddleOcrVlOutputParser.Parse(text, 874, 1147);

        Assert.True(blocks.Count > 100);
        Assert.All(blocks, block =>
        {
            Assert.True(block.Y >= 0);
            Assert.True(block.Height >= 1);
            Assert.True(block.Y + block.Height <= 1147, $"块越出页面：y={block.Y} h={block.Height}");
            Assert.Equal(874, block.Width);
        });

        // Y 严格递增，最后一块贴到页面底部
        for (var index = 1; index < blocks.Count; index++)
        {
            Assert.True(blocks[index].Y > blocks[index - 1].Y);
        }

        var last = blocks[^1];
        Assert.Equal(1147, last.Y + last.Height);
    }

    [Fact]
    public void Parse_FewBlocks_KeepsNaturalHeight()
    {
        const string markdown = "# 标题\n\n一段正文\n\n| a | b |\n| --- | --- |\n| 1 | 2 |";

        var blocks = PaddleOcrVlOutputParser.Parse(markdown, 1000, 1400);

        // 内容远小于页面：不做拉伸，块高仍是行数 × 行高
        Assert.All(blocks, block => Assert.Equal(
            PaddleOcrVlOutputParser.LineHeight * Math.Max(1, block.Text.Count(c => c == '\n') + 1),
            block.Height));
    }
}
