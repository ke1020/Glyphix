using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>
/// 阅读顺序（规范 §3.3）：<c>readingOrder</c> 优先，缺失的块保持原始顺序稳定排在后面。
/// 预览各视图与导出都必须走这里，禁止按 y 简单排序。
/// </summary>
public static class OcrBlockOrdering
{
    public static IReadOnlyList<OcrBlock> Order(IReadOnlyList<OcrBlock> blocks) =>
        [.. OrderWithIndex(blocks).Select(item => item.Block)];

    /// <summary>同 <see cref="Order(IReadOnlyList{OcrBlock})"/>，但保留块在原始数组中的下标（用于稳定 block id）。</summary>
    public static IReadOnlyList<(OcrBlock Block, int Index)> OrderWithIndex(IReadOnlyList<OcrBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);

        return
        [
            .. blocks
                .Select((block, index) => (Block: block, Index: index))
                .OrderBy(item => item.Block.ReadingOrder ?? int.MaxValue)
                .ThenBy(item => item.Index)
        ];
    }

    public static IReadOnlyList<OcrBlock> Order(OcrPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return Order(page.Blocks);
    }

    /// <summary>块是否需要进入正文（页眉页脚脚注默认不参与结构化正文，规范 §5.1）。</summary>
    public static bool IsAuxiliary(OcrBlock block) => block.Kind is OcrBlockKind.Header
        or OcrBlockKind.Footer
        or OcrBlockKind.Footnote;
}
