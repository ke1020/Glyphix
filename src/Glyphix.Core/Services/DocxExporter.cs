using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>
/// Word（.docx）导出（设计文档 §15.2）：把 IR 块映射为 OOXML 正文，
/// 标题走 Heading 样式、表格走真实表格、图片块内嵌裁图，全程不依赖 Office 或第三方文档库。
/// 页眉页脚脚注与 Markdown 导出一致，默认不进入正文。
/// </summary>
public static class DocxExporter
{
    /// <summary>正文宽度：A4（11906 twip）减去左右各 2 cm 页边距。</summary>
    private const int ContentWidthTwips = 11906 - (1134 * 2);

    /// <summary>1 twip = 635 EMU（1 英寸 = 914400 EMU = 1440 twip）。</summary>
    private const int EmuPerTwip = 635;

    /// <summary>正文宽度（EMU），图片默认按此宽度等比缩放。</summary>
    private const long ContentWidthEmu = ContentWidthTwips * (long)EmuPerTwip;

    /// <summary>图片最大高度：正文高度的 70%（14570 twip），避免整页只有一张图。</summary>
    private const long MaxImageHeightEmu = 14570 * (long)EmuPerTwip * 7 / 10;

    private static readonly Regex OrderedItemRegex = new(@"^\d+[.)]\s", RegexOptions.Compiled);

