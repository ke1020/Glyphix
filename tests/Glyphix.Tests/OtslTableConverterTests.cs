using Glyphix.Core.Domain;
using Glyphix.Media.PaddleOcrVl;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// OTSL（PaddleOCR-VL 的表格标注格式）→ Markdown 管道表格：
/// 单元格标签、行分隔、合并占位、管道转义，以及整页/区域/结构化 JSON 三条自动转换入口。
/// </summary>
public sealed class OtslTableConverterTests
{
    [Fact]
    public void ToMarkdownTable_HeaderAndBody()
    {
        const string otsl = "<ched>项目<ched>金额<nl><fcel>服务费<fcel>100<nl>";

        var markdown = OtslTableConverter.ToMarkdownTable(otsl);

        Assert.Equal(
            """
            | 项目 | 金额 |
            | --- | --- |
            | 服务费 | 100 |
            """.ReplaceLineEndings("\n"),
            markdown);
    }

    [Fact]
    public void ToMarkdownTable_MergedCellsBecomeEmptyPlaceholders()
    {
        // 第二行第一格是 <lcel>（与左侧合并）、<ucel>（与上方合并）、<xcel>（交叉合并）
        const string otsl = "<fcel>A<fcel>B<nl><lcel><fcel>C<nl><ucel><xcel><nl>";

        var markdown = OtslTableConverter.ToMarkdownTable(otsl);

        Assert.Equal(
            """
            | A | B |
            | --- | --- |
            |  | C |
            |  |  |
            """.ReplaceLineEndings("\n"),
            markdown);
    }

