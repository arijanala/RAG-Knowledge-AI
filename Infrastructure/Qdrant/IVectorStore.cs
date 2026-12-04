using RAG.Knowledge.AI.Domain;

namespace RAG.Knowledge.AI.Infrastructure.Qdrant;

public sealed record StoredPoint(
    Guid Id,
    float[] Vector,
    Dictionary<string, object?> Payload);

public sealed record VectorSearchHit(
    string? Id,
    double Score,
    string? DocumentId,
    string? FileName,
    int? ChunkIndex,
    int? PageNumber,
    string? Text,
    string? TenantId);

public sealed record DocumentInfo(
    string DocumentId,
    string? FileName,
    int ChunkCount,
    int? PageCount,
    string? DocumentHash,
    int DocumentVersion,
    string? TenantId);

public interface IVectorStore
{
    Task EnsureCollectionAsync(CancellationToken cancellationToken);
    Task UpsertAsync(IReadOnlyList<StoredPoint> points, CancellationToken cancellationToken);
    Task<List<RetrievedChunk>> SearchAsync(VectorQuery query, CancellationToken cancellationToken);
    Task<long> DeleteDocumentAsync(string documentId, string? tenantId, CancellationToken cancellationToken);
    Task<List<DocumentInfo>> ListDocumentsAsync(string? tenantId, CancellationToken cancellationToken);
    Task<DocumentInfo?> GetDocumentAsync(string documentId, string? tenantId, CancellationToken cancellationToken);
    Task<DocumentInfo?> FindDocumentBySourceHashAsync(string sourceHash, string? tenantId, CancellationToken cancellationToken);
}
