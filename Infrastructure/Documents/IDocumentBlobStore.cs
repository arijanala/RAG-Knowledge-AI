namespace RAG.Knowledge.AI.Infrastructure.Documents;

public sealed record StoredDocument(
    string DocumentId,
    string FileName,
    string ContentType,
    byte[] Bytes,
    int DocumentVersion,
    DateTimeOffset StoredAt);

public interface IDocumentBlobStore
{
    /// <summary>Atomically stores the source PDF and its display metadata.</summary>
    Task SaveAsync(
        string documentId,
        string? tenantId,
        string fileName,
        string? contentType,
        int documentVersion,
        byte[] bytes,
        CancellationToken cancellationToken);

    Task<StoredDocument?> ReadAsync(string documentId, string? tenantId, CancellationToken cancellationToken);

    /// <summary>Returns true when at least one stored file was removed.</summary>
    Task<bool> DeleteAsync(string documentId, string? tenantId, CancellationToken cancellationToken);
}
