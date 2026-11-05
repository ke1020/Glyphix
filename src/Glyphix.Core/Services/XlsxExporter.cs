using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>
/// Excel（.xlsx）导出（设计文档 §15.2）：识别结果里的表格块按行列写入独立工作表（<c>Table 1..N</c>），
/// 其余块进入 <c>Blocks</c> 清单表。表格一律拆成单元格，不再把管道表原文塞进一个格子。
/// 生成最小 OOXML 工作簿（内联字符串 + 冻结表头），不引入第三方表格库。
/// </summary>
public static class XlsxExporter
{
    /// <summary>单元格样式下标，与 <see cref="Styles"/> 的 cellXfs 一致。</summary>
    private const int StyleHeader = 1;
    private const int StyleWrap = 2;

    /// <summary>可写成数值的单元格（数字、小数、负数）；其余一律按文本写，保留原文。</summary>
    private static readonly Regex NumericCellRegex = new(@"^-?\d+(\.\d+)?$", RegexOptions.Compiled);

    public static byte[] Render(OcrResult result, ExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(options);

        var tables = new List<List<string[]>>();
        var blockRows = new List<Cell[]> { BuildHeader(options) };
        var hasBlocks = false;

        foreach (var page in result.Pages)
        {
            foreach (var (block, index) in OcrBlockOrdering.OrderWithIndex(page.Blocks))
            {
                if (block.Kind == OcrBlockKind.Table && TableGrid.Parse(block.Text) is { } grid)
                {
                    tables.Add(grid);
                    continue;
                }

                blockRows.Add(BuildRow(page, block, index, options));
                hasBlocks = true;
            }
        }

        var sheets = new List<(string Name, List<Cell[]> Rows)>(tables.Count + 1);
        for (var index = 0; index < tables.Count; index++)
        {
            sheets.Add(($"Table {index + 1}", BuildTableRows(tables[index])));
        }

        // 表格已经单独成表后，清单里只剩标题/正文等块；没有任何块的纯表格结果不产生空的清单表。
        if (hasBlocks || sheets.Count == 0)
        {
            sheets.Add(("Blocks", blockRows));
        }

        var names = sheets.Select(sheet => sheet.Name).ToList();
        var parts = new List<(string Name, byte[] Content)>
        {
            OoxmlPackage.Text("[Content_Types].xml", ContentTypes(sheets.Count)),
            OoxmlPackage.Text("_rels/.rels", RootRelationships),
            OoxmlPackage.Text("xl/workbook.xml", Workbook(names)),
            OoxmlPackage.Text("xl/_rels/workbook.xml.rels", WorkbookRelationships(sheets.Count)),
            OoxmlPackage.Text("xl/styles.xml", Styles)
        };

        for (var index = 0; index < sheets.Count; index++)
        {
            var isBlockSheet = string.Equals(sheets[index].Name, "Blocks", StringComparison.Ordinal);
            parts.Add(OoxmlPackage.Text(
                $"xl/worksheets/sheet{index + 1}.xml",
                Sheet(sheets[index].Rows, autoFilter: isBlockSheet)));
        }

        return OoxmlPackage.Create(parts);
    }

    private static Cell[] BuildHeader(ExportOptions options)
    {
        var header = new List<Cell>(10)
        {
            new("page", StyleHeader),
            new("index", StyleHeader),
            new("kind", StyleHeader),
            new("text", StyleHeader),
            new("source", StyleHeader)
        };

        if (options.IncludeConfidence)
        {
            header.Add(new Cell("confidence", StyleHeader));
        }

        if (options.IncludeCoordinates)
        {
            header.Add(new Cell("x", StyleHeader));
            header.Add(new Cell("y", StyleHeader));
            header.Add(new Cell("width", StyleHeader));
            header.Add(new Cell("height", StyleHeader));
        }

        return [.. header];
    }

    private static Cell[] BuildRow(OcrPage page, OcrBlock block, int index, ExportOptions options)
    {
        var cells = new List<Cell>(10)
        {
            new(page.PageNumber.ToString(CultureInfo.InvariantCulture), IsNumber: true),
            new((index + 1).ToString(CultureInfo.InvariantCulture), IsNumber: true),
            new(block.Kind.ToString()),
            new(block.Text ?? string.Empty, StyleWrap),
            new(block.Source.ToString())
        };

        if (options.IncludeConfidence)
        {
            cells.Add(block.Confidence is { } confidence
                ? new Cell(confidence.ToString("0.####", CultureInfo.InvariantCulture), IsNumber: true)
                : new Cell(string.Empty));
        }

        if (options.IncludeCoordinates)
        {
            cells.Add(new Cell(FormatNumber(block.X), IsNumber: true));
            cells.Add(new Cell(FormatNumber(block.Y), IsNumber: true));
            cells.Add(new Cell(FormatNumber(block.Width), IsNumber: true));
            cells.Add(new Cell(FormatNumber(block.Height), IsNumber: true));
        }

        return [.. cells];
    }

