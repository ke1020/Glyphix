using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Glyphix.Media.PaddleOcrVl;
using Xunit;

namespace Glyphix.Tests;

/// <summary>结构化 JSON 输出（带 bbox/type）的版面还原：类型、坐标、阅读顺序与回落。</summary>
public sealed class PaddleOcrVlStructuredParserTests
{
    [Fact]
    public void ParseResult_MapsTypesAndKeepsCoordinates()
    {
        const string json = """
            [
              {"bbox": [10, 10, 400, 60], "type": "title_1", "text": "合同标题"},
              {"bbox": [10, 80, 900, 300], "type": "text", "text": "第一段正文"},
              {"bbox": [10, 320, 900, 600], "type": "table", "text": "| 项目 | 金额 |\n| --- | --- |\n| 服务费 | 100 |"}
            ]
            """;

        var blocks = PaddleOcrVlOutputParser.ParseResult(json, 1000, 1400);

        Assert.Equal(3, blocks.Count);
        Assert.Equal(OcrBlockKind.Title, blocks[0].Kind);
        Assert.Equal(1, blocks[0].Level);
        Assert.Equal("合同标题", blocks[0].Text);
        Assert.Equal(10, blocks[0].X, 3);
        Assert.Equal(10, blocks[0].Y, 3);
        Assert.Equal(390, blocks[0].Width, 3);
        Assert.Equal(50, blocks[0].Height, 3);

        Assert.Equal(OcrBlockKind.Text, blocks[1].Kind);
        Assert.Equal(OcrBlockKind.Table, blocks[2].Kind);
        Assert.Equal([1, 2, 3], blocks.Select(block => block.ReadingOrder!.Value));
    }

    [Fact]
    public void ParseResult_NormalizedUnitBox_ScalesToPage()
    {
        const string json = """[{"bbox": [0.1, 0.2, 0.6, 0.45], "type": "text", "text": "正文"}]""";

        var block = Assert.Single(PaddleOcrVlOutputParser.ParseResult(json, 800, 600));

        Assert.Equal(80, block.X, 3);
        Assert.Equal(120, block.Y, 3);
        Assert.Equal(400, block.Width, 3);
        Assert.Equal(150, block.Height, 3);
    }

    [Fact]
    public void ParseResult_ThousandScaleBox_ScalesOnLargePage()
    {
        const string json = """[{"bbox": [0, 0, 500, 500], "text": "正文"}]""";

        var block = Assert.Single(PaddleOcrVlOutputParser.ParseResult(json, 2000, 1000));

        Assert.Equal(1000, block.Width, 3);
        Assert.Equal(500, block.Height, 3);
    }

    [Fact]
    public void ParseResult_AcceptsNestedShapeAndObjectBox()
    {
        const string json = """
            {"blocks": [
              {"type": "heading_2", "box": {"x": 5, "y": 6, "width": 100, "height": 20}, "text": "副标题"},
              {"type": "formula", "bbox": [5, 40, 200, 90], "latex": "E = mc^2"}
            ]}
            """;

        var blocks = PaddleOcrVlOutputParser.ParseResult(json, 1000, 1400);

        Assert.Equal(2, blocks.Count);
        Assert.Equal(OcrBlockKind.Title, blocks[0].Kind);
        Assert.Equal(2, blocks[0].Level);
        Assert.Equal(5, blocks[0].X, 3);
        Assert.Equal(100, blocks[0].Width, 3);
        Assert.Equal(OcrBlockKind.Formula, blocks[1].Kind);
        Assert.Equal("E = mc^2", blocks[1].Text);
    }

    [Fact]
    public void ParseResult_CodeFencedJson_IsParsed()
    {
        const string json = """
            ```json
            [{"bbox": [0, 0, 100, 20], "type": "text", "text": "正文"}]
            ```
            """;

        var block = Assert.Single(PaddleOcrVlOutputParser.ParseResult(json, 1000, 1400));

        Assert.Equal(OcrBlockKind.Text, block.Kind);
        Assert.Equal("正文", block.Text);
    }

    [Fact]
    public void ParseResult_BlockWithoutBox_IsStackedBelowLocatedBlocks()
    {
        const string json = """
            [
              {"bbox": [0, 0, 100, 20], "type": "text", "text": "第一行"},
              {"type": "text", "text": "没有坐标"}
            ]
            """;

        var blocks = PaddleOcrVlOutputParser.ParseResult(json, 1000, 1400);

        Assert.Equal(2, blocks.Count);
        Assert.Equal(20, blocks[1].Y, 3);
        Assert.Equal(0, blocks[1].X, 3);
        Assert.Equal(1000, blocks[1].Width, 3);
    }

    [Fact]
    public void ParseResult_MarkdownOutput_FallsBackToMarkdownParser()
    {
        const string markdown = """
            # 合同标题

            第一段正文
            """;

        var blocks = PaddleOcrVlOutputParser.ParseResult(markdown, 1000, 1400);

        Assert.Equal(2, blocks.Count);
        Assert.Equal(OcrBlockKind.Title, blocks[0].Kind);
        Assert.Equal(OcrBlockKind.Text, blocks[1].Kind);
    }

    [Fact]
    public void ParseResult_JsonWithoutBlocks_FallsBackToRawText()
    {
        // 没有可识别的块时仍保留原始内容，避免整页空白
        var block = Assert.Single(PaddleOcrVlOutputParser.ParseResult("""{"page_size": [1000, 1400]}""", 1000, 1400));

        Assert.Equal(OcrBlockKind.Text, block.Kind);
        Assert.Contains("page_size", block.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void StructuredOutput_RendersHeadingsAndTablesInHtml()
    {
        const string json = """
            [
              {"bbox": [0, 0, 1000, 60], "type": "title_1", "text": "合同标题"},
              {"bbox": [0, 80, 1000, 300], "type": "table", "text": "| 项目 | 金额 |\n| --- | --- |\n| 服务费 | 100 |"}
            ]
            """;

        var blocks = PaddleOcrVlOutputParser.ParseResult(json, 1000, 1400);
        var result = new OcrResult("doc", "minicpm-ocr", "1.0.0", "zh-CN", [new OcrPage(1, 1000, 1400, blocks)], TimeSpan.Zero, null, []);

        var html = ResultHtmlRenderer.Render(result);

        Assert.Contains("<h1", html, StringComparison.Ordinal);
        Assert.Contains("合同标题", html, StringComparison.Ordinal);
        Assert.Contains("<table", html, StringComparison.Ordinal);
        Assert.DoesNotContain("bbox", html, StringComparison.Ordinal);
    }
}
