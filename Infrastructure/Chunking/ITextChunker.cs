using RAG.Knowledge.AI.Domain;
using RAG.Knowledge.AI.Options;

namespace RAG.Knowledge.AI.Infrastructure.Chunking;

public interface ITextChunker
{
    List<DocumentChunk> ChunkPage(string text, int pageNumber, int firstChunkIndex, ChunkingOptions options);

    /// <summary>Chunk across pages as one stream (cross-page overlap).</summary>
    List<DocumentChunk> ChunkDocument(IReadOnlyList<(int PageNumber, string Text)> pages, ChunkingOptions options);
}