    /// <summary>表格网格 → 行；首行是 Markdown 表头，加粗显示。</summary>
    private static List<Cell[]> BuildTableRows(List<string[]> grid)
    {
        var columns = TableGrid.ColumnCount(grid);
        var rows = new List<Cell[]>(grid.Count);

        for (var rowIndex = 0; rowIndex < grid.Count; rowIndex++)
        {
            var source = grid[rowIndex];
            var cells = new Cell[columns];
            for (var column = 0; column < columns; column++)
            {
                var text = column < source.Length ? source[column] : string.Empty;
                cells[column] = rowIndex == 0 ? new Cell(text, StyleHeader) : TableCell(text);
            }

            rows.Add(cells);
        }

        return rows;
    }

    private static Cell TableCell(string text) =>
        IsNumberCell(text) ? new Cell(text, IsNumber: true) : new Cell(text, StyleWrap);

    /// <summary>纯数字写成数值单元格（可求和），编号类前导零与超长数字保持文本。</summary>
    private static bool IsNumberCell(string text)
    {
        if (text.Length is 0 or > 15 || !NumericCellRegex.IsMatch(text))
        {
            return false;
        }

        var digits = text.TrimStart('-');
        return !(digits.Length > 1 && digits[0] == '0' && digits[1] != '.');
    }

    private static string Sheet(IReadOnlyList<Cell[]> rows, bool autoFilter)
    {
        var columns = Math.Max(1, rows.Count == 0 ? 0 : rows.Max(row => row.Length));
        var lastColumn = ColumnName(columns);
        var lastRow = Math.Max(1, rows.Count).ToString(CultureInfo.InvariantCulture);

        var builder = new StringBuilder(4096);
        builder.Append(OoxmlPackage.Declaration)
            .Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">")
            .Append("<dimension ref=\"A1:").Append(lastColumn).Append(lastRow).Append("\"/>")
            // 冻结首行：几百行的表格滚动时表头仍然可见。
            .Append("<sheetViews><sheetView workbookViewId=\"0\">")
            .Append("<pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/>")
            .Append("</sheetView></sheetViews>")
            .Append("<sheetFormatPr defaultRowHeight=\"14.5\"/>")
            .Append("<cols>");

        for (var column = 0; column < columns; column++)
        {
            builder.Append("<col min=\"").Append(column + 1).Append("\" max=\"").Append(column + 1)
                .Append("\" width=\"").Append(ColumnWidth(rows, column).ToString("0.#", CultureInfo.InvariantCulture))
                .Append("\" customWidth=\"1\"/>");
        }

        builder.Append("</cols><sheetData>");

        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            var rowNumber = (rowIndex + 1).ToString(CultureInfo.InvariantCulture);
            builder.Append("<row r=\"").Append(rowNumber).Append("\">");

            for (var column = 0; column < row.Length; column++)
            {
                AppendCell(builder, ColumnName(column + 1) + rowNumber, row[column]);
            }

