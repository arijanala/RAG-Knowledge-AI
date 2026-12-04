namespace RAG.Knowledge.AI.Domain;

public enum IndexingJobStatus
{
    Queued,
    Running,
    Completed,
    Failed,
    Partial
}

public sealed record IndexingJob(
    string JobId,
    string? DocumentId,
    string? FileName,
    IndexingJobStatus Status,
    int IndexedChunks,
    int TotalChunks,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt = null,
    string Stage = "Queued")
{
    public static IndexingJob Create(string? fileName) => new(
        JobId: Guid.NewGuid().ToString("N"),
        DocumentId: null,
        FileName: fileName,
        Status: IndexingJobStatus.Queued,
        IndexedChunks: 0,
        TotalChunks: 0,
        Error: null,
        CreatedAt: DateTimeOffset.UtcNow);
}
