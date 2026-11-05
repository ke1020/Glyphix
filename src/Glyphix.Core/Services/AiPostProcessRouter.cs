using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>
/// 路由（设计 §5）：挑出真正需要 AI 处理的块，规则先行，能不花 token 就不花。
/// 纯函数、无 IO，可离线单测。
/// </summary>
public static class AiPostProcessRouter
{
    private static readonly HashSet<OcrBlockKind> SkippedKinds =
    [
        // 辅助块：渲染层已隐藏，整理没有收益。
        OcrBlockKind.Header,
        OcrBlockKind.Footer,
        OcrBlockKind.Footnote,
        // v1 不改写代码、公式、图片说明（规范 §4.3：公式只允许修定界符，收益低风险高）。
        OcrBlockKind.Image,
        OcrBlockKind.Code,
        OcrBlockKind.Formula,
        OcrBlockKind.Other
    ];

    /// <summary>按阅读顺序返回候选块；全空文档返回空集合。</summary>
    public static IReadOnlyList<AiCandidateBlock> Select(OcrResult result, AiPostProcessOptions options)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(options);

        var candidates = new List<AiCandidateBlock>();
        foreach (var page in result.Pages)
        {
            for (var index = 0; index < page.Blocks.Count; index++)
            {
                var block = page.Blocks[index];
                if (IsCandidate(block, options))
                {
                    candidates.Add(new AiCandidateBlock(page.PageNumber, index, block));
                }
            }
        }

        return candidates;
    }

    /// <summary>单块判定：人工编辑优先、辅助/不可改写类型跳过、高置信度按阈值跳过。</summary>
    public static bool IsCandidate(OcrBlock block, AiPostProcessOptions options)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(options);

        // 人工改过的块永远优先，AI 不得覆盖（规范 §4.3）。
        if (block.Source == OcrBlockSource.Human)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(block.Text))
        {
            return false;
        }

        if (SkippedKinds.Contains(block.Kind))
        {
            return false;
        }

        // ConfidenceThreshold 默认 1.0 = 全部处理；调低后只处理低置信度块以省成本。
        return block.Confidence is not { } confidence || confidence <= options.ConfidenceThreshold;
    }
}
