using System.Globalization;
using System.Text;
using System.Text.Json;
using Glyphix.Core.Domain;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// 解析 VLM 直接返回的结构化块（JSON，带 <c>bbox</c> / <c>type</c> / <c>text</c>）。
/// MiniCPM 系模型即使提示词要求 Markdown，也常返回
/// <c>[{"bbox":[x1,y1,x2,y2],"type":"title","text":"..."}]</c> 这类带真实坐标的结果：
/// 这类输出必须按坐标与类型还原版面，否则会退化成「一个整页纯文本块」——
/// HTML 没有标题/表格结构，叠加视图的位置也全是估算值。
/// </summary>
internal static class PaddleOcrVlStructuredParser
{
    /// <summary>常见的外层数组字段名（模型包装层级不统一）。</summary>
    private static readonly string[] ArrayKeys =
    [
        "blocks", "lines", "elements", "items", "regions", "spans", "paragraphs",
        "texts", "results", "result", "data", "children", "layout", "pages"
    ];

    private static readonly string[] TextKeys =
        ["text", "content", "latex", "transcription", "recognized_text", "value", "line"];

    private static readonly string[] TypeKeys =
        ["type", "label", "category", "kind", "class", "tag", "role", "element_type", "block_type", "layout_type"];

    private static readonly string[] BoxKeys =
        ["bbox", "box", "bounds", "rect", "region", "coords", "coordinates", "position", "poly", "polygon"];

    private static readonly string[] ConfidenceKeys = ["confidence", "score", "prob", "probability"];

    private const int MaxDepth = 8;

    /// <summary>
    /// 尝试按结构化 JSON 解析；不是 JSON 或没有任何可识别块时返回 false，由调用方回落到 Markdown 解析。
    /// </summary>
    public static bool TryParse(string? output, int pageWidth, int pageHeight, out IReadOnlyList<OcrBlock> blocks)
    {
        blocks = [];
        if (string.IsNullOrWhiteSpace(output))
        {
            return false;
        }

        if (!TryReadDocument(output, requireText: true, out var raw))
        {
            return false;
        }

        var width = pageWidth > 0 ? pageWidth : 1000;
        var height = pageHeight > 0 ? pageHeight : 1414;
        blocks = BuildBlocks(raw, width, height);
        return blocks.Count > 0;
    }

    /// <summary>
    /// 只取版面区域（<c>type</c> + <c>bbox</c>，不要求文本）：MiniCPM 这类模型被要求输出「仅框」时可用，
    /// 之后逐区域裁剪再识别，就能同时拿到真实坐标与文本。
    /// </summary>
    public static bool TryParseRegions(
        string? output,
        int pageWidth,
        int pageHeight,
        out IReadOnlyList<PaddleOcrVlRegion> regions)
    {
        regions = [];
        if (!TryReadDocument(output, requireText: false, out var raw))
        {
            return false;
        }

        var width = pageWidth > 0 ? pageWidth : 1000;
        var height = pageHeight > 0 ? pageHeight : 1414;
        var placed = PlaceOrdered(raw, width, height);

        var list = new List<PaddleOcrVlRegion>(placed.Count);
        for (var index = 0; index < placed.Count; index++)
        {
            var (item, box) = placed[index];
            var (kind, level) = MapKind(item.Type);
            list.Add(new PaddleOcrVlRegion(kind, level, box.X1, box.Y1, box.Width, box.Height, index + 1)
            {
                Type = item.Type
            });
        }

        regions = list;
        return list.Count > 0;
    }

