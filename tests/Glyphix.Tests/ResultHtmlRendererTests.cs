using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>HTML 预览渲染：自包含文档、转义、表格转换与低置信度高亮。</summary>
public sealed class ResultHtmlRendererTests
{
    [Fact]
    public void Render_ProducesSelfContainedDocument()
    {
        var html = ResultHtmlRenderer.Render(Result(Page(1, Block("合同标题", OcrBlockKind.Title))), new HtmlRenderOptions
        {
            Title = "demo.png",
            PageLabelFormat = "第 {0} 页"
        });

        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
        Assert.Contains("<meta charset=\"utf-8\" />", html, StringComparison.Ordinal);
        Assert.Contains("<title>demo.png</title>", html, StringComparison.Ordinal);
        Assert.Contains("第 1 页", html, StringComparison.Ordinal);
        Assert.Contains("合同标题", html, StringComparison.Ordinal);
        // 不允许依赖外部资源（原生 WebView 不联网也能完整渲染）
        Assert.DoesNotContain("<script", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_EscapesMarkupInBlocks()
    {
        var html = ResultHtmlRenderer.Render(Result(Page(1, Block("<img src=x onerror=alert(1)>", OcrBlockKind.Text))));

        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img src=x", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_EmitsOneSectionPerPage()
    {
        var html = ResultHtmlRenderer.Render(Result(
            Page(1, Block("第一页", OcrBlockKind.Text)),
            Page(2, Block("第二页", OcrBlockKind.Text))));

        Assert.Contains("data-page=\"1\"", html, StringComparison.Ordinal);
        Assert.Contains("data-page=\"2\"", html, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(html, "<section class=\"page\""));
    }

    [Fact]
    public void Render_ConvertsPipeTableToHtmlTable()
    {
        const string table = """
            | 项目 | 金额 |
            | --- | --- |
            | 服务费 | 100 |
            """;

        var html = ResultHtmlRenderer.Render(Result(Page(1, new OcrBlock(table, 0, 0, 100, 20, 0.99, OcrBlockKind.Table))));

        Assert.Contains("<table class=\"block table\"", html, StringComparison.Ordinal);
        Assert.Contains("<th>项目</th>", html, StringComparison.Ordinal);
        Assert.Contains("<td>服务费</td>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<td>---</td>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_HighlightsLowConfidenceBlocks()
    {
        var html = ResultHtmlRenderer.Render(
            Result(Page(1, new OcrBlock("模糊文字", 0, 0, 10, 10, 0.42, OcrBlockKind.Text))),
            new HtmlRenderOptions { LowConfidenceTitleFormat = "conf:{0}" });

        Assert.Contains("class=\"block text low\"", html, StringComparison.Ordinal);
        Assert.Contains("data-confidence=\"0.42\"", html, StringComparison.Ordinal);
        Assert.Contains("title=\"conf:", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_ForcedThemeOverridesSystemPreference()
    {
        var dark = ResultHtmlRenderer.Render(Result(), new HtmlRenderOptions { Theme = HtmlPreviewTheme.Dark });
        var light = ResultHtmlRenderer.Render(Result(), new HtmlRenderOptions { Theme = HtmlPreviewTheme.Light });
        var system = ResultHtmlRenderer.Render(Result());

        Assert.Contains("<html lang=\"zh\" data-theme=\"dark\">", dark, StringComparison.Ordinal);
        Assert.Contains("<html lang=\"zh\" data-theme=\"light\">", light, StringComparison.Ordinal);
        Assert.Contains("<html lang=\"zh\">", system, StringComparison.Ordinal);
        Assert.Contains("html[data-theme=\"dark\"]", dark, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_FollowsReadingOrderInsteadOfListOrder()
    {
        var first = new OcrBlock("第二栏", 600, 0, 200, 20, 0.99, OcrBlockKind.Text) { ReadingOrder = 3 };
        var second = new OcrBlock("第一栏", 0, 0, 200, 20, 0.99, OcrBlockKind.Text) { ReadingOrder = 1 };

        var html = ResultHtmlRenderer.Render(Result(Page(1, first, second)));

        Assert.True(
            html.IndexOf("第一栏", StringComparison.Ordinal) < html.IndexOf("第二栏", StringComparison.Ordinal),
            "readingOrder 小的块必须先生成");
        // block id 仍用原始下标，保证跨视图可定位
        Assert.Contains("id=\"b1_1\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_MapsTitleLevelToListAndCode()
    {
        var title = new OcrBlock("大标题", 0, 0, 300, 30, 0.99, OcrBlockKind.Title) { Level = 1 };
        var list = new OcrBlock("-", 0, 40, 300, 60, 0.99, OcrBlockKind.List) { Items = ["甲", "乙"] };
        var code = new OcrBlock("var x = 1;", 0, 120, 300, 40, 0.99, OcrBlockKind.Code);

        var html = ResultHtmlRenderer.Render(Result(Page(1, title, list, code)));

        Assert.Contains("<h1 ", html, StringComparison.Ordinal);
        Assert.Contains("level-1", html, StringComparison.Ordinal);
        Assert.Contains("<ul ", html, StringComparison.Ordinal);
        Assert.Contains("<li>甲</li>", html, StringComparison.Ordinal);
        Assert.Contains("<pre class=\"block code", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_HidesAuxiliaryBlocksByDefault()
    {
        var header = new OcrBlock("页眉文字", 0, 0, 300, 20, 0.99, OcrBlockKind.Header);
        var body = Block("正文", OcrBlockKind.Text);

        var hidden = ResultHtmlRenderer.Render(Result(Page(1, header, body)));
        var shown = ResultHtmlRenderer.Render(
            Result(Page(1, header, body)),
            new HtmlRenderOptions { HideAuxiliary = false });

        Assert.DoesNotContain("页眉文字", hidden, StringComparison.Ordinal);
        Assert.Contains("block aux", shown, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_MarksUncertainAndActiveBlocks()
    {
        var block = new OcrBlock("可能错字", 0, 0, 100, 20, 0.99, OcrBlockKind.Text) { Uncertain = true };

        var html = ResultHtmlRenderer.Render(
            Result(Page(1, block)),
            new HtmlRenderOptions { ActiveBlockId = ResultHtmlRenderer.BlockId(1, 0) });

        Assert.Contains("uncertain", html, StringComparison.Ordinal);
        Assert.Contains("class=\"flag\"", html, StringComparison.Ordinal);
        Assert.Contains(" active", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_LargeTextBlockGetsParagraphsAndInlineMarkdown()
    {
        var block = new OcrBlock("**粗体**与`代码`\n\n第二段文字", 0, 0, 100, 40, 0.99, OcrBlockKind.Text);

        var html = ResultHtmlRenderer.Render(Result(Page(1, block)));

        Assert.Contains("<strong>粗体</strong>", html, StringComparison.Ordinal);
        Assert.Contains("<code>代码</code>", html, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(html, "<p>"));
    }

    [Fact]
    public void Render_WithoutPages_StaysValid()
    {
        var html = ResultHtmlRenderer.Render(Result());

        Assert.Contains("<main class=\"document\">", html, StringComparison.Ordinal);
        Assert.Contains("</html>", html, StringComparison.Ordinal);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static OcrBlock Block(string text, OcrBlockKind kind) =>
        new(text, 0, 0, 100, 20, 0.99, kind);

    private static OcrPage Page(int number, params OcrBlock[] blocks) =>
        new(number, 1240, 1754, blocks);

    private static OcrResult Result(params OcrPage[] pages) =>
        new("task-1", "demo-engine", "1.0.0", "zh-CN", pages, TimeSpan.FromSeconds(1.5), 0.93, []);
}
