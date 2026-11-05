using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>分片（设计 §6）：块数/字符数双上限、表格块不跨片。</summary>
public sealed class AiPostProcessChunkerTests
{
    private static AiCandidateBlock Candidate(int index, int length, OcrBlockKind kind = OcrBlockKind.Text) =>
        new(1, index, new OcrBlock(new string('字', length), 0, 0, 10, 10, 0.9, kind));

    [Fact]
    public void Split_RespectsBlockLimit()
    {
        var candidates = Enumerable.Range(0, 5).Select(index => Candidate(index, 4)).ToArray();
        var options = new AiPostProcessOptions { MaxBlocksPerChunk = 2, MaxCharsPerChunk = 1000 };

        var chunks = AiPostProcessChunker.Split(candidates, options);

        Assert.Equal(3, chunks.Count);
        Assert.Equal(new[] { 2, 2, 1 }, chunks.Select(chunk => chunk.Blocks.Count));
        Assert.Equal(new[] { 0, 1, 2 }, chunks.Select(chunk => chunk.Index));
    }

    [Fact]
    public void Split_RespectsCharLimit()
    {
        var candidates = new[] { Candidate(0, 60), Candidate(1, 60), Candidate(2, 60) };
        var options = new AiPostProcessOptions { MaxBlocksPerChunk = 10, MaxCharsPerChunk = 100 };

        var chunks = AiPostProcessChunker.Split(candidates, options);

        Assert.Equal(3, chunks.Count);
    }

    [Fact]
    public void Split_IsolatesTableBlocks()
    {
        var candidates = new[]
        {
            Candidate(0, 10),
            Candidate(1, 10, OcrBlockKind.Table),
            Candidate(2, 10)
        };
        var options = new AiPostProcessOptions { MaxBlocksPerChunk = 10, MaxCharsPerChunk = 1000 };

        var chunks = AiPostProcessChunker.Split(candidates, options);

        Assert.Equal(3, chunks.Count);
        Assert.All(chunks, chunk => Assert.Single(chunk.Blocks));
        Assert.Equal(OcrBlockKind.Table, chunks[1].Blocks[0].Block.Kind);
    }

    [Fact]
    public void Split_KeepsOversizedTableAlone()
    {
        var candidates = new[] { Candidate(0, 5000, OcrBlockKind.Table), Candidate(1, 10) };
        var options = new AiPostProcessOptions { MaxBlocksPerChunk = 10, MaxCharsPerChunk = 100 };

        var chunks = AiPostProcessChunker.Split(candidates, options);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(5000, chunks[0].Blocks[0].Block.Text!.Length);
    }

    [Fact]
    public void Split_EmptyInput_ReturnsNoChunks()
    {
        Assert.Empty(AiPostProcessChunker.Split([], new AiPostProcessOptions()));
    }

    [Fact]
    public void Split_SingleCandidate_ReturnsOneChunk()
    {
        var chunks = AiPostProcessChunker.Split([Candidate(0, 10)], new AiPostProcessOptions());

        var chunk = Assert.Single(chunks);
        Assert.Equal(0, chunk.Index);
        Assert.Single(chunk.Blocks);
    }
}