    /// <summary>解析模型输出；<paramref name="requireText"/> 为 false 时允许只有框与类型的区域。</summary>
    private static bool TryReadDocument(string? output, bool requireText, out List<RawBlock> raw)
    {
        raw = [];
        if (string.IsNullOrWhiteSpace(output))
        {
            return false;
        }

        var json = StripCodeFence(output);
        if (json.Length < 2 || (json[0] != '[' && json[0] != '{'))
        {
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });
        }
        catch (JsonException)
        {
            return false;
        }

        using (document)
        {
            Collect(document.RootElement, raw, requireText, 0);
        }

        return raw.Count > 0;
    }

    /// <summary>模型常把 JSON 包在 ```json 代码块里。</summary>
    private static string StripCodeFence(string output)
    {
        var text = output.Trim();
        if (!text.StartsWith("```", StringComparison.Ordinal))
        {
            return text;
        }

        var firstLineEnd = text.IndexOf('\n');
        if (firstLineEnd < 0)
        {
            return string.Empty;
        }

        var body = text[(firstLineEnd + 1)..];
        var closing = body.LastIndexOf("```", StringComparison.Ordinal);
        return (closing >= 0 ? body[..closing] : body).Trim();
    }

    /// <summary>递归遍历：对象自身是块就收下，否则继续往数组/嵌套对象里找。</summary>
    private static void Collect(JsonElement element, List<RawBlock> blocks, bool requireText, int depth)
    {
        if (depth > MaxDepth)
        {
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    Collect(child, blocks, requireText, depth + 1);
                }

                break;

            case JsonValueKind.Object:
                if (TryReadBlock(element, requireText, out var block))
                {
                    blocks.Add(block);
                    return;
                }

                // 只沿已知的外层数组字段下钻，避免把任意嵌套值当成块
                var descended = false;
                foreach (var key in ArrayKeys)
                {
                    if (element.TryGetProperty(key, out var nested)
                        && (nested.ValueKind is JsonValueKind.Array or JsonValueKind.Object))
                    {
                        Collect(nested, blocks, requireText, depth + 1);
                        descended = true;
                    }
                }

                if (!descended)
                {
                    foreach (var property in element.EnumerateObject())
                    {
                        if (property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                        {
                            Collect(property.Value, blocks, requireText, depth + 1);
                        }
                    }
                }

                break;
        }
    }

    private static bool TryReadBlock(JsonElement element, bool requireText, out RawBlock block)
    {
        block = default;

        var text = ReadText(element);
        if (requireText && string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        // 只认「有文本 + 有盒子/类型」的对象，避免把 page_size 之类的元数据当块
        var hasBox = TryReadBox(element, out var box);
        var hasType = TryReadString(element, out var type, TypeKeys);
        if (!hasBox && !hasType)
        {
            return false;
        }

        // 只要版面区域时，必须是「框 + 类型」，纯文本框的对象不算区域
        if (!requireText && (!hasBox || !hasType))
        {
            return false;
        }

        block = new RawBlock(
            text?.Trim() ?? string.Empty,
            hasType ? type : null,
            hasBox ? box : null,
            TryReadDouble(element, ConfidenceKeys));
        return true;
    }

    private static string? ReadText(JsonElement element)
    {
        if (!TryReadString(element, out var text, TextKeys))
        {
            return null;
        }

        // 少数实现把 text 做成 [{text:"..."}] 的分段数组
        if (text.Length == 0 && TryFindProperty(element, TextKeys[0], out var value)
                             && value.ValueKind == JsonValueKind.Array)
        {
            var builder = new StringBuilder();
            foreach (var part in value.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.String)
                {
                    builder.Append(part.GetString());
                }
                else if (part.ValueKind == JsonValueKind.Object
                         && TryReadString(part, out var inner, TextKeys))
                {
                    builder.Append(inner);
                }
            }

            return builder.ToString();
        }

        return text;
    }

    private static bool TryReadBox(JsonElement element, out Box box)
    {
        foreach (var key in BoxKeys)
        {
            if (TryFindProperty(element, key, out var value) && TryReadBoxValue(value, out box))
            {
                return true;
            }
        }

        // 与 bbox 平级的 x / y / width / height 写法
        return TryReadBoxValue(element, out box);
    }

    private static bool TryReadBoxValue(JsonElement value, out Box box)
    {
        box = default;

        switch (value.ValueKind)
        {
            case JsonValueKind.Array:
            {
                var numbers = new List<double>();
                var nested = false;
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Number)
                    {
                        numbers.Add(item.GetDouble());
                    }
                    else if (item.ValueKind == JsonValueKind.Array)
                    {
                        nested = true;
                        if (TryReadBoxValue(item, out var point))
                        {
                            numbers.Add(point.X1);
                            numbers.Add(point.Y1);
                        }
                    }
                }

                if (numbers.Count < 4)
                {
                    return false;
                }

                // 多边形顶点：[x1,y1,x2,y2,...] 取外接矩形
                return nested || numbers.Count > 4
                    ? FromRect(numbers.Min(), numbers.Where((_, i) => i % 2 == 1).Min(),
                        numbers.Where((_, i) => i % 2 == 0).Max(), numbers.Where((_, i) => i % 2 == 1).Max(), out box)
                    : FromRect(numbers[0], numbers[1], numbers[2], numbers[3], out box);
            }

            case JsonValueKind.Object:
            {
                var x1 = TryReadDouble(value, ["x1", "xmin", "left", "l", "x0"]);
                var y1 = TryReadDouble(value, ["y1", "ymin", "top", "t", "y0"]);
                var x2 = TryReadDouble(value, ["x2", "xmax", "right", "r"]);
                var y2 = TryReadDouble(value, ["y2", "ymax", "bottom", "b"]);

                if (x1 is { } left && y1 is { } top && x2 is { } right && y2 is { } bottom)
                {
                    return FromRect(left, top, right, bottom, out box);
                }

                var x = TryReadDouble(value, ["x", "left", "xmin"]);
                var y = TryReadDouble(value, ["y", "top", "ymin"]);
                var w = TryReadDouble(value, ["width", "w"]);
                var h = TryReadDouble(value, ["height", "h"]);

                return x is { } px && y is { } py && w is { } pw && h is { } ph
                       && pw > 0 && ph > 0
                       && FromRect(px, py, px + pw, py + ph, out box);
            }

            default:
                return false;
        }
    }

    private static bool FromRect(double x1, double y1, double x2, double y2, out Box box)
    {
        box = default;
        if (!double.IsFinite(x1) || !double.IsFinite(y1) || !double.IsFinite(x2) || !double.IsFinite(y2))
        {
            return false;
        }

        box = new Box(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
        return box.Width > 0 && box.Height > 0;
    }

    /// <summary>把原始坐标换算到页面像素，并按「行进、行内左到右」排序。</summary>
    private static List<(RawBlock Raw, Box Box)> PlaceOrdered(List<RawBlock> raw, int width, int height)
    {
        var boxed = raw.Where(block => block.Box is not null).ToList();
        var (scaleX, scaleY) = DetermineScale(boxed, width, height);

        var placed = new List<(RawBlock Raw, Box Box)>();
        foreach (var block in boxed)
        {
            var source = block.Box!.Value;
            var x1 = Math.Clamp(source.X1 * scaleX, 0, width);
            var y1 = Math.Clamp(source.Y1 * scaleY, 0, height);
            var x2 = Math.Clamp(source.X2 * scaleX, 0, width);
            var y2 = Math.Clamp(source.Y2 * scaleY, 0, height);
            if (x2 - x1 < 1 || y2 - y1 < 1)
            {
                continue;
            }

            placed.Add((block, new Box(x1, y1, x2, y2)));
        }

        var ordered = new List<(RawBlock Raw, Box Box)>(placed.Count);
        foreach (var group in GroupRows(placed))
        {
            ordered.AddRange(group);
        }

        return ordered;
    }

    /// <summary>按坐标生成块；没有坐标的块堆到已定位区域下方。</summary>
    private static List<OcrBlock> BuildBlocks(List<RawBlock> raw, int width, int height)
    {
        var result = new List<OcrBlock>(raw.Count);
        var order = 1;
        var bottom = 0.0;

        foreach (var (block, box) in PlaceOrdered(raw, width, height))
        {
            result.Add(Create(block, box.X1, box.Y1, box.Width, box.Height, order++));
            bottom = Math.Max(bottom, box.Y2);
        }

        // 没有坐标的块按原文顺序堆到已定位区域下方（整页宽，按行数估高）
        foreach (var block in raw.Where(block => block.Box is null))
        {
            var lineCount = Math.Max(1, block.Text.Count(c => c == '\n') + 1);
            var blockHeight = (double)Math.Max(
                PaddleOcrVlOutputParser.LineHeight,
                lineCount * PaddleOcrVlOutputParser.LineHeight);
            if (bottom + blockHeight > height)
            {
                blockHeight = Math.Max(1.0, height - bottom);
            }

            if (blockHeight < 1)
            {
                break;
            }

            result.Add(Create(block, 0, bottom, width, blockHeight, order++));
            bottom += blockHeight;
        }

        return result;
    }

    /// <summary>
    /// 判断坐标空间：全为 0–1 视为归一化；超出页面尺寸且不超过 1000 视为 0–1000 归一化；其余按像素。
    /// </summary>
    private static (double ScaleX, double ScaleY) DetermineScale(List<RawBlock> boxed, int width, int height)
    {
        var maxX = 0.0;
        var maxY = 0.0;
        foreach (var block in boxed)
        {
            var box = block.Box!.Value;
            maxX = Math.Max(maxX, box.X2);
            maxY = Math.Max(maxY, box.Y2);
        }

        if (maxX <= 0 || maxY <= 0)
        {
            return (1, 1);
        }

        if (maxX <= 1 && maxY <= 1)
        {
            return (width, height);
        }

        // 页面明显大于 1000 且坐标都不超过 1000：按 0–1000 归一化（Qwen 系常见）。
        // 页面本身就在 1000 上下时两种解释几乎等价，按像素处理更安全。
        if (maxX <= 1000.5 && maxY <= 1000.5 && (width >= 1500 || height >= 1500))
        {
            return (width / 1000.0, height / 1000.0);
        }

        return (1, 1);
    }

    /// <summary>按「同一行的中心线高度接近」分组，组内左到右，组间上到下。</summary>
    private static List<List<(RawBlock Raw, Box Box)>> GroupRows(List<(RawBlock Raw, Box Box)> placed)
    {
        var rows = new List<List<(RawBlock Raw, Box Box)>>();
        if (placed.Count == 0)
        {
            return rows;
        }

        var tolerance = Math.Max(4, MedianHeight(placed) * 0.6);
        foreach (var item in placed.OrderBy(item => item.Box.CenterY))
        {
            var row = rows.FirstOrDefault(candidate =>
                Math.Abs(candidate[0].Box.CenterY - item.Box.CenterY) <= tolerance);

            if (row is null)
            {
                rows.Add([item]);
            }
            else
            {
                row.Add(item);
            }
        }

        foreach (var row in rows)
        {
            row.Sort((left, right) => left.Box.X1.CompareTo(right.Box.X1));
        }

        return [.. rows.OrderBy(row => row[0].Box.CenterY)];
    }

    private static double MedianHeight(List<(RawBlock Raw, Box Box)> placed)
    {
        var heights = placed.Select(item => item.Box.Height).OrderBy(value => value).ToList();
        return heights[heights.Count / 2];
    }

    private static OcrBlock Create(RawBlock raw, double x, double y, double width, double height, int order)
    {
        var (kind, level) = MapKind(raw.Type);
        var text = kind switch
        {
            OcrBlockKind.Title => raw.Text.TrimStart('#', ' '),
            // 结构化 JSON 里的表格同样是 HTML / OTSL 原文，统一转成 Markdown 管道表格
            OcrBlockKind.Table => PaddleOcrVlOutputParser.ConvertTables(raw.Text),
            _ => raw.Text
        };

        return new OcrBlock(text, x, y, width, height, raw.Confidence, kind)
        {
            Level = level,
            ReadingOrder = order
        };
    }

    /// <summary>模型标签 → IR 块类型；标签缺失或不认识时按正文处理。</summary>
    private static (OcrBlockKind Kind, int? Level) MapKind(string? type)
    {
        var value = type?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(value))
        {
            return (OcrBlockKind.Text, null);
        }

        if (value.Contains("title", StringComparison.Ordinal) || value.Contains("heading", StringComparison.Ordinal))
        {
            return (OcrBlockKind.Title, TitleLevel(value));
        }

        if (value.Contains("table", StringComparison.Ordinal)
            || value.Contains("chart", StringComparison.Ordinal)
            || value.Contains("sheet", StringComparison.Ordinal))
        {
            return (OcrBlockKind.Table, null);
        }

        if (value.Contains("formula", StringComparison.Ordinal)
            || value.Contains("equation", StringComparison.Ordinal)
            || value.Contains("latex", StringComparison.Ordinal)
            || value.Contains("math", StringComparison.Ordinal))
        {
            return (OcrBlockKind.Formula, null);
        }

        if (value.Contains("list", StringComparison.Ordinal) || value.Contains("bullet", StringComparison.Ordinal))
        {
            return (OcrBlockKind.List, null);
        }

        if (value is "code" or "algorithm" || value.Contains("code_block", StringComparison.Ordinal))
        {
            return (OcrBlockKind.Code, null);
        }

        if (value.Contains("key_value", StringComparison.Ordinal)
            || value is "kv" or "field" or "form"
            || value.Contains("keyvalue", StringComparison.Ordinal))
        {
            return (OcrBlockKind.KeyValue, null);
        }

        if (value.Contains("footnote", StringComparison.Ordinal))
        {
            return (OcrBlockKind.Footnote, null);
        }

        if (value.Contains("header", StringComparison.Ordinal) || value.Contains("page_number", StringComparison.Ordinal))
        {
            return (OcrBlockKind.Header, null);
        }

        if (value.Contains("footer", StringComparison.Ordinal))
        {
            return (OcrBlockKind.Footer, null);
        }

        if (value.Contains("image", StringComparison.Ordinal)
            || value.Contains("figure", StringComparison.Ordinal)
            || value.Contains("picture", StringComparison.Ordinal)
            || value.Contains("seal", StringComparison.Ordinal)
            || value.Contains("stamp", StringComparison.Ordinal)
            || value.Contains("logo", StringComparison.Ordinal))
        {
            return (OcrBlockKind.Image, null);
        }

        return value.Contains("text", StringComparison.Ordinal)
               || value.Contains("paragraph", StringComparison.Ordinal)
               || value.Contains("caption", StringComparison.Ordinal)
               || value.Contains("reference", StringComparison.Ordinal)
               || value.Contains("number", StringComparison.Ordinal)
            ? (OcrBlockKind.Text, null)
            : (OcrBlockKind.Other, null);
    }

    /// <summary>从 <c>h3</c> / <c>title_2</c> / <c>heading-3</c> 之类的标签里取标题层级。</summary>
    private static int TitleLevel(string value)
    {
        foreach (var ch in value)
        {
            if (ch is >= '1' and <= '6')
            {
                return ch - '0';
            }
        }

        // 主标题（doc_title / page_title）用 1 级，其余副标题用 2 级
        return value.Contains("sub", StringComparison.Ordinal) ? 2 : 1;
    }

    private static bool TryFindProperty(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (element.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        return false;
    }

    private static bool TryReadString(JsonElement element, out string value, params string[] names)
    {
        value = string.Empty;
        foreach (var name in names)
        {
            if (TryFindProperty(element, name, out var candidate) && candidate.ValueKind == JsonValueKind.String)
            {
                value = candidate.GetString() ?? string.Empty;
                return true;
            }
        }

        return false;
    }

    private static double? TryReadDouble(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!TryFindProperty(element, name, out var candidate))
            {
                continue;
            }

            if (candidate.ValueKind == JsonValueKind.Number && candidate.TryGetDouble(out var number))
            {
                return number;
            }

            if (candidate.ValueKind == JsonValueKind.String
                && double.TryParse(candidate.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
            {
                return number;
            }
        }

        return null;
    }

    private readonly record struct Box(double X1, double Y1, double X2, double Y2)
    {
        public double Width => X2 - X1;

        public double Height => Y2 - Y1;

        public double CenterY => (Y1 + Y2) / 2;
    }

    private readonly record struct RawBlock(string Text, string? Type, Box? Box, double? Confidence);
}
