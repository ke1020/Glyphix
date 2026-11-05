using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>导出格式（设计文档 §15.2）：HTML / docx / xlsx 新增格式的包结构与内容。</summary>
public sealed class ExportFormatTests
{
    /// <summary>1×1 透明 PNG：用于验证 docx 图片内嵌（含像素尺寸解析）。</summary>
    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFAAH/q842iQAAAABJRU5ErkJggg==";

    private static OcrResult SampleResult() => new(
        "task-1",
        "demo",
        "1.0",
        "zh",
        [
            new OcrPage(
                1,
                1000,
                1400,
                [
                    new OcrBlock("合同标题", 0, 0, 1000, 40, 0.99, OcrBlockKind.Title) { Level = 1 },
                    new OcrBlock("第一段正文\n含换行", 0, 50, 1000, 40, 0.9, OcrBlockKind.Text),
                    new OcrBlock("| 项目 | 金额 |\n| --- | --- |\n| 合计 | 100 |", 0, 100, 1000, 60, 0.95, OcrBlockKind.Table),
                    new OcrBlock("页脚文字", 0, 0, 0, 0, null, OcrBlockKind.Footer)
                ])
        ],
        TimeSpan.FromSeconds(1),
        0.95,
        []);

    [Theory]
    [InlineData("htm", "html", ".html")]
    [InlineData("HTML", "html", ".html")]
    [InlineData("docx", "docx", ".docx")]
    [InlineData("doc", "docx", ".docx")]
    [InlineData("xlsx", "xlsx", ".xlsx")]
    [InlineData("xls", "xlsx", ".xlsx")]
    public void NormalizeFormat_RecognizesOfficeFormats(string input, string normalized, string extension)
    {
        Assert.Equal(normalized, ExportFormatter.NormalizeFormat(input));
        Assert.Equal(extension, ExportFormatter.FileExtension(input));
        Assert.Equal(normalized is "docx" or "xlsx", ExportFormatter.IsBinaryFormat(input));
    }

