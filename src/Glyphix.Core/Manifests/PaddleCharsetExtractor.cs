using System.Text;

namespace Glyphix.Core.Manifests;

/// <summary>
/// 从 PaddleOCR 导出的 <c>inference.yml</c> 中提取字符字典。
/// PP-OCRv6 的 ONNX 仓库只提供 <c>inference.onnx</c> 与 <c>inference.yml</c>，
/// 字典内联在 <c>PostProcess.character_dict</c>，需要转成每行一个 token 的 keys.txt。
/// </summary>
public static class PaddleCharsetExtractor
{
    private const string CharacterDictKey = "character_dict:";

    /// <summary>提取字符列表；找不到字典或为空时返回 false。</summary>
    public static bool TryExtract(string yaml, out IReadOnlyList<string> charset)
    {
        charset = [];

        if (string.IsNullOrWhiteSpace(yaml))
        {
            return false;
        }

        var tokens = new List<string>();
        var inBlock = false;
        var keyIndent = -1;
        var readyToWrite = true;

        foreach (var rawLine in yaml.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');

            if (!inBlock)
            {
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith(CharacterDictKey, StringComparison.Ordinal))
                {
                    inBlock = true;
                    keyIndent = line.Length - trimmed.Length;
                    // 也支持 flow 风格：character_dict: ['a', 'b']
                    var inline = trimmed[CharacterDictKey.Length..].Trim();
                    if (inline.StartsWith('['))
                    {
                        tokens.AddRange(ParseFlowSequence(inline));
                        inBlock = false;
                        readyToWrite = tokens.Count > 0;
                    }
                }

                continue;
            }

            if (line.Trim().Length == 0)
            {
                continue;
            }

            var indent = line.Length - line.TrimStart().Length;
            var content = line.TrimStart();

            // Paddle 导出的 yml 里 - 与 character_dict 同缩进，因此只拒绝更浅的缩进。
            if (indent < keyIndent || !content.StartsWith("- ", StringComparison.Ordinal))
            {
                break;
            }

            tokens.Add(ParseScalar(content[2..]));
        }

        if (!readyToWrite || tokens.Count == 0)
        {
            return false;
        }

        charset = tokens;
        return true;
    }

    /// <summary>把字符列表写成每行一个 token 的字典文件内容（UTF-8 无 BOM 由调用方决定）。</summary>
    public static string ToKeysFile(IReadOnlyList<string> charset)
    {
        var builder = new StringBuilder();
        foreach (var token in charset)
        {
            builder.Append(token).Append('\n');
        }

        return builder.ToString();
    }

    private static IEnumerable<string> ParseFlowSequence(string value)
    {
        var inner = value.Trim();
        if (inner.StartsWith('['))
        {
            inner = inner[1..];
        }

        var end = inner.IndexOf(']');
        if (end >= 0)
        {
            inner = inner[..end];
        }

        foreach (var item in inner.Split(','))
        {
            var token = ParseScalar(item);
            if (token.Length > 0)
            {
                yield return token;
            }
        }
    }

    private static string ParseScalar(string value)
    {
        var text = value.Trim();
        if (text.Length >= 2 && text[0] == '\'' && text[^1] == '\'')
        {
            // YAML 单引号内的转义只有 '' → '
            return text[1..^1].Replace("''", "'", StringComparison.Ordinal);
        }

        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
        {
            return UnescapeDoubleQuoted(text[1..^1]);
        }

        return text;
    }

    private static string UnescapeDoubleQuoted(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                i++;
                builder.Append(value[i] switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    _ => value[i]
                });
                continue;
            }

            builder.Append(value[i]);
        }

        return builder.ToString();
    }
}
