namespace Glyphix.Media.LlamaCpp;

/// <summary>
/// 批次/任务级引擎选项（<c>EngineOptions</c>）的宽松读取：键名大小写不敏感，
/// 空值或非法值返回 null，由调用方回落到模型级默认。
/// </summary>
internal static class EngineOptionReader
{
    public static bool? ReadBool(IReadOnlyDictionary<string, string>? options, string key)
    {
        if (!TryGet(options, key, out var value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "yes" or "on" => true,
            "0" or "false" or "no" or "off" => false,
            _ => null
        };
    }

    public static bool TryGet(IReadOnlyDictionary<string, string>? options, string key, out string value)
    {
        value = string.Empty;
        if (options is null || options.Count == 0)
        {
            return false;
        }

        if (options.TryGetValue(key, out var direct) && !string.IsNullOrWhiteSpace(direct))
        {
            value = direct.Trim();
            return true;
        }

        foreach (var pair in options)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(pair.Value))
            {
                value = pair.Value.Trim();
                return true;
            }
        }

        return false;
    }
}
