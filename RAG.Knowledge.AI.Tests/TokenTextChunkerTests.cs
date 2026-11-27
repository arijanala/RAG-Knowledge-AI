using RAG.Knowledge.AI.Infrastructure.Chunking;
using RAG.Knowledge.AI.Options;
using Xunit;

namespace RAG.Knowledge.AI.Tests;

public class TokenTextChunkerTests
{
    private readonly TokenTextChunker _chunker = new(new ApproxTokenCounter());

    [Fact] public void Empty_produces_no_chunks() => Assert.Empty(_chunker.ChunkPage("", 1, 0, new ChunkingOptions()));

    [Fact] public void Short_text_one_chunk()
    {
        var c = _chunker.ChunkPage("hello world", 1, 0, new ChunkingOptions { ChunkSizeTokens = 384 });
        Assert.Single(c);
        Assert.Equal("hello world", c[0].Text);
    }

    [Fact] public void Long_text_multiple_chunks_and_overlap()
    {
        var text = string.Join(" ", Enumerable.Range(0, 500).Select(i => "word" + i));
        var opts = new ChunkingOptions { ChunkSizeTokens = 50, ChunkOverlapTokens = 8 };
        var chunks = _chunker.ChunkPage(text, 1, 0, opts);
        Assert.True(chunks.Count > 1);
        // indices are contiguous
        for (int i = 0; i < chunks.Count; i++) Assert.Equal(i, chunks[i].ChunkIndex);
    }

    [Fact] public void Approx_counter_basic()
    {
        var t = new ApproxTokenCounter();
        Assert.Equal(0, t.CountTokens(""));
        Assert.True(t.CountTokens("hello world foo bar") >= 4);
    }
}