    /// <summary>可内嵌的图片扩展名（.jpeg 统一按 .jpg 落包，共用同一份 JPEG 内容类型）。</summary>
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif"
    };

    /// <summary>生成 .docx 字节流（调用方负责落盘）。</summary>
    public static byte[] Render(OcrResult result, ExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(options);

        var body = new StringBuilder(8192);
        var media = new DocxMedia();

        foreach (var page in result.Pages)
        {
            if (result.Pages.Count > 1)
            {
                AppendParagraph(body, $"Page {page.PageNumber}", "Heading2");
            }

            foreach (var (block, _) in OcrBlockOrdering.OrderWithIndex(page.Blocks))
            {
                if (OcrBlockOrdering.IsAuxiliary(block))
                {
                    continue;
                }

                AppendBlock(body, block, options, media);
            }
        }

        if (body.Length == 0)
        {
            AppendParagraph(body, string.Empty, null);
        }

        var parts = new List<(string Name, byte[] Content)>
        {
            OoxmlPackage.Text("[Content_Types].xml", ContentTypes),
            OoxmlPackage.Text("_rels/.rels", RootRelationships),
            OoxmlPackage.Text("word/document.xml", Document(body)),
            OoxmlPackage.Text("word/styles.xml", Styles),
            OoxmlPackage.Text("word/_rels/document.xml.rels", DocumentRelationships(media))
        };

        parts.AddRange(media.Parts());
        return OoxmlPackage.Create(parts);
    }

    private static void AppendBlock(StringBuilder body, OcrBlock block, ExportOptions options, DocxMedia media)
    {
        switch (block.Kind)
        {
            case OcrBlockKind.Title:
                AppendParagraph(body, Flatten(block.Text), $"Heading{Math.Clamp(block.Level ?? 2, 1, 3)}");
                break;

            case OcrBlockKind.List:
                foreach (var item in ListItems(block))
                {
                    AppendParagraph(body, item, null);
                }

                break;

            case OcrBlockKind.Table:
                // 表格块的正文是管道表：解析成功就出真表格，否则退回等宽段落（至少不丢内容）。
                if (!TryAppendTable(body, block.Text))
                {
                    AppendParagraph(body, block.Text?.Trim(), "Code");
                }

                break;

            case OcrBlockKind.Formula:
            case OcrBlockKind.Code:
                AppendParagraph(body, block.Text?.TrimEnd(), "Code");
                break;

            case OcrBlockKind.Image:
                AppendImage(body, block, media);
                break;

            case OcrBlockKind.Header:
            case OcrBlockKind.Footer:
            case OcrBlockKind.Footnote:
                AppendParagraph(body, Flatten(block.Text), "Quote");
                break;

            case OcrBlockKind.KeyValue:
            case OcrBlockKind.Text:
            case OcrBlockKind.Other:
            default:
                AppendParagraph(body, block.Text?.Trim(), null);
                break;
        }

        AppendMeta(body, block, options);
    }

    /// <summary>坐标 / 置信度按导出选项追加为小号说明行，与 Markdown 导出的注释信息对应。</summary>
    private static void AppendMeta(StringBuilder body, OcrBlock block, ExportOptions options)
    {
        if (options.IncludeConfidence && block.Confidence is { } confidence)
        {
            AppendParagraph(
                body,
                "confidence " + confidence.ToString("0.####", CultureInfo.InvariantCulture),
                "Meta");
        }

        if (options.IncludeCoordinates)
        {
            AppendParagraph(
                body,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "bbox {0},{1},{2},{3}",
                    FormatNumber(block.X),
                    FormatNumber(block.Y),
                    FormatNumber(block.Width),
                    FormatNumber(block.Height)),
                "Meta");
        }
    }

    private static void AppendImage(StringBuilder body, OcrBlock block, DocxMedia media)
    {
        byte[]? data = null;
        var path = block.ImagePath;
        if (!string.IsNullOrWhiteSpace(path))
        {
            try
            {
                data = File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                           or NotSupportedException)
            {
                data = null;
            }
        }

        var extension = string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetExtension(path).ToLowerInvariant();
        if (data is null || data.Length == 0 || !ImageExtensions.Contains(extension))
        {
            // 没有裁图（图片块未生成裁图 / 文件失效）时保留占位说明，避免正文出现空白。
            AppendParagraph(body, "[图片]", "Quote");
            return;
        }

        if (extension == ".jpeg")
        {
            extension = ".jpg";
        }

        // 读不到像素尺寸时按块的 bbox 比例兜底：裁图与页面同比例，缩放后不会变形。
        var ratio = ImageSize.Read(data) is { Width: > 0, Height: > 0 } size
            ? size.Height / (double)size.Width
            : block is { Width: > 0, Height: > 0 }
                ? block.Height / block.Width
                : 0.75;

        var widthEmu = ContentWidthEmu;
        var heightEmu = (long)(widthEmu * ratio);
        if (heightEmu > MaxImageHeightEmu)
        {
            heightEmu = MaxImageHeightEmu;
            widthEmu = (long)(heightEmu / Math.Max(0.01, ratio));
        }

        var relationshipId = media.Add(data, extension);
        var name = OoxmlPackage.Escape(Path.GetFileName(path));
        var id = media.Count.ToString(CultureInfo.InvariantCulture);

        body.Append("<w:p><w:pPr><w:jc w:val=\"center\"/></w:pPr><w:r><w:drawing>")
            .Append("<wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\">")
            .Append("<wp:extent cx=\"").Append(widthEmu).Append("\" cy=\"").Append(heightEmu).Append("\"/>")
            .Append("<wp:docPr id=\"").Append(id).Append("\" name=\"").Append(name).Append("\"/>")
            .Append("<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">")
            .Append("<pic:pic><pic:nvPicPr><pic:cNvPr id=\"").Append(id).Append("\" name=\"").Append(name)
            .Append("\"/><pic:cNvPicPr/></pic:nvPicPr>")
            .Append("<pic:blipFill><a:blip r:embed=\"").Append(relationshipId)
            .Append("\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>")
            .Append("<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"").Append(widthEmu)
            .Append("\" cy=\"").Append(heightEmu).Append("\"/></a:xfrm>")
            .Append("<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr></pic:pic>")
            .Append("</a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>");
    }

    private static void AppendParagraph(StringBuilder body, string? text, string? style, bool bold = false)
    {
        body.Append("<w:p>");
        if (style is not null)
        {
            body.Append("<w:pPr><w:pStyle w:val=\"").Append(style).Append("\"/></w:pPr>");
        }

        AppendRun(body, text, bold);
        body.Append("</w:p>");
    }

    private static void AppendRun(StringBuilder body, string? text, bool bold)
    {
        var lines = (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        body.Append("<w:r>");
        if (bold)
        {
            body.Append("<w:rPr><w:b/></w:rPr>");
        }

        for (var index = 0; index < lines.Length; index++)
        {
            if (index > 0)
            {
                body.Append("<w:br/>");
            }

            body.Append("<w:t xml:space=\"preserve\">").Append(OoxmlPackage.Escape(lines[index])).Append("</w:t>");
        }

        body.Append("</w:r>");
    }

    private static bool TryAppendTable(StringBuilder body, string? text)
    {
        // 与 xlsx 导出共用同一套管道表解析，避免两边对「什么算表格」判断不一致。
        var rows = TableGrid.Parse(text);
        if (rows is null)
        {
            return false;
        }

        var columns = TableGrid.ColumnCount(rows);
        var columnWidth = ContentWidthTwips / columns;
        var widths = Enumerable.Repeat(columnWidth, columns).ToArray();
        widths[^1] += ContentWidthTwips - (columnWidth * columns);

        body.Append("<w:tbl><w:tblPr><w:tblW w:w=\"").Append(ContentWidthTwips).Append("\" w:type=\"dxa\"/>")
            .Append("<w:tblBorders>")
            .Append(Border("top")).Append(Border("left")).Append(Border("bottom"))
            .Append(Border("right")).Append(Border("insideH")).Append(Border("insideV"))
            .Append("</w:tblBorders><w:tblLayout w:type=\"fixed\"/></w:tblPr><w:tblGrid>");

        foreach (var width in widths)
        {
            body.Append("<w:gridCol w:w=\"").Append(width).Append("\"/>");
        }

        body.Append("</w:tblGrid>");

        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            body.Append("<w:tr>");
            for (var column = 0; column < columns; column++)
            {
                var cell = column < row.Length ? row[column] : string.Empty;
                body.Append("<w:tc><w:tcPr><w:tcW w:w=\"").Append(widths[column])
                    .Append("\" w:type=\"dxa\"/></w:tcPr>");
                // 首行按表头加粗：管道表的第一行在 Markdown / HTML 里也是表头。
                AppendParagraph(body, cell, null, rowIndex == 0);
                body.Append("</w:tc>");
            }

            body.Append("</w:tr>");
        }

        body.Append("</w:tbl>");

        // 表格紧跟 sectPr 时 Word 可能把它并进最后一段，补一个空段落收尾。
        AppendParagraph(body, string.Empty, null);
        return true;
    }

    private static string Border(string side) =>
        $"<w:{side} w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"BFBFBF\"/>";

    private static IEnumerable<string> ListItems(OcrBlock block)
    {
        var items = block.Items is { Count: > 0 }
            ? block.Items
            : block.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        foreach (var item in items)
        {
            var value = item.Trim();
            if (value.Length == 0)
            {
                continue;
            }

            yield return HasListMarker(value) ? value : "• " + value;
        }
    }

    private static bool HasListMarker(string value) =>
        value.StartsWith("- ", StringComparison.Ordinal)
        || value.StartsWith("* ", StringComparison.Ordinal)
        || value.StartsWith("+ ", StringComparison.Ordinal)
        || OrderedItemRegex.IsMatch(value);

    private static string Flatten(string? text) =>
        (text ?? string.Empty).Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\n', ' ')
            .Replace('\r', ' ')
            .Trim();

    private static string FormatNumber(double value) =>
        Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);

    private static string Document(StringBuilder body) =>
        OoxmlPackage.Declaration
        + "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\""
        + " xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\""
        + " xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\""
        + " xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\""
        + " xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">"
        + "<w:body>" + body
        + "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/>"
        + "<w:pgMar w:top=\"1134\" w:right=\"1134\" w:bottom=\"1134\" w:left=\"1134\""
        + " w:header=\"851\" w:footer=\"992\" w:gutter=\"0\"/></w:sectPr>"
        + "</w:body></w:document>";

    private const string ContentTypes = OoxmlPackage.Declaration
        + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
        + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
        + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
        + "<Default Extension=\"png\" ContentType=\"image/png\"/>"
        + "<Default Extension=\"jpg\" ContentType=\"image/jpeg\"/>"
        + "<Default Extension=\"jpeg\" ContentType=\"image/jpeg\"/>"
        + "<Default Extension=\"gif\" ContentType=\"image/gif\"/>"
        + "<Override PartName=\"/word/document.xml\""
        + " ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>"
        + "<Override PartName=\"/word/styles.xml\""
        + " ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>"
        + "</Types>";

    private const string RootRelationships = OoxmlPackage.Declaration
        + "<Relationships xmlns=\"" + OoxmlPackage.RelationshipNamespace + "\">"
        + "<Relationship Id=\"rId1\""
        + " Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\""
        + " Target=\"word/document.xml\"/>"
        + "</Relationships>";

    private static string DocumentRelationships(DocxMedia media)
    {
        var builder = new StringBuilder(512);
        builder.Append(OoxmlPackage.Declaration)
            .Append("<Relationships xmlns=\"").Append(OoxmlPackage.RelationshipNamespace).Append("\">")
            .Append("<Relationship Id=\"rId1\"")
            .Append(" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\"")
            .Append(" Target=\"styles.xml\"/>");

        foreach (var (id, name) in media.Relationships)
        {
            builder.Append("<Relationship Id=\"").Append(id).Append('"')
                .Append(" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\"")
                .Append(" Target=\"media/").Append(name).Append("\"/>");
        }

        return builder.Append("</Relationships>").ToString();
    }

    /// <summary>
    /// 样式表：正文用界面同款无衬线 + 中文回退，标题 1–3、等宽（代码/公式/退化表格）、
    /// 引用（辅助块）与 Meta（坐标/置信度）各一条。样式 id 必须保持 ASCII。
    /// </summary>
    private const string Styles = OoxmlPackage.Declaration
        + """
          <w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
            <w:docDefaults>
              <w:rPrDefault>
                <w:rPr>
                  <w:rFonts w:ascii="Segoe UI" w:hAnsi="Segoe UI" w:eastAsia="Microsoft YaHei" w:cs="Segoe UI"/>
                  <w:sz w:val="21"/>
                  <w:szCs w:val="21"/>
                </w:rPr>
              </w:rPrDefault>
              <w:pPrDefault>
                <w:pPr><w:spacing w:after="120" w:line="300" w:lineRule="auto"/></w:pPr>
              </w:pPrDefault>
            </w:docDefaults>
            <w:style w:type="paragraph" w:default="1" w:styleId="Normal">
              <w:name w:val="Normal"/><w:qFormat/>
            </w:style>
            <w:style w:type="paragraph" w:styleId="Heading1">
              <w:name w:val="heading 1"/><w:basedOn w:val="Normal"/><w:next w:val="Normal"/><w:qFormat/>
              <w:pPr><w:keepNext/><w:spacing w:before="360" w:after="140"/><w:outlineLvl w:val="0"/></w:pPr>
              <w:rPr><w:b/><w:sz w:val="36"/><w:szCs w:val="36"/></w:rPr>
            </w:style>
            <w:style w:type="paragraph" w:styleId="Heading2">
              <w:name w:val="heading 2"/><w:basedOn w:val="Normal"/><w:next w:val="Normal"/><w:qFormat/>
              <w:pPr><w:keepNext/><w:spacing w:before="300" w:after="120"/><w:outlineLvl w:val="1"/></w:pPr>
              <w:rPr><w:b/><w:sz w:val="30"/><w:szCs w:val="30"/></w:rPr>
            </w:style>
            <w:style w:type="paragraph" w:styleId="Heading3">
              <w:name w:val="heading 3"/><w:basedOn w:val="Normal"/><w:next w:val="Normal"/><w:qFormat/>
              <w:pPr><w:keepNext/><w:spacing w:before="240" w:after="100"/><w:outlineLvl w:val="2"/></w:pPr>
              <w:rPr><w:b/><w:sz w:val="26"/><w:szCs w:val="26"/></w:rPr>
            </w:style>
            <w:style w:type="paragraph" w:styleId="Code">
              <w:name w:val="Code"/><w:basedOn w:val="Normal"/>
              <w:pPr>
                <w:shd w:val="clear" w:color="auto" w:fill="F4F4F5"/>
                <w:spacing w:after="60" w:line="264" w:lineRule="auto"/>
                <w:ind w:left="120"/>
              </w:pPr>
              <w:rPr>
                <w:rFonts w:ascii="Consolas" w:hAnsi="Consolas" w:eastAsia="Consolas" w:cs="Consolas"/>
                <w:sz w:val="19"/><w:szCs w:val="19"/>
              </w:rPr>
            </w:style>
            <w:style w:type="paragraph" w:styleId="Quote">
              <w:name w:val="Quote"/><w:basedOn w:val="Normal"/>
              <w:pPr><w:ind w:left="240"/></w:pPr>
              <w:rPr><w:i/><w:color w:val="595959"/></w:rPr>
            </w:style>
            <w:style w:type="paragraph" w:styleId="Meta">
              <w:name w:val="Meta"/><w:basedOn w:val="Normal"/>
              <w:pPr><w:spacing w:after="40" w:line="240" w:lineRule="auto"/></w:pPr>
              <w:rPr><w:color w:val="6B7280"/><w:sz w:val="16"/><w:szCs w:val="16"/></w:rPr>
            </w:style>
          </w:styles>
          """;

    /// <summary>内嵌图片：关系 id 从 rId2 起（rId1 是样式表）。</summary>
    private sealed class DocxMedia
    {
        private readonly List<(string Id, string Name, byte[] Data)> _items = [];

        public int Count => _items.Count;

        public IEnumerable<(string Id, string Name)> Relationships =>
            _items.Select(item => (item.Id, item.Name));

        public string Add(byte[] data, string extension)
        {
            var name = $"image{_items.Count + 1}{extension}";
            var id = $"rId{_items.Count + 2}";
            _items.Add((id, name, data));
            return id;
        }

        public IEnumerable<(string Name, byte[] Content)> Parts() =>
            _items.Select(item => (Name: $"word/media/{item.Name}", Content: item.Data));
    }

    /// <summary>读图片像素尺寸（只为等比缩放）：支持 PNG / JPEG / GIF / BMP，读不到时退化为 null。</summary>
    private static class ImageSize
    {
        public static (int Width, int Height)? Read(byte[] data)
        {
            return ReadPng(data) ?? ReadJpeg(data) ?? ReadGif(data) ?? ReadBmp(data);
        }

        private static int Le16(byte[] data, int offset) => data[offset] | (data[offset + 1] << 8);

        private static int Be16(byte[] data, int offset) => (data[offset] << 8) | data[offset + 1];

        private static int Be32(byte[] data, int offset) =>
            (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];

        private static int Le32(byte[] data, int offset) =>
            data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24);

        private static (int Width, int Height)? ReadPng(byte[] data)
        {
            if (data.Length < 24
                || data[0] != 0x89 || data[1] != 0x50 || data[2] != 0x4E || data[3] != 0x47)
            {
                return null;
            }

            return Sanitize(Be32(data, 16), Be32(data, 20));
        }

        private static (int Width, int Height)? ReadGif(byte[] data)
        {
            if (data.Length < 10 || data[0] != 'G' || data[1] != 'I' || data[2] != 'F' || data[3] != '8')
            {
                return null;
            }

            return Sanitize(Le16(data, 6), Le16(data, 8));
        }

        private static (int Width, int Height)? ReadBmp(byte[] data)
        {
            if (data.Length < 26 || data[0] != 'B' || data[1] != 'M')
            {
                return null;
            }

            return Sanitize(Math.Abs(Le32(data, 18)), Math.Abs(Le32(data, 22)));
        }

        /// <summary>JPEG：在标记段里找 SOFn（C0–CF，排除 C4/C8/CC），尺寸位于段内第 3/5 字节。</summary>
        private static (int Width, int Height)? ReadJpeg(byte[] data)
        {
            if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
            {
                return null;
            }

            var index = 2;
            while (index + 9 < data.Length)
            {
                if (data[index] != 0xFF)
                {
                    index++;
                    continue;
                }

                var marker = data[index + 1];
                if (marker == 0xFF)
                {
                    index++;
                    continue;
                }

                if (marker is 0xD8 or 0xD9 or 0x01 || marker is >= 0xD0 and <= 0xD7)
                {
                    index += 2;
                    continue;
                }

                var length = Be16(data, index + 2);
                var isStartOfFrame = marker is >= 0xC0 and <= 0xCF
                    && marker is not (0xC4 or 0xC8 or 0xCC);

                if (isStartOfFrame)
                {
                    return Sanitize(Be16(data, index + 7), Be16(data, index + 5));
                }

                if (length < 2)
                {
                    return null;
                }

                index += 2 + length;
            }

            return null;
        }

        private static (int Width, int Height)? Sanitize(int width, int height) =>
            width is > 0 and <= 100_000 && height is > 0 and <= 100_000 ? (width, height) : null;
    }
}
