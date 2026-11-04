using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>结构化预览的 Markdown（默认视图）与其 HTML 只读渲染（规范 §5.1）。</summary>
public sealed class ResultMarkdownRendererTests
{
    private static OcrPage SamplePage() => new(
        1,
        1000,
        1400,
        [
            new OcrBlock("合同标题", 0, 0, 1000, 40, 0.99, OcrBlockKind.Title) { Level = 1 },
            new OcrBlock("第一段正文", 0, 50, 1000, 40, 0.9, OcrBlockKind.Text),
            new OcrBlock(string.Empty, 0, 0, 0, 0, null, OcrBlockKind.List) { Items = ["甲", "乙"] },
            new OcrBlock("x^2 + y^2", 0, 0, 0, 0, null, OcrBlockKind.Formula),
            new OcrBlock("var x = 1;", 0, 0, 0, 0, null, OcrBlockKind.Code),
            new OcrBlock("页脚文字", 0, 0, 0, 0, null, OcrBlockKind.Footer)
        ]);

    [Fact]
    public void RenderPage_MapsBlocksToMarkdown()
    {
        var markdown = ResultMarkdownRenderer.RenderPage(SamplePage());

        Assert.StartsWith("# 合同标题", markdown);
        Assert.Contains("第一段正文", markdown);
        Assert.Contains("- 甲", markdown);
        Assert.Contains("- 乙", markdown);
        Assert.Contains("$$", markdown);
        Assert.Contains("x^2 + y^2", markdown);
        Assert.Contains("```", markdown);
        Assert.Contains("var x = 1;", markdown);
    }

    [Fact]
    public void RenderPage_HidesAuxiliaryBlocks()
    {
        var markdown = ResultMarkdownRenderer.RenderPage(SamplePage());

        Assert.DoesNotContain("页脚文字", markdown);
    }

    [Fact]
    public void RenderPage_KeepsAuxiliaryWhenDisabled()
    {
        var markdown = ResultMarkdownRenderer.RenderPage(
            SamplePage(),
            new MarkdownRenderOptions { HideAuxiliary = false });

        Assert.Contains("> 页脚文字", markdown);
    }

    [Fact]
    public void Render_AddsPageHeadingsForMultiPageDocuments()
    {
        var page1 = SamplePage();
        var page2 = page1 with { PageNumber = 2 };
        var result = new OcrResult("t", "engine", "1.0", "zh-CN", [page1, page2], TimeSpan.Zero, null, []);

        var markdown = ResultMarkdownRenderer.Render(result);

        Assert.Contains("## 1", markdown);
        Assert.Contains("## 2", markdown);
    }

    [Fact]
    public void Render_IncludesConfidenceAndBboxCommentsWhenRequested()
    {
        var result = new OcrResult("t", "engine", "1.0", "zh-CN", [SamplePage()], TimeSpan.Zero, null, []);

        var markdown = ResultMarkdownRenderer.Render(
            result,
            new MarkdownRenderOptions { IncludeConfidence = true, IncludeCoordinates = true });

        Assert.Contains("<!-- confidence:", markdown);
        Assert.Contains("<!-- bbox:", markdown);
    }

    [Fact]
    public void Html_RendersHeadingsTablesAndCode()
    {
        const string markdown = """
            # 标题

            | 名称 | 数量 |
            | --- | --- |
            | 甲 | 1 |

            ```csharp
            var x = 1;
            ```
            """;

        var html = MarkdownHtmlRenderer.RenderFragment(markdown);

        Assert.Contains("<h1", html);
        Assert.Contains("<table>", html);
        Assert.Contains("<th>名称</th>", html);
        Assert.Contains("<td>甲</td>", html);
        Assert.Contains("language-csharp", html);
    }

    [Fact]
    public void Html_RendersFormulaBlockWithFormulaClass()
    {
        var html = MarkdownHtmlRenderer.RenderFragment("$$\nx^2 + y^2\n$$");

        Assert.Contains("class=\"block formula\"", html);
        Assert.Contains("x^2 + y^2", html);
    }

    [Fact]
    public void Html_RendersInlineFormatting()
    {
        var html = MarkdownHtmlRenderer.RenderFragment("**粗体** 与 *斜体* 与 `代码`");

        Assert.Contains("<strong>粗体</strong>", html);
        Assert.Contains("<em>斜体</em>", html);
        Assert.Contains("<code>代码</code>", html);
    }

    [Fact]
    public void Html_StripsScriptsAndEventHandlers()
    {
        const string markdown = """
            <script>alert(1)</script>

            正文
            """;

        var html = MarkdownHtmlRenderer.RenderFragment(markdown);

        Assert.DoesNotContain("<script", html);
        Assert.Contains("正文", html);
    }

    [Fact]
    public void Html_RendersEmptyPlaceholder()
    {
        Assert.Contains("empty", MarkdownHtmlRenderer.RenderFragment("  "));
    }

    [Fact]
    public void Html_EscapesRawText()
    {
        var html = MarkdownHtmlRenderer.RenderFragment("a < b && c > d");

        Assert.Contains("&lt;", html);
        Assert.Contains("&amp;", html);
    }

    [Fact]
    public void RenderPage_EmitsImageMarkdownWhenCropExists()
    {
        var page = new OcrPage(1, 1000, 1400, [
            new OcrBlock(string.Empty, 0, 0, 200, 100, null, OcrBlockKind.Image)
            {
                ImagePath = @"C:\crops\p1-2.png"
            }
        ]);

        var markdown = ResultMarkdownRenderer.RenderPage(
            page,
            new MarkdownRenderOptions { ImagePathFormatter = path => Path.GetFileName(path) });

        Assert.Contains("![](p1-2.png)", markdown);
    }

    [Fact]
    public void RenderPage_FallsBackToPlaceholderWithoutCrop()
    {
        var page = new OcrPage(1, 1000, 1400, [
            new OcrBlock(string.Empty, 0, 0, 200, 100, null, OcrBlockKind.Image)
        ]);

        Assert.Contains("> [图片]", ResultMarkdownRenderer.RenderPage(page));
    }

    [Fact]
    public void Html_InlinesLocalImagesAsDataUri()
    {
        var directory = Path.Combine(Path.GetTempPath(), "glyphix-img-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var png = Convert.FromHexString(
                "89504E470D0A1A0A0000000D49484452000000010000000108060000001F15C4890000000A49444154789C63000100000500010D0A2DB40000000049454E44AE426082");
            File.WriteAllBytes(Path.Combine(directory, "p1-2.png"), png);

            var html = MarkdownHtmlRenderer.RenderDocument("![](p1-2.png)", assetRoot: directory);

            Assert.Contains("data:image/png;base64,", html);
            Assert.DoesNotContain("src=\"p1-2.png\"", html);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Export_MarkdownMatchesPreviewRenderer()
    {
        var result = new OcrResult("t", "engine", "1.0", "zh-CN", [SamplePage()], TimeSpan.Zero, null, []);

        var exported = ExportFormatter.Format(result, new ExportOptions(false, false, true), "markdown");

        Assert.Contains("# 合同标题", exported);
        Assert.Contains("- 甲", exported);
    }
}