    [Fact]
    public void ToMarkdownTable_RaggedRowsArePadded()
    {
        const string otsl = "<fcel>a<nl><fcel>b<fcel>c<nl>";

        var markdown = OtslTableConverter.ToMarkdownTable(otsl);

        Assert.StartsWith("| a |  |", markdown, StringComparison.Ordinal);
        Assert.Contains("| b | c |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void ToMarkdownTable_EscapesPipesAndStripsMarkup()
    {
        const string otsl = "<fcel>a|b<br>c<fcel><b>粗体</b><nl>";

        var markdown = OtslTableConverter.ToMarkdownTable(otsl);

        Assert.Contains("| a｜b c | 粗体 |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void ToMarkdownTable_EmptyCellIsBlank()
    {
        const string otsl = "<fcel>a<ecel><nl>";

        var markdown = OtslTableConverter.ToMarkdownTable(otsl);

        Assert.StartsWith("| a |  |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void ToMarkdownTable_StripsContainerTags()
    {
        const string otsl = "<otsl><fcel>a<fcel>b<nl><fcel>c<fcel>d<nl></otsl>";

        var markdown = OtslTableConverter.ToMarkdownTable(otsl);

        Assert.Equal("| a | b |\n| --- | --- |\n| c | d |", markdown);
        Assert.DoesNotContain("<otsl>", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("</otsl>", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Convert_StripsContainerLines()
    {
        const string text = """
            <otsl>
            <fcel>a<fcel>b<nl>
            </otsl>
            """;

        var converted = OtslTableConverter.Convert(text);

        Assert.Equal("| a | b |\n| --- | --- |", converted);
    }

    [Fact]
    public void Convert_UnwrapsOtslFence()
    {
        const string text = """"
            ```otsl
            <fcel>a<fcel>b<nl>
            ```
            """";

        var converted = OtslTableConverter.Convert(text);

        Assert.Equal("| a | b |\n| --- | --- |", converted);
    }

    [Fact]
    public void Parse_ContainerWrappedOtsl_ProducesOnlyTableBlock()
    {
        const string output = """
            <otsl>
            <fcel>a<fcel>b<nl>
            <fcel>c<fcel>d<nl>
            </otsl>
            """;

        var block = Assert.Single(PaddleOcrVlOutputParser.Parse(output, 1000, 1400));

        Assert.Equal(OcrBlockKind.Table, block.Kind);
        Assert.Equal("| a | b |\n| --- | --- |\n| c | d |", block.Text);
    }

    [Fact]
    public void Convert_KeepsSurroundingText()
    {
        const string text = """
            如下表：
            <fcel>a<fcel>b<nl><fcel>c<fcel>d<nl>
            表后说明
            """;

        var converted = OtslTableConverter.Convert(text);

        var lines = converted.Split('\n');
        Assert.Equal("如下表：", lines[0]);
        Assert.Equal("| a | b |", lines[1]);
        Assert.Equal("| --- | --- |", lines[2]);
        Assert.Equal("| c | d |", lines[3]);
        Assert.Equal("表后说明", lines[4]);
    }

    [Fact]
    public void Convert_InlinePrefixStaysBeforeTable()
    {
        const string text = "表格：<fcel>a<fcel>b<nl>";

        var lines = OtslTableConverter.Convert(text).Split('\n');

        Assert.Equal("表格：", lines[0]);
        Assert.Equal("| a | b |", lines[1]);
    }

    [Fact]
    public void ToMarkdownTable_LeadingTextWithoutCellTag_StaysFirstCell()
    {
        // PaddleOCR-VL 1.6 的写法：行首格省略 <fcel>，文字后面直接跟合并标签
        const string otsl = "Year ended March 31,<lcel><lcel><lcel><nl><ecel><fcel>2022<fcel>2023<ecel><nl>";

        var markdown = OtslTableConverter.ToMarkdownTable(otsl);

        Assert.Equal(
            """
            | Year ended March 31, |  |  |  |
            | --- | --- | --- | --- |
            |  | 2022 | 2023 |  |
            """.ReplaceLineEndings("\n"),
            markdown);
    }

    [Fact]
    public void Convert_LeadingCellTextIsKeptInsideTable()
    {
        const string text = "Year ended March 31,<lcel><lcel><nl><ecel><fcel>2022<fcel>2023<nl>";

        var lines = OtslTableConverter.Convert(text).Split('\n');

        Assert.Equal("| Year ended March 31, |  |  |", lines[0]);
        Assert.Equal("| --- | --- | --- |", lines[1]);
        Assert.Equal("|  | 2022 | 2023 |", lines[2]);
        Assert.Equal(3, lines.Length);
    }

    [Fact]
    public void Parse_LeadingTextOtslVariant_BecomesTableBlock()
    {
        const string output = "Year ended March 31,<lcel><lcel><lcel><nl><ecel><fcel>2022<fcel>2023<ecel><nl>";

        var block = Assert.Single(PaddleOcrVlOutputParser.Parse(output, 1000, 1400));

        Assert.Equal(OcrBlockKind.Table, block.Kind);
        Assert.StartsWith("| Year ended March 31, |  |  |  |", block.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void IsOtslLine_IgnoresHtmlTable()
    {
        Assert.False(OtslTableConverter.IsOtslLine("<table><tr><td>a</td></tr></table>"));
        Assert.True(OtslTableConverter.IsOtslLine("<nl>"));
        Assert.True(OtslTableConverter.IsOtslLine("  <fcel>a<nl>"));
    }

    [Fact]
    public void Convert_PlainTextIsUnchanged()
    {
        const string text = "普通正文，没有任何表格标签";

        Assert.Equal(text, OtslTableConverter.Convert(text));
        Assert.Equal(text, PaddleOcrVlOutputParser.ConvertTables(text));
    }

    [Fact]
    public void ConvertTables_HandlesOtslAndHtml()
    {
        const string text = "<fcel>a<fcel>b<nl><table><tr><td>c</td><td>d</td></tr></table>";

        var converted = PaddleOcrVlOutputParser.ConvertTables(text);

        Assert.Contains("| a | b |", converted, StringComparison.Ordinal);
        Assert.Contains("| c | d |", converted, StringComparison.Ordinal);
        Assert.DoesNotContain("<fcel>", converted, StringComparison.Ordinal);
        Assert.DoesNotContain("<table>", converted, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_OtslTable_BecomesTableBlock()
    {
        const string output = "下面是一张表：\n<ched>A<ched>B<nl><fcel>1<fcel>2<nl>";

        var blocks = PaddleOcrVlOutputParser.Parse(output, 1000, 1400);

        var table = Assert.Single(blocks, block => block.Kind == OcrBlockKind.Table);
        Assert.StartsWith("| A | B |", table.Text, StringComparison.Ordinal);
        Assert.Contains("| 1 | 2 |", table.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_FencedOtsl_BecomesTableBlock()
    {
        const string output = """
            ```otsl
            <fcel>a<fcel>b<nl>
            ```
            """;

        var blocks = PaddleOcrVlOutputParser.Parse(output, 1000, 1000);

        var block = Assert.Single(blocks);
        Assert.Equal(OcrBlockKind.Table, block.Kind);
        Assert.StartsWith("| a | b |", block.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseResult_StructuredTableWithOtsl_IsConverted()
    {
        const string json = """
            [{"bbox": [10, 10, 900, 300], "type": "table", "text": "<fcel>a<fcel>b<nl><fcel>c<fcel>d<nl>"}]
            """;

        var block = Assert.Single(PaddleOcrVlOutputParser.ParseResult(json, 1000, 1400));

        Assert.Equal(OcrBlockKind.Table, block.Kind);
        Assert.StartsWith("| a | b |", block.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("<fcel>", block.Text, StringComparison.Ordinal);
    }
}
