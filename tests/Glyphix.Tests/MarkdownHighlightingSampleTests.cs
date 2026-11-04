using Avalonia.Styling;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using Glyphix.Desktop.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>真实正文必须能被配色定义完整高亮（引擎遇到零长度规则会直接抛异常）。</summary>
public sealed class MarkdownHighlightingSampleTests
{
    private const string Sample = """
        # 一级标题

        正文段落，包含 **粗体**、*斜体*、`行内代码` 与 [链接](https://example.com)。

        ![](p1-12.jpg)

        ## 二级标题 ##

        - 列表项一
        - 列表项二

        1. 有序项
        2. 有序项

        > 引用一行

        | 列 | 值 |
        |----|----|

        ```csharp
        var x = 1;
        ```

        ---

        <div>html</div>
        """;

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void HighlightLine_RealisticMarkdown_DoesNotThrow(string variantName)
    {
        var variant = variantName == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        var document = new TextDocument(Sample);
        var highlighter = new DocumentHighlighter(document, MarkdownHighlighting.Create(variant));

        for (var line = 1; line <= document.LineCount; line++)
        {
            highlighter.HighlightLine(line);
        }
    }
}
