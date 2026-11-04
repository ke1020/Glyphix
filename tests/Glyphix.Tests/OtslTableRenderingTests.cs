using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>表格块从 IR 到两种 HTML 出口（结构化渲染 / Markdown→HTML）都要是真正的表格。</summary>
public sealed class OtslTableRenderingTests
{
    private const string Table = "| a | b |\n| --- | --- |\n| c | d |";

    [Fact]
    public void StructuredHtml_RendersTableBlock()
    {
        var html = ResultHtmlRenderer.Render(Result(Table));

        Assert.Contains("<table", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<th>a</th>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<td>c</td>", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MarkdownToHtml_RendersPipeTable()
    {
        var markdown = ResultMarkdownRenderer.RenderPage(Page(Table));
        var html = MarkdownHtmlRenderer.RenderFragment(markdown);

        Assert.Contains("<table", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<th>a</th>", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OtslOutput_EndToEnd_MarkdownAndHtmlAreTables()
    {
        const string output = """
            <otsl>
            <fcel>a<fcel>b<nl>
            <fcel>c<fcel>d<nl>
            </otsl>
            """;

        var blocks = Glyphix.Media.PaddleOcrVl.PaddleOcrVlOutputParser.Parse(output, 1000, 1400);
        var page = new OcrPage(1, 1000, 1400, blocks);

        var markdown = ResultMarkdownRenderer.RenderPage(page);
        Assert.DoesNotContain("otsl", markdown, StringComparison.OrdinalIgnoreCase);

        var html = MarkdownHtmlRenderer.RenderFragment(markdown);
        Assert.Contains("<table", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<th>b</th>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<td>d</td>", html, StringComparison.OrdinalIgnoreCase);
    }

    private static OcrPage Page(string text) => new(
        1,
        1000,
        1000,
        [new OcrBlock(text, 0, 0, 1000, 100, null, OcrBlockKind.Table)]);

    private static OcrResult Result(string text) => new(
        "task",
        "engine",
        "1.0.0",
        "auto",
        [Page(text)],
        TimeSpan.Zero,
        null,
        []);
}
