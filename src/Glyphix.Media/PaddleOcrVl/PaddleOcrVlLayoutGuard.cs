namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// 版面阶段的结果体检：不少 VLM 会被「输出 bbox JSON」的提示词诱导，
/// 只回一个假框、甚至把提示词里的枚举（<c>title_1|text|table</c>）原样抄成 <c>type</c>。
/// 这类结果送去逐区域识别只会浪费一次请求，必须在解析后立即否决。
/// </summary>
internal static class PaddleOcrVlLayoutGuard
{
    /// <summary>只命中一个区域时，覆盖率低于该比例即视为假框。</summary>
    private const double SingleRegionMinCoverage = 0.4;

    public static bool IsPlausible(
        IReadOnlyList<PaddleOcrVlRegion> regions,
        int pageWidth,
        int pageHeight,
        out string reason)
    {
        if (regions.Count == 0)
        {
            reason = "没有区域";
            return false;
        }

        if (pageWidth <= 0 || pageHeight <= 0)
        {
            reason = "页面尺寸无效";
            return false;
        }

        foreach (var region in regions)
        {
            // 枚举字面量说明模型没有真正做版面检测（如实测到的 "title_1|text|table|..."）
            if (region.Type is not null && region.Type.Contains('|', StringComparison.Ordinal))
            {
                reason = $"type 是枚举字面量（{region.Type}），模型未做版面检测";
                return false;
            }
        }

        var coverage = regions.Sum(region => region.Area) / ((double)pageWidth * pageHeight);
        if (regions.Count == 1 && coverage < SingleRegionMinCoverage)
        {
            reason = $"仅 1 个区域且覆盖率 {coverage:P0}";
            return false;
        }

        reason = string.Empty;
        return true;
    }
}
