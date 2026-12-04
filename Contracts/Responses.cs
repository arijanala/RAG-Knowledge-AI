namespace RAG.Knowledge.AI.Contracts;

/// <summary>Stable, trimmed citation DTO. Replaces the old verbose `sources` shape; `source`/`id`/`similarityScore` removed.</summary>
public sealed record CitationDto(
    string? DocumentId,
    string? FileName,
    int? PageNumber,
    int? ChunkIndex,
    double Score,
    string? Text,
    /// <summary>Relative link to the stored PDF: /api/v1/documents/{id}/file#page=N</summary>
    string? SourceUrl = null,
    /// <summary>The [Source N] number used in the answer, so the UI can map labels to links.</summary>
    int SourceNumber = 0);

public sealed record ChatResponse(
    string Answer,
    string Model,
    PerformanceMeta? Performance = null);

public sealed record SearchResponse(
    string Query,
    int ResultCount,
    List<CitationDto> Results,
    long SearchTimeMs);

public sealed record AskResponse(
    string Answer,
    AnswerStatus Status,
    string Model,
    PerformanceMeta? Performance = null,
    string? Notice = null,
    List<CitationDto>? Citations = null);

public enum AnswerStatus
{
    Answered,
    InsufficientEvidence,
    RetrievalOnly       // LLM unavailable/empty; no synthesized answer
}

public sealed record PerformanceMeta(
    long TotalTimeMs,
    long EmbeddingTimeMs,
    long RetrievalTimeMs,
    long GenerationTimeMs,
    int PromptTokens,
    int GeneratedTokens,
    double TokensPerSecond);

public sealed record PreviewResponse(
    string FileName,
    int PageCount,
    int TotalCharacters,
    int ChunkCount,
    List<DocumentChunkDto> Chunks);

public sealed record DocumentChunkDto(int ChunkIndex, int PageNumber, string Text);

public sealed record IndexResponse(
    string Message,
    string DocumentId,
    string? FileName,
    int PageCount,
    int TotalCharacters,
    int IndexedChunks,
    string DocumentHash,
    int DocumentVersion,
    string Collection,
    long ElapsedMs,
    List<string> Warnings);

public sealed record IndexingJobResponse(
    string JobId,
    string? DocumentId,
    string? FileName,
    string Status,
    int IndexedChunks,
    int TotalChunks,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    string Stage);

public sealed record DeleteDocumentResponse(string DocumentId, long DeletedPoints, string Message);

public sealed record HealthResponse(string Status, Dictionary<string, string> Checks, string Version);
