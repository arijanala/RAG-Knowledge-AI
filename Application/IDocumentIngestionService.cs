using RAG.Knowledge.AI.Common;

namespace RAG.Knowledge.AI.Application;

public sealed record IndexPdfRequest(
    Stream PdfStream,
    string FileName,
    string? ContentType = null,
    string? TenantId = null,
    string? DocumentId = null,
    int DocumentVersion = 1,
    int MaxPages = 0,
    bool Reindex = true);

public sealed record IndexOutcome(
    string DocumentId,
    string FileName,
    int PageCount,
    int TotalCharacters,
    int IndexedChunks,
    string DocumentHash,
    int DocumentVersion,
    string Collection,
    long ElapsedMs,
    List<string> Warnings);

public interface IDocumentIngestionService
{
    Task<Result<IndexOutcome>> IndexPdfAsync(IndexPdfRequest request, CancellationToken cancellationToken);
    Task<long> DeleteDocumentAsync(string documentId, string? tenantId, CancellationToken cancellationToken);
}
