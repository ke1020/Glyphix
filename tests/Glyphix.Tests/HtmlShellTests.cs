using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>HTML 外壳的样式与脚本注入：滚动条对齐应用、预览可注入 KaTeX、导出保持无脚本。</summary>
public sealed class HtmlShellTests
{
    [Fact]
    public void Shell_StylesScrollbarToMatchApp()
    {
        var html = ResultHtmlRenderer.RenderShell("<p>x</p>");

        Assert.Contains("::-webkit-scrollbar-thumb", html, StringComparison.Ordinal);
        Assert.Contains("scrollbar-color: var(--sb-thumb) transparent", html, StringComparison.Ordinal);
        // 与应用一致：无箭头按钮
        Assert.Contains("::-webkit-scrollbar-button { display: none; }", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Shell_AppendsBodyScriptWhenProvided()
    {
        var html = ResultHtmlRenderer.RenderShell(
            "<p>x</p>",
            new HtmlRenderOptions { BodyScriptHtml = "<script>math()</script>" });

        Assert.Contains("<script>math()</script>", html, StringComparison.Ordinal);
        Assert.True(
            html.IndexOf("math()", StringComparison.Ordinal) < html.IndexOf("</body>", StringComparison.Ordinal),
            "脚本必须在 </body> 前，页面内容已解析完");
    }

    [Fact]
    public void Shell_HasNoScriptByDefault()
    {
        var html = ResultHtmlRenderer.RenderShell("<p>x</p>");

        Assert.DoesNotContain("<script", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderDocument_HonorsInlineImageBudget()
    {
        using var scope = new TempAssetRoot();
        var image = scope.WriteImage("p1-0.png", 4_000);
        var markdown = "![](p1-0.png)";

        var shrunk = MarkdownHtmlRenderer.RenderDocument(
            markdown,
            new HtmlRenderOptions { InlineImageBudget = 0 },
            scope.Root);

        Assert.DoesNotContain("data:image/png;base64", shrunk, StringComparison.Ordinal);
        Assert.True(new FileInfo(image).Length > 0);
    }

    private sealed class TempAssetRoot : IDisposable
    {
        public TempAssetRoot() => Directory.CreateDirectory(Root);

        public string Root { get; } = Path.Combine(Path.GetTempPath(), $"glyphix-html-{Guid.NewGuid():N}");

        public string WriteImage(string name, int bytes)
        {
            var path = Path.Combine(Root, name);
            File.WriteAllBytes(path, [.. Enumerable.Repeat((byte)0x89, bytes)]);
            return path;
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