    [Fact]
    public void Format_Html_ReusesMarkdownRenderer()
    {
        var html = ExportFormatter.Format(SampleResult(), new ExportOptions(false, false, true), "html", "合同");

        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
        Assert.Contains("<title>合同</title>", html, StringComparison.Ordinal);
        Assert.Contains("<table", html, StringComparison.Ordinal);
        Assert.Contains("合计", html, StringComparison.Ordinal);
        // 页眉页脚不进正文，与 Markdown / docx 一致。
        Assert.DoesNotContain("页脚文字", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_Json_CarriesSourceAndUncertain()
    {
        var result = new OcrResult(
            "task-1",
            "demo",
            "1.0",
            "zh",
            [
                new OcrPage(
                    1,
                    100,
                    100,
                    [
                        new OcrBlock("合并后的段落", 0, 0, 100, 20, 0.9, OcrBlockKind.Text)
                        {
                            Source = OcrBlockSource.Ai,
                            Uncertain = true
                        },
                        new OcrBlock("原文", 0, 30, 100, 20, 0.9, OcrBlockKind.Text)
                    ])
            ],
            TimeSpan.FromSeconds(1),
            0.9,
            []);

        var json = ExportFormatter.Format(result, new ExportOptions(false, false, true), "json", "结果");

        using var document = JsonDocument.Parse(json);
        var blocks = document.RootElement.GetProperty("pages")[0].GetProperty("blocks");
        Assert.Equal("Ai", blocks[0].GetProperty("source").GetString());
        Assert.True(blocks[0].GetProperty("uncertain").GetBoolean());
        Assert.Equal("Ocr", blocks[1].GetProperty("source").GetString());
        Assert.False(blocks[1].GetProperty("uncertain").GetBoolean());
    }

    [Fact]
    public void Format_RejectsBinaryFormats()
    {
        var options = new ExportOptions(false, false, true);

        Assert.Throws<ArgumentException>(() => ExportFormatter.Format(SampleResult(), options, "docx"));
        Assert.Throws<ArgumentException>(() => ExportFormatter.Format(SampleResult(), options, "xlsx"));
    }

    [Fact]
    public void Docx_ContainsStylesParagraphsAndRealTable()
    {
        using var archive = Open(ExportFormatter.FormatBytes(
            SampleResult(),
            new ExportOptions(true, true, true),
            "docx"));

        Assert.NotNull(archive.GetEntry("[Content_Types].xml"));
        Assert.NotNull(archive.GetEntry("_rels/.rels"));
        Assert.NotNull(archive.GetEntry("word/styles.xml"));
        Assert.NotNull(archive.GetEntry("word/_rels/document.xml.rels"));

        var document = ReadXml(archive, "word/document.xml");
        Assert.Contains("Heading1", document, StringComparison.Ordinal);
        Assert.Contains("<w:tbl>", document, StringComparison.Ordinal);
        Assert.Contains("合同标题", document, StringComparison.Ordinal);
        Assert.Contains("含换行", document, StringComparison.Ordinal);
        Assert.Contains("confidence", document, StringComparison.Ordinal);
        Assert.Contains("bbox", document, StringComparison.Ordinal);
        Assert.DoesNotContain("页脚文字", document, StringComparison.Ordinal);
    }

    [Fact]
    public void Docx_EscapesXmlSpecialCharacters()
    {
        var result = SampleResult() with
        {
            Pages =
            [
                new OcrPage(1, 100, 100, [new OcrBlock("<b> & \"引号\"", 0, 0, 10, 10, 0.5, OcrBlockKind.Text)])
            ]
        };

        using var archive = Open(ExportFormatter.FormatBytes(result, new ExportOptions(false, false, true), "docx"));
        var document = ReadXml(archive, "word/document.xml");

        Assert.Contains("&lt;b&gt; &amp; &quot;引号&quot;", document, StringComparison.Ordinal);
    }

    [Fact]
    public void Docx_EmbedsImageBlock()
    {
        var path = Path.Combine(Path.GetTempPath(), $"glyphix-docx-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, Convert.FromBase64String(OnePixelPng));

        try
        {
            var result = SampleResult() with
            {
                Pages =
                [
                    new OcrPage(1, 100, 100,
                        [new OcrBlock(string.Empty, 0, 0, 400, 200, null, OcrBlockKind.Image) { ImagePath = path }])
                ]
            };

            using var archive = Open(ExportFormatter.FormatBytes(result, new ExportOptions(false, false, true), "docx"));

            Assert.NotNull(archive.GetEntry("word/media/image1.png"));
            Assert.Contains("media/image1.png", ReadXml(archive, "word/_rels/document.xml.rels"), StringComparison.Ordinal);
            Assert.Contains("<w:drawing>", ReadXml(archive, "word/document.xml"), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Xlsx_PutsEachTableOnItsOwnSheet()
    {
        using var archive = Open(ExportFormatter.FormatBytes(
            SampleResult(),
            new ExportOptions(false, true, true),
            "xlsx"));

        Assert.NotNull(archive.GetEntry("[Content_Types].xml"));
        ReadXml(archive, "xl/styles.xml");

        var workbook = ReadXml(archive, "xl/workbook.xml");
        Assert.Contains("name=\"Table 1\"", workbook, StringComparison.Ordinal);
        Assert.Contains("name=\"Blocks\"", workbook, StringComparison.Ordinal);

        // 表格块 → 真实行列：每个单元格一个值，不再有管道表原文。
        var table = ReadXml(archive, "xl/worksheets/sheet1.xml");
        Assert.Contains("state=\"frozen\"", table, StringComparison.Ordinal);
        Assert.Contains(">项目<", table, StringComparison.Ordinal);
        Assert.Contains(">金额<", table, StringComparison.Ordinal);
        Assert.Contains(">合计<", table, StringComparison.Ordinal);
        Assert.Contains("><v>100</v>", table, StringComparison.Ordinal);
        Assert.DoesNotContain("| --- |", table, StringComparison.Ordinal);
        // 表头 + 1 行数据（分隔行不写入）。
        Assert.Equal(2, CountRows(table));

        // 清单表只留标题/正文等非表格块，表格不再以原文出现。
        var blocks = ReadXml(archive, "xl/worksheets/sheet2.xml");
        Assert.Contains(">page<", blocks, StringComparison.Ordinal);
        Assert.Contains(">confidence<", blocks, StringComparison.Ordinal);
        Assert.Contains("合同标题", blocks, StringComparison.Ordinal);
        Assert.Contains("第一段正文", blocks, StringComparison.Ordinal);
        Assert.DoesNotContain("| --- |", blocks, StringComparison.Ordinal);
        Assert.Equal(4, CountRows(blocks));
    }

    [Fact]
    public void Xlsx_WithoutTables_KeepsBlocksListing()
    {
        var result = SampleResult() with
        {
            Pages =
            [
                new OcrPage(1, 100, 100, [new OcrBlock("正文", 0, 0, 10, 10, 0.9, OcrBlockKind.Text)])
            ]
        };

        using var archive = Open(ExportFormatter.FormatBytes(
            result,
            new ExportOptions(true, false, true),
            "xlsx"));

        var workbook = ReadXml(archive, "xl/workbook.xml");
        Assert.Contains("name=\"Blocks\"", workbook, StringComparison.Ordinal);
        Assert.DoesNotContain("Table 1", workbook, StringComparison.Ordinal);

        var sheet = ReadXml(archive, "xl/worksheets/sheet1.xml");
        Assert.Contains(">page<", sheet, StringComparison.Ordinal);
        Assert.Contains(">height<", sheet, StringComparison.Ordinal);
        Assert.Contains("正文", sheet, StringComparison.Ordinal);
        Assert.Equal(2, CountRows(sheet));
    }

    [Fact]
    public void Xlsx_PadsRaggedTableRows()
    {
        var result = SampleResult() with
        {
            Pages =
            [
                new OcrPage(1, 100, 100,
                [
                    new OcrBlock(
                        "| a | b | c |\n| --- | --- | --- |\n| 1 | 2 |\n| 3 | 4 | 5 | 6 |",
                        0, 0, 100, 50, 0.9, OcrBlockKind.Table)
                ])
            ]
        };

        using var archive = Open(ExportFormatter.FormatBytes(result, new ExportOptions(false, false, true), "xlsx"));
        var table = ReadXml(archive, "xl/worksheets/sheet1.xml");

        // 列数取最长行（4 列），短行补空单元格，行数与内容一一对应。
        Assert.Contains("ref=\"A1:D3\"", table, StringComparison.Ordinal);
        Assert.Contains("<c r=\"D2\"", table, StringComparison.Ordinal);
        Assert.Contains("<c r=\"D3\"><v>6</v></c>", table, StringComparison.Ordinal);
        Assert.Equal(3, CountRows(table));
    }

    [Fact]
    public void Xlsx_OmitsOptionalColumnsWhenDisabled()
    {
        using var archive = Open(ExportFormatter.FormatBytes(
            SampleResult(),
            new ExportOptions(false, false, true),
            "xlsx"));

        var blocks = ReadXml(archive, "xl/worksheets/sheet2.xml");
        Assert.DoesNotContain(">confidence<", blocks, StringComparison.Ordinal);
        Assert.DoesNotContain(">x<", blocks, StringComparison.Ordinal);
        Assert.Equal(4, CountRows(blocks));
    }

    private static ZipArchive Open(byte[] bytes) =>
        new(new MemoryStream(bytes), ZipArchiveMode.Read);

    private static string ReadXml(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name) ?? throw new InvalidOperationException($"缺少部件 {name}");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        var text = reader.ReadToEnd();

        // 任一部件不是良构 XML，Word / Excel 都会判定文件损坏。
        XDocument.Parse(text);
        return text;
    }

    private static int CountRows(string sheet)
    {
        var document = XDocument.Parse(sheet);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        return document.Descendants(ns + "row").Count();
    }
}
