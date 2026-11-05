namespace Glyphix.Core.Services;

/// <summary>
/// 从模型返回的文本里取出 JSON 对象（设计 §7.3）：兼容 ```json 围栏与前后说明文字。
/// 纯函数，解析交给调用方（这里只做裁剪）。
/// </summary>
public static class AiJsonExtractor
{
    private const string Fence = "```";

    /// <summary>取第一个 <c>{</c> 到最后一个 <c>}</c> 的内容；找不到返回 null。</summary>
    public static string? Extract(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var text = content.Trim();

        if (text.StartsWith(Fence, StringComparison.Ordinal))
        {
            var firstNewline = text.IndexOf('\n', StringComparison.Ordinal);
            if (firstNewline >= 0)
            {
                text = text[(firstNewline + 1)..];
            }

            var closing = text.LastIndexOf(Fence, StringComparison.Ordinal);
            if (closing >= 0)
            {
                text = text[..closing];
            }

            text = text.Trim();
        }

        var start = text.IndexOf('{', StringComparison.Ordinal);
        var end = text.LastIndexOf('}');

        return start >= 0 && end > start ? text[start..(end + 1)] : null;
    }
}
