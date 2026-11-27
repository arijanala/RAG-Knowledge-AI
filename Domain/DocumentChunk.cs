namespace RAG.Knowledge.AI.Domain;

public sealed record DocumentChunk(
    int ChunkIndex,
    int PageNumber,
    string Text);

public sealed record DocumentExtraction(
    int PageCount,
    int TotalCharacters,
    List<DocumentChunk> Chunks);
