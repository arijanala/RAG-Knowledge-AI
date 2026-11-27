namespace RAG.Knowledge.AI.Domain;

public sealed record RetrievedChunk(
    string? Id,
    double Score,
    string? DocumentId,
    string? FileName,
    int? ChunkIndex,
    int? PageNumber,
    string? Text,
    string? TenantId = null);
