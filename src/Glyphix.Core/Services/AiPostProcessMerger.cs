using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>
/// 合并（设计 §9）：把校验通过的编辑写回 IR。
/// 只写白名单字段（文本 / 层级 / 列表项）；真正改了内容的块才标记 <see cref="OcrBlockSource.Ai"/>，
/// 只标「不确定」或原样返回的块保持原来源。坐标、置信度、阅读顺序、页面尺寸保持原值（规范 §4.6）。
/// </summary>
public static class AiPostProcessMerger
{
    /// <param name="preserveOriginal">
    /// 是否把改写前的原文写进 <see cref="OcrBlock.OriginalText"/>（设计 §10.1，仅内存、不导出）。
    /// 只改层级/列表项/不确定标记的编辑不会记录原文，避免把「未改文本」误标成改写。
    /// </param>
    public static OcrResult Apply(
        OcrResult result,
        IReadOnlyList<AiBlockEdit> edits,
        bool preserveOriginal = false)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(edits);

        if (edits.Count == 0)
        {
            return result;
        }

        // 同一块多次出现时以最后一条为准（校验闸门已按「先到先得」拒绝重复项）。
        var byPage = edits
            .GroupBy(edit => edit.PageNumber)
            .ToDictionary(
                group => group.Key,
                group => group
                    .GroupBy(edit => edit.BlockIndex)
                    .ToDictionary(item => item.Key, item => item.Last()));

        var pages = new List<OcrPage>(result.Pages.Count);
        var changedAny = false;

        foreach (var page in result.Pages)
        {
            if (!byPage.TryGetValue(page.PageNumber, out var pageEdits))
            {
                pages.Add(page);
                continue;
            }

            var blocks = page.Blocks.ToArray();
            var changed = false;

            foreach (var (index, edit) in pageEdits)
            {
                if (index < 0 || index >= blocks.Length)
                {
                    continue;
                }

                var block = blocks[index];

                // 只算「真的改了」的字段：模型常把不需要修改的块原样返回，
                // 这类空改动既不打 AI 标、也不记原文，否则预览里会出现正文与原文完全一致的「AI 校对」。
                var textChanged = edit.Text is { } text && !string.Equals(text, block.Text, StringComparison.Ordinal);
                var levelChanged = edit.Level is { } level && level != block.Level;
                var itemsChanged = edit.Items is { } items && !items.SequenceEqual(block.Items ?? []);
                var uncertainChanged = edit.Uncertain && !block.Uncertain;

                if (!textChanged && !levelChanged && !itemsChanged && !uncertainChanged)
                {
                    continue;
                }

                blocks[index] = block with
                {
                    OriginalText = preserveOriginal && textChanged
                        ? block.Text
                        : block.OriginalText,
                    Text = edit.Text ?? block.Text,
                    Level = edit.Level ?? block.Level,
                    Items = edit.Items ?? block.Items,
                    // 只标记「不确定」不算改写：文本/层级/列表都没动时保留原来源。
                    Source = textChanged || levelChanged || itemsChanged
                        ? OcrBlockSource.Ai
                        : block.Source,
                    // 只允许置位，不允许把已有的 uncertain 清掉。
                    Uncertain = block.Uncertain || edit.Uncertain
                };
                changed = true;
            }

            changedAny |= changed;
            pages.Add(changed ? page with { Blocks = blocks } : page);
        }

        // 一条都没命中（例如索引越界）时返回原实例，避免下游做无意义的相等性比较。
        return changedAny ? result with { Pages = pages } : result;
    }
}