            builder.Append("</row>");
        }

        builder.Append("</sheetData>");

        if (autoFilter && rows.Count > 1)
        {
            builder.Append("<autoFilter ref=\"A1:").Append(lastColumn).Append(lastRow).Append("\"/>");
        }

        builder.Append("</worksheet>");
        return builder.ToString();
    }

    private static void AppendCell(StringBuilder builder, string reference, Cell cell)
    {
        builder.Append("<c r=\"").Append(reference).Append('"');

        if (cell.Style > 0)
        {
            builder.Append(" s=\"").Append(cell.Style).Append('"');
        }

        if (cell.IsNumber && cell.Text.Length > 0)
        {
            builder.Append("><v>").Append(cell.Text).Append("</v></c>");
            return;
        }

        // 内联字符串：省掉 sharedStrings 部件，也避免同一文本被去重后难以排查。
        builder.Append(" t=\"inlineStr\"><is><t xml:space=\"preserve\">")
            .Append(OoxmlPackage.Escape(cell.Text))
            .Append("</t></is></c>");
    }

    /// <summary>按内容估算列宽（中日韩字符按 2 个字符宽），夹在 7–60 之间。</summary>
    private static double ColumnWidth(IReadOnlyList<Cell[]> rows, int column)
    {
        var widest = 0;
        foreach (var row in rows)
        {
            if (column < row.Length)
            {
                widest = Math.Max(widest, DisplayWidth(row[column].Text));
            }
        }

        return Math.Clamp(widest + 2, 7, 60);
    }

    private static int DisplayWidth(string? text)
    {
        var widest = 0;
        var current = 0;
        foreach (var ch in text ?? string.Empty)
        {
            if (ch == '\n')
            {
                widest = Math.Max(widest, current);
                current = 0;
                continue;
            }

            current += ch >= '\u2E80' ? 2 : 1;
        }

        return Math.Max(widest, current);
    }

    /// <summary>列号转 Excel 列名（1 → A，27 → AA）。</summary>
    private static string ColumnName(int index)
    {
        var name = new StringBuilder(3);
        while (index > 0)
        {
            var remainder = (index - 1) % 26;
            name.Insert(0, (char)('A' + remainder));
            index = (index - 1) / 26;
        }

        return name.ToString();
    }

    private static string FormatNumber(double value) =>
        Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);

    private readonly record struct Cell(string Text, int Style = 0, bool IsNumber = false);

    private static string ContentTypes(int sheetCount)
    {
        var builder = new StringBuilder(512);
        builder.Append(OoxmlPackage.Declaration)
            .Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">")
            .Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>")
            .Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>")
            .Append("<Override PartName=\"/xl/workbook.xml\"")
            .Append(" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");

        for (var index = 1; index <= sheetCount; index++)
        {
            builder.Append("<Override PartName=\"/xl/worksheets/sheet").Append(index).Append(".xml\"")
                .Append(" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
        }

        return builder.Append("<Override PartName=\"/xl/styles.xml\"")
            .Append(" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>")
            .Append("</Types>")
            .ToString();
    }

    private static string Workbook(IReadOnlyList<string> names)
    {
        var builder = new StringBuilder(256);
        builder.Append(OoxmlPackage.Declaration)
            .Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"")
            .Append(" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");

        for (var index = 0; index < names.Count; index++)
        {
            builder.Append("<sheet name=\"").Append(OoxmlPackage.Escape(names[index]))
                .Append("\" sheetId=\"").Append(index + 1)
                .Append("\" r:id=\"rId").Append(index + 1).Append("\"/>");
        }

        return builder.Append("</sheets></workbook>").ToString();
    }

    private static string WorkbookRelationships(int sheetCount)
    {
        var builder = new StringBuilder(512);
        builder.Append(OoxmlPackage.Declaration)
            .Append("<Relationships xmlns=\"").Append(OoxmlPackage.RelationshipNamespace).Append("\">");

        for (var index = 1; index <= sheetCount; index++)
        {
            builder.Append("<Relationship Id=\"rId").Append(index).Append('"')
                .Append(" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\"")
                .Append(" Target=\"worksheets/sheet").Append(index).Append(".xml\"/>");
        }

        return builder.Append("<Relationship Id=\"rId").Append(sheetCount + 1).Append('"')
            .Append(" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\"")
            .Append(" Target=\"styles.xml\"/>")
            .Append("</Relationships>")
            .ToString();
    }

    private const string RootRelationships = OoxmlPackage.Declaration
        + "<Relationships xmlns=\"" + OoxmlPackage.RelationshipNamespace + "\">"
        + "<Relationship Id=\"rId1\""
        + " Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\""
        + " Target=\"xl/workbook.xml\"/>"
        + "</Relationships>";

    /// <summary>样式表：0 = 默认、1 = 表头加粗、2 = 自动换行（文本列）。</summary>
    private const string Styles = OoxmlPackage.Declaration
        + """
          <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
            <fonts count="2">
              <font><sz val="11"/><name val="Calibri"/></font>
              <font><b/><sz val="11"/><name val="Calibri"/></font>
            </fonts>
            <fills count="2">
              <fill><patternFill patternType="none"/></fill>
              <fill><patternFill patternType="gray125"/></fill>
            </fills>
            <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
            <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
            <cellXfs count="3">
              <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
              <xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/>
              <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1">
                <alignment vertical="top" wrapText="1"/>
              </xf>
            </cellXfs>
          </styleSheet>
          """;
}
