using System.Globalization;

namespace Glyphix.Core.Services;

/// <summary>
/// 模型/引擎版本比较（设计文档 §22.1）。支持 "5.0.2"、"v1.2.7"、"1.3.0-beta.1" 形式；
/// 无法解析的版本按“不更新”处理，避免把清单异常变成误升级。
/// </summary>
public static class VersionComparer
{
    public static bool TryParse(string? version, out IReadOnlyList<int> numbers, out string? prerelease)
    {
        numbers = [];
        prerelease = null;

        if (string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        var text = version.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        var plus = text.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            text = text[..plus];
        }

        var dash = text.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            prerelease = text[(dash + 1)..];
            text = text[..dash];
        }

        var parts = text.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        var parsed = new List<int>(parts.Length);
        foreach (var part in parts)
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                return false;
            }

            parsed.Add(value);
        }

        numbers = parsed;
        return true;
    }

    /// <summary>比较两个版本：负数表示 left 更旧，0 表示相等，正数表示 left 更新。</summary>
    public static int Compare(string? left, string? right)
    {
        var leftOk = TryParse(left, out var leftNumbers, out var leftPre);
        var rightOk = TryParse(right, out var rightNumbers, out var rightPre);

        if (!leftOk && !rightOk)
        {
            return 0;
        }

        if (!leftOk)
        {
            return -1;
        }

        if (!rightOk)
        {
            return 1;
        }

        var length = Math.Max(leftNumbers.Count, rightNumbers.Count);
        for (var i = 0; i < length; i++)
        {
            var l = i < leftNumbers.Count ? leftNumbers[i] : 0;
            var r = i < rightNumbers.Count ? rightNumbers[i] : 0;
            if (l != r)
            {
                return l.CompareTo(r);
            }
        }

        // 正式版高于同号预发布版
        if (leftPre is null && rightPre is null)
        {
            return 0;
        }

        if (leftPre is null)
        {
            return 1;
        }

        if (rightPre is null)
        {
            return -1;
        }

        return string.CompareOrdinal(leftPre, rightPre);
    }

    public static bool IsNewer(string? candidate, string? current) => Compare(candidate, current) > 0;
}
