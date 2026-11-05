using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>
/// 分片（设计 §6）：按「块数 + 字符数」双上限切片，表格块不与其他块同片。
/// 纯函数、无 IO；片内保持阅读顺序，片序号从 0 递增。
/// </summary>
public static class AiPostProcessChunker
{
    public static IReadOnlyList<AiChunk> Split(
        IReadOnlyList<AiCandidateBlock> candidates,
        AiPostProcessOptions options)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(options);

        var maxBlocks = Math.Max(1, options.MaxBlocksPerChunk);
        var maxChars = Math.Max(1, options.MaxCharsPerChunk);

        var chunks = new List<AiChunk>();
        var current = new List<AiCandidateBlock>();
        var chars = 0;

        foreach (var candidate in candidates)
        {
            var length = candidate.Block.Text?.Length ?? 0;
            var isTable = candidate.Block.Kind == OcrBlockKind.Table;

            if (current.Count == 0)
            {
                current.Add(candidate);
                chars = length;
                continue;
            }

            // 表格块两侧都强制换片：表格结构敏感，混在段落片里容易被模型改动行列。
            if (isTable
                || current[^1].Block.Kind == OcrBlockKind.Table
                || current.Count >= maxBlocks
                || chars + length > maxChars)
            {
                chunks.Add(new AiChunk(chunks.Count, current));
                current = [candidate];
                chars = length;
                continue;
            }

            current.Add(candidate);
            chars += length;
        }

        if (current.Count > 0)
        {
            chunks.Add(new AiChunk(chunks.Count, current));
        }

        return chunks;
    }
}
