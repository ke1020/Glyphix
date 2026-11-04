using Glyphix.Core.Domain;
using Glyphix.Media.PaddleOcrVl;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 模型只吐「一大段文本」时的结构化兜底（规范 §5.1 需要标题/段落/列表/代码）。
/// </summary>
public sealed class PaddleOcrVlParserStructureTests
{
    [Fact]
    public void Parse_ShortSentencesWithoutBlankLines_MergeIntoOneParagraph()
    {
        const string text = "第一句话结束。\n第二句话结束。\n第三句话结束。";

        var blocks = PaddleOcrVlOutputParser.Parse(text, 1000, 1400);

        // 没有空行时不再「一句一块」：短句合并成一段，避免几百个整页宽块
        var block = Assert.Single(blocks);
        Assert.Equal(OcrBlockKind.Text, block.Kind);
        Assert.Contains("第一句话结束", block.Text, StringComparison.Ordinal);
        Assert.Contains("第三句话结束", block.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_LongRunWithoutBlankLines_SplitsAtSentenceEnd()
    {
        const string sentence = "这一句用来把段落撑到阈值以上，长度足够触发按句切分。";
        var text = string.Join('\n', Enumerable.Repeat(sentence, 8));

        var blocks = PaddleOcrVlOutputParser.Parse(text, 1000, 1400);

        Assert.True(blocks.Count >= 2, $"长段落应在句子边界断开，实际 {blocks.Count} 个块");
        Assert.All(blocks, block => Assert.Equal(OcrBlockKind.Text, block.Kind));
        Assert.True(blocks[1].Y > blocks[0].Y);
    }

    [Fact]
    public void Parse_ContinuationLine_StaysInSameParagraph()
    {
        const string text = "这一行没有结束，\n接着写完整句话。\n下一段开始。";

        var blocks = PaddleOcrVlOutputParser.Parse(text, 1000, 1400);

        var block = Assert.Single(blocks);
        Assert.Contains("接着写完整句话", block.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_DetectsListBlock()
    {
        const string text = "- 第一项\n- 第二项\n- 第三项";

        var blocks = PaddleOcrVlOutputParser.Parse(text, 1000, 1400);

        var block = Assert.Single(blocks);
        Assert.Equal(OcrBlockKind.List, block.Kind);
        Assert.Equal(3, block.Items?.Count);
        Assert.Equal("- 第一项", block.Items![0]);
    }

    [Fact]
    public void Parse_DetectsCodeFenceAndHeadingLevel()
    {
        const string text = "## 小节标题\n\n```csharp\nvar x = 1;\n```";

        var blocks = PaddleOcrVlOutputParser.Parse(text, 1000, 1400);

        Assert.Equal(2, blocks.Count);
        Assert.Equal(OcrBlockKind.Title, blocks[0].Kind);
        Assert.Equal(2, blocks[0].Level);
        Assert.Equal(OcrBlockKind.Code, blocks[1].Kind);
        Assert.Equal("var x = 1;", blocks[1].Text);
    }
}
