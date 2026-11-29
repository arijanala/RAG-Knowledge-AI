using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using RAG.Knowledge.AI.Common;
using RAG.Knowledge.AI.Infrastructure.Chunking;
using RAG.Knowledge.AI.Infrastructure.Documents;
using RAG.Knowledge.AI.Infrastructure.OpenCode;
using RAG.Knowledge.AI.Infrastructure.Pdf;
using RAG.Knowledge.AI.Infrastructure.Qdrant;
using RAG.Knowledge.AI.Infrastructure.Text;
using RAG.Knowledge.AI.Options;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Application;

public sealed class DocumentIngestionService : IDocumentIngestionService
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DocumentLocks = new();

    private readonly IPdfTextExtractor _pdf;
    private readonly ITextChunker _chunker;
    private readonly IEmbeddingGenerator _embeddings;
    private readonly IVectorStore _store;
    private readonly IDocumentBlobStore _blobs;
    private readonly bool _storeSources;
    private readonly EmbeddingOptions _embeddingOptions;
    private readonly QdrantOptions _qdrant;
    private readonly ChunkingOptions _chunking;
    private readonly PdfOptions _pdfOptions;
    private readonly ILogger<DocumentIngestionService> _log;

    public DocumentIngestionService(
        IPdfTextExtractor pdf,
        ITextChunker chunker,
        IEmbeddingGenerator embeddings,
        IVectorStore store,
        IDocumentBlobStore blobs,
        IOptions<EmbeddingOptions> embeddingOptions,
        IOptions<QdrantOptions> qdrant,
        IOptions<ChunkingOptions> chunking,
        IOptions<PdfOptions> pdfOptions,
        IOptions<DocumentStoreOptions> documentStore,
        ILogger<DocumentIngestionService> log)
    {
        _pdf = pdf;
        _chunker = chunker;
        _embeddings = embeddings;
        _store = store;
        _blobs = blobs;
        _storeSources = documentStore.Value.Enabled;
        _embeddingOptions = embeddingOptions.Value;
        _qdrant = qdrant.Value;
        _chunking = chunking.Value;
        _pdfOptions = pdfOptions.Value;
        _log = log;
    }

    public async Task<Result<IndexOutcome>> IndexPdfAsync(IndexPdfRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();
        string fileName = Path.GetFileName(request.FileName).Replace('\\', '/').Split('/').Last();
        string? documentId = null;
        SemaphoreSlim? documentLock = null;

        try
        {
            // 1. Buffer the source once: extraction consumes the stream, but we also need
            //    the original bytes so citations can link to a viewable PDF.
            var pdfBytes = await ReadBoundedAsync(request.PdfStream, _pdfOptions.MaxFileSizeMb, cancellationToken);

            // CPU-bound extraction, kept off the request thread.
            using var pdfStream = new MemoryStream(pdfBytes, writable: false);
            var content = await Task.Run(() => _pdf.Extract(pdfStream, request.MaxPages), cancellationToken);
            if (content.Pages.Count == 0)
                return Result<IndexOutcome>.Failure("No extractable text was found in the PDF.", ResultErrorKind.Validation);

            // 2. Chunk (token-aware, cross-page).
            var chunks = await Task.Run(() => _chunker.ChunkDocument(content.Pages, _chunking), cancellationToken);
            if (chunks.Count == 0)
                return Result<IndexOutcome>.Failure("No chunks were produced from the PDF.", ResultErrorKind.Validation);
            if (_chunking.MaxChunks > 0 && chunks.Count >= _chunking.MaxChunks)
                warnings.Add($"Chunk count capped at {_chunking.MaxChunks}.");

            // 3. Stable document id + hash of what is actually indexed.
            var hashInput = string.Join("\n", chunks.Select(c => c.Text))
                + $"\n{_chunking.ChunkSizeTokens}:{_chunking.ChunkOverlapTokens}";
            var documentHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput)));
            var tenantKey = request.TenantId ?? "";
            documentId = request.DocumentId
                ?? StableGuid.FromName($"doc:{tenantKey}:{fileName}").ToString();

            // Serialize delete+upsert per document so concurrent reindexes cannot
            // interleave, and so rollback cannot delete another request's points.
            var pendingLock = DocumentLocks.GetOrAdd($"{tenantKey}:{documentId}", _ => new SemaphoreSlim(1, 1));
            await pendingLock.WaitAsync(cancellationToken);
            documentLock = pendingLock;

            // 4. Ensure collection + atomic-ish re-index.
            await _store.EnsureCollectionAsync(cancellationToken);
            if (request.Reindex)
            {
                // A failed pre-delete would leave stale chunks from a shorter previous version.
                await _store.DeleteDocumentAsync(documentId, request.TenantId, cancellationToken);
            }

            // 5. Batch embed + upsert with bounded concurrency.
            int batchSize = Math.Max(1, _embeddingOptions.BatchSize);
            int maxConcurrency = Math.Max(1, _embeddingOptions.MaxBatchConcurrency);
            var batches = chunks.Chunk(batchSize).ToList();
            int[] indexedCounter = { 0 };
            string now = DateTimeOffset.UtcNow.ToString("O");

            using var semaphore = new SemaphoreSlim(maxConcurrency);
            var tasks = batches.Select(async batch =>
            {
                await semaphore.WaitAsync(cancellationToken);
                try
                {
                    var texts = batch.Select(c => c.Text).ToList();
                    var embeddings = await _embeddings.EmbedBatchAsync(texts, cancellationToken);

                    if (embeddings.Count != batch.Length)
                        throw new InvalidOperationException($"Embedding count mismatch: {embeddings.Count} vs {batch.Length}.");

                    var points = new List<StoredPoint>(batch.Length);
                    for (int j = 0; j < batch.Length; j++)
                    {
                        var chunk = batch[j];
                        var vector = embeddings[j];
                        if (vector.Length != _qdrant.VectorSize)
                            throw new InvalidOperationException(
                                $"Expected {_qdrant.VectorSize} dimensions but received {vector.Length}.");

                        points.Add(new StoredPoint(
                            Id: StableGuid.FromName($"{documentId}:{chunk.ChunkIndex}"),
                            Vector: vector,
                            Payload: new Dictionary<string, object?>
                            {
                                ["documentId"] = documentId,
                                ["tenantId"] = request.TenantId,
                                ["fileName"] = fileName,
                                ["chunkIndex"] = chunk.ChunkIndex,
                                ["pageNumber"] = chunk.PageNumber,
                                ["text"] = chunk.Text,
                                ["documentHash"] = documentHash,
                                ["documentVersion"] = request.DocumentVersion,
                                ["indexedAt"] = now
                            }));
                    }

                    await _store.UpsertAsync(points, cancellationToken);
                    Interlocked.Add(ref indexedCounter[0], points.Count);
                }
                finally { semaphore.Release(); }
            });

            try
            {
                await Task.WhenAll(tasks);

                // Save the source only after vectors are live. A failed save is a failed index,
                // so no response can advertise a citation link that leads nowhere.
                if (_storeSources)
                    await _blobs.SaveAsync(documentId, request.TenantId, fileName, request.ContentType,
                        request.DocumentVersion, pdfBytes, CancellationToken.None);
            }
            catch
            {
                // Compensating cleanup must not reuse a token that was just cancelled.
                try { await _store.DeleteDocumentAsync(documentId, request.TenantId, CancellationToken.None); }
                catch (Exception ex) { _log.LogWarning(ex, "Rollback delete for {DocumentId} failed.", documentId); }
                if (_storeSources)
                {
                    try { await _blobs.DeleteAsync(documentId, request.TenantId, CancellationToken.None); }
                    catch (Exception ex) { _log.LogWarning(ex, "Rollback source delete for {DocumentId} failed.", documentId); }
                }
                throw;
            }

            sw.Stop();
            return Result<IndexOutcome>.Success(new IndexOutcome(
                DocumentId: documentId,
                FileName: fileName,
                PageCount: content.PageCount,
                TotalCharacters: content.TotalCharacters,
                IndexedChunks: indexedCounter[0],
                DocumentHash: documentHash,
                DocumentVersion: request.DocumentVersion,
                Collection: _qdrant.CollectionName,
                ElapsedMs: sw.ElapsedMilliseconds,
                Warnings: warnings));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "Indexing failed for {FileName}.", fileName);
            return Result<IndexOutcome>.Failure(ex.Message, Classify(ex));
        }
        finally
        {
            documentLock?.Release();
        }
    }

    public async Task<long> DeleteDocumentAsync(string documentId, string? tenantId, CancellationToken cancellationToken)
    {
        var deleted = await _store.DeleteDocumentAsync(documentId, tenantId, cancellationToken);
        if (_storeSources)
        {
            // Also clean up orphaned blobs when vector deletion reported nothing.
            try { await _blobs.DeleteAsync(documentId, tenantId, CancellationToken.None); }
            catch (Exception ex) { _log.LogWarning(ex, "Source cleanup for {DocumentId} failed.", documentId); }
        }
        return deleted;
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int maxFileSizeMb, CancellationToken cancellationToken)
    {
        var limit = Math.Max(1, maxFileSizeMb) * 1024L * 1024L;
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > limit)
                throw new InvalidDataException($"PDF exceeds the {maxFileSizeMb} MB limit.");
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }
        return buffer.ToArray();
    }

    private static ResultErrorKind Classify(Exception ex) => ex switch
    {
        InvalidDataException => ResultErrorKind.Validation,
        ArgumentException => ResultErrorKind.Validation,
        InvalidOperationException => ResultErrorKind.Transient,
        OperationCanceledException => ResultErrorKind.Transient,
        HttpRequestException => ResultErrorKind.Transient,
        _ => ResultErrorKind.Unknown
    };
}
