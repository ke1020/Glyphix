using System.Text.Json;
using Glyphix.Core.Domain;

namespace Glyphix.Ai.PostProcess;

/// <summary>模型返回的 <c>notes</c> 条目（设计 §7.2）：只用于置 <c>Uncertain</c>，不改内容。</summary>
internal sealed record AiParsedNote(int PageNumber, int BlockIndex, bool Uncertain, string? Reason);

/// <summary>一次分片的解析结果：块级编辑 + 不确定标记。</summary>
internal sealed record AiParsedResponse(
    IReadOnlyList<AiBlockEdit> Edits,
    IReadOnlyList<AiParsedNote> Notes);

/// <summary>
/// 响应解析（设计 §7.3）：剥围栏、容忍前后杂讯，只认 <c>page</c>/<c>index</c> 存在的条目，
/// 未知字段一律忽略（向前兼容）。解析失败由调用方做 fail-open。
/// </summary>
internal static class AiResponseParser
{
    public static bool TryParse(string? content, out AiParsedResponse response)
    {
        response = new AiParsedResponse([], []);
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        if (!TryParseObject(content, out var root))
        {
            return false;
        }

        // 顶层不是对象，或 blocks 不是数组：整片放弃（设计 §7.3）。
        if (!root.TryGetProperty("blocks", out var blocks) || blocks.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var edits = new List<AiBlockEdit>();
        foreach (var element in blocks.EnumerateArray())
        {
            if (TryReadEdit(element, out var edit))
            {
                edits.Add(edit);
            }
        }

        response = new AiParsedResponse(edits, ReadNotes(root));
        return true;
    }

    private static bool TryParseObject(string content, out JsonElement root)
    {
        root = default;

        // 1) 原样解析（json mode 正常路径）。
        if (TryParseJson(StripFence(content), out root))
        {
            return true;
        }

        // 2) 端点不支持 response_format 时，content 里可能裹着说明文字：取第一个 { 到最后一个 } 再试一次。
        var text = StripFence(content);
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        return start >= 0 && end > start && TryParseJson(text[start..(end + 1)], out root);
    }

    private static bool TryParseJson(string text, out JsonElement root)
    {
        root = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            // 元素随 document 释放失效，这里整体克隆一份供后续读取。
            root = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>去掉 ```json 围栏；没有围栏时原样返回。</summary>
    internal static string StripFence(string value)
    {
        var trimmed = value.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var firstLineEnd = trimmed.IndexOf('\n');
        if (firstLineEnd < 0)
        {
            return string.Empty;
        }

        var body = trimmed[(firstLineEnd + 1)..];
        var closing = body.LastIndexOf("```", StringComparison.Ordinal);
        if (closing >= 0)
        {
            body = body[..closing];
        }

        return body.Trim();
    }

    private static bool TryReadEdit(JsonElement element, out AiBlockEdit edit)
    {
        edit = null!;
        if (element.ValueKind != JsonValueKind.Object
            || !TryReadInt(element, "page", out var page)
            || !TryReadInt(element, "index", out var index))
        {
            // page/index 缺失 = 无效条目：忽略该条，不影响其他条目。
            return false;
        }

        var text = TryReadString(element, "text");
        var level = TryReadInt(element, "level", out var parsedLevel) ? parsedLevel : (int?)null;
        var items = TryReadItems(element);
        var table = TryReadTable(element);
        var uncertain = element.TryGetProperty("uncertain", out var uncertainElement)
                        && uncertainElement.ValueKind == JsonValueKind.True;

        if (text is null && level is null && items is null && table is null && !uncertain)
        {
            return false;
        }

        edit = new AiBlockEdit(page, index, text, level, items, table, uncertain);
        return true;
    }

    private static IReadOnlyList<AiParsedNote> ReadNotes(JsonElement root)
    {
        if (!root.TryGetProperty("notes", out var notes) || notes.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var parsed = new List<AiParsedNote>();
        foreach (var element in notes.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || !TryReadInt(element, "page", out var page)
                || !TryReadInt(element, "index", out var index))
            {
                continue;
            }

            // 缺省视为「不确定」：notes 本身就是模型表达犹豫的通道。
            var uncertain = !element.TryGetProperty("uncertain", out var uncertainElement)
                            || uncertainElement.ValueKind != JsonValueKind.False;

            parsed.Add(new AiParsedNote(page, index, uncertain, TryReadString(element, "reason")));
        }

        return parsed;
    }

    private static bool TryReadInt(JsonElement element, string name, out int value)
    {
        value = 0;
        if (!element.TryGetProperty(name, out var property))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.Number)
        {
            return property.TryGetInt32(out value);
        }

        // 容忍模型把数字写成字符串。
        return property.ValueKind == JsonValueKind.String
               && int.TryParse(property.GetString(), out value);
    }

    private static string? TryReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static IReadOnlyList<string>? TryReadItems(JsonElement element)
    {
        if (!element.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var values = new List<string>();
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            values.Add(item.GetString() ?? string.Empty);
        }

        return values;
    }

    private static IReadOnlyList<IReadOnlyList<string>>? TryReadTable(JsonElement element)
    {
        if (!element.TryGetProperty("table", out var table) || table.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var rows = new List<IReadOnlyList<string>>();
        foreach (var row in table.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var cells = new List<string>();
            foreach (var cell in row.EnumerateArray())
            {
                if (cell.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                cells.Add(cell.GetString() ?? string.Empty);
            }

            rows.Add(cells);
        }

        return rows;
    }
}
