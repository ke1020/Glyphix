using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Glyphix.Media.PaddleOcrVl;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// PaddleOCR-VL 的表格结果常省略首尾竖线（<c>商品 | 数量</c>），下游按行首 <c>|</c> 判定表格会整块失效。
/// 这里覆盖规范化、解析与两条渲染出口。
/// </summary>
public sealed class PipeTableNormalizerTests
{
    private const string BareTable = """
        商品 | 数量 | 单价
        --- | --- | ---
        苹果 | 3 | 5.00
        香蕉 | 2 | 3.50
        """;

    [Fact]
    public void Normalize_AddsLeadingAndTrailingPipes()
    {
        var normalized = PipeTableNormalizer.Normalize(BareTable);

        Assert.Equal(
            """
            | 商品 | 数量 | 单价 |
            | --- | --- | --- |
            | 苹果 | 3 | 5.00 |
            | 香蕉 | 2 | 3.50 |
            """.ReplaceLineEndings("\n"),
            normalized);
    }

    [Fact]
    public void Normalize_IsIdempotent()
    {
        var once = PipeTableNormalizer.Normalize(BareTable);
        var twice = PipeTableNormalizer.Normalize(once);

        Assert.Equal(once, twice);
    }

    [Fact]
    public void Normalize_LeavesPlainTextAlone()
    {
        const string text = "第一行\n名字 | 备注\n最后一行";

        Assert.Equal(text, PipeTableNormalizer.Normalize(text));
    }

    [Fact]
    public void Normalize_LeavesFencedCodeAlone()
    {
        const string text = """
            ```text
            a | b
            --- | ---
            ```
            """;

        Assert.Equal(text.ReplaceLineEndings("\n"), PipeTableNormalizer.Normalize(text));
    }

    [Fact]
    public void ConvertTables_NormalizesBarePipeTable()
    {
        var converted = PaddleOcrVlOutputParser.ConvertTables(BareTable);

        Assert.StartsWith("| 商品 | 数量 | 单价 |", converted, StringComparison.Ordinal);
        Assert.Contains("| --- | --- | --- |", converted, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_BarePipeTable_BecomesTableBlock()
    {
        var block = Assert.Single(PaddleOcrVlOutputParser.Parse(BareTable, 1000, 800));

        Assert.Equal(OcrBlockKind.Table, block.Kind);
        Assert.StartsWith("| 商品 | 数量 | 单价 |", block.Text, StringComparison.Ordinal);
        Assert.Contains("| 苹果 | 3 | 5.00 |", block.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void HtmlRenderer_HandlesLegacyBareTableBlock()
    {
        // 旧数据/其它引擎可能直接存入没有首尾竖线的块，渲染端也要能兜住
        var page = new OcrPage(1, 1000, 800,
            [new OcrBlock(BareTable, 0, 0, 1000, 300, null, OcrBlockKind.Table)]);
        var result = new OcrResult("task", "engine", "1.0.0", "auto", [page], TimeSpan.Zero, null, []);

        var html = ResultHtmlRenderer.Render(result);

        Assert.Contains("<table", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<th>商品</th>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<td>苹果</td>", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("---", html, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownToHtml_RendersBareTableBlock()
    {
        var page = new OcrPage(1, 1000, 800,
            [new OcrBlock(BareTable, 0, 0, 1000, 300, null, OcrBlockKind.Table)]);

        var markdown = ResultMarkdownRenderer.RenderPage(page);
        var html = MarkdownHtmlRenderer.RenderFragment(markdown);

        Assert.Contains("<table", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<th>数量</th>", html, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>模型有时只输出「a | b | c」的裸数据行：既无分隔行，也无首尾竖线。</summary>
    private const string BareTableWithoutSeparator = """
        Characteristic | 自有矿实现锂盐销量 | 外采矿实现锂盐销量 | 代加工实现锂盐销量
        2019.0 | 2906.0 | 0.0 | 0.0
        2020.0 | 2421.0 | 0.0 | 0.0
        2021.0 | 5501.0 | 0.0 | 0.0
        """;

    [Fact]
    public void Parse_BarePipeTableWithoutSeparator_BecomesTableBlock()
    {
        var block = Assert.Single(PaddleOcrVlOutputParser.Parse(BareTableWithoutSeparator, 1000, 800));

        Assert.Equal(OcrBlockKind.Table, block.Kind);
        Assert.StartsWith("| Characteristic | 自有矿实现锂盐销量 |", block.Text, StringComparison.Ordinal);
        Assert.Contains("| 2019.0 | 2906.0 | 0.0 | 0.0 |", block.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Normalize_InsertsSeparatorSoFirstRowBecomesHeader()
    {
        var lines = PipeTableNormalizer.Normalize(BareTableWithoutSeparator).Split('\n');

        Assert.Equal("| Characteristic | 自有矿实现锂盐销量 | 外采矿实现锂盐销量 | 代加工实现锂盐销量 |", lines[0]);
        Assert.Equal("| --- | --- | --- | --- |", lines[1]);
        Assert.Equal(5, lines.Length);
    }

    [Fact]
    public void HtmlRenderer_RendersBareTableWithoutSeparatorWithHeader()
    {
        var block = Assert.Single(PaddleOcrVlOutputParser.Parse(BareTableWithoutSeparator, 1000, 800));
        var page = new OcrPage(1, 1000, 800, [block]);
        var result = new OcrResult("task", "engine", "1.0.0", "auto", [page], TimeSpan.Zero, null, []);

        var html = ResultHtmlRenderer.Render(result);

        Assert.Contains("<table", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<th>Characteristic</th>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<td>2906.0</td>", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Normalize_LeavesLonePipeLineAlone()
    {
        // 只有一行含管道：说明是正文里的竖线，不是表格
        const string text = "说明 | 备注\n其余内容";

        Assert.Equal(text, PipeTableNormalizer.Normalize(text));
    }

    [Fact]
    public void Normalize_HandlesTwoColumnBareTable()
    {
        const string text = "名称 | 值\nA | 1\nB | 2";

        var lines = PipeTableNormalizer.Normalize(text).Split('\n');

        Assert.Equal("| 名称 | 值 |", lines[0]);
        Assert.Equal("| --- | --- |", lines[1]);
        Assert.Equal("| A | 1 |", lines[2]);
        Assert.Equal("| B | 2 |", lines[3]);
    }
}
