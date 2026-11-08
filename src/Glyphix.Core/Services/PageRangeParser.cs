namespace Glyphix.Core.Services;

/// <summary>
/// 页码范围解析（PDF 逐页渲染用）：支持 <c>1-8</c>、<c>1,3,5</c>、<c>1-3,7</c> 与单个页码。
/// 结果按页码升序去重；只保留落在 1..totalPages 内的页，越界项直接丢弃。
/// </summary>
public static class PageRangeParser
{
    /// <summary>
    /// 解析页码范围；为空/全空白视为「整份文档」。
    /// 返回空列表表示「写了范围但没有任何有效页」，由调用方给出可行动提示，不要静默改成全量。
    /// </summary>
    public static IReadOnlyList<int> Parse(string? range, int totalPages)
    {
        if (totalPages <= 0)
        {
            return [];
        }

        if (string.IsNullOrWhiteSpace(range))
        {
            return [.. Enumerable.Range(1, totalPages)];
        }

        var pages = new SortedSet<int>();
        foreach (var part in range.Replace(" ", string.Empty, StringComparison.Ordinal)
                     .Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            // 单页项（4）与范围项（4-8）分开处理：带连字符但缺一段（4-、-4、1-2-3）
            // 一律按无效项丢弃，交给界面提示修正，不猜用户意图。
            if (!part.Contains('-', StringComparison.Ordinal))
            {
                if (int.TryParse(part, out var single))
                {
                    Add(pages, single, totalPages);
                }

                continue;
            }

            var bounds = part.Split('-', StringSplitOptions.RemoveEmptyEntries);
            if (bounds.Length != 2
                || !int.TryParse(bounds[0], out var from)
                || !int.TryParse(bounds[1], out var to))
            {
                continue;
            }

            if (from > to)
            {
                (from, to) = (to, from);
            }

            // 反向范围（8-3）按升序补齐；单页跨度不会走到这里之外的逻辑。
            for (var page = Math.Max(1, from); page <= Math.Min(totalPages, to); page++)
            {
                pages.Add(page);
            }
        }

        return [.. pages];
    }

    private static void Add(SortedSet<int> pages, int page, int totalPages)
    {
        if (page >= 1 && page <= totalPages)
        {
            pages.Add(page);
        }
    }
}
