using RAG.Knowledge.AI.Application;
using RAG.Knowledge.AI.Domain;
using RAG.Knowledge.AI.Infrastructure.Background;

namespace RAG.Knowledge.AI.Infrastructure.Background;

public sealed class IndexingBackgroundService : BackgroundService
{
    private readonly IIndexingJobQueue _queue;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<IndexingBackgroundService> _log;

    public IndexingBackgroundService(IIndexingJobQueue queue, IServiceScopeFactory scopes, ILogger<IndexingBackgroundService> log)
    {
        _queue = queue;
        _scopes = scopes;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            var job = _queue.GetJob(request.JobId);
            if (job != null) _queue.UpdateJob(job with { Status = IndexingJobStatus.Running, Stage = "Starting" });

            try
            {
                using var scope = _scopes.CreateScope();
                var ingestion = scope.ServiceProvider.GetRequiredService<IDocumentIngestionService>();

                using var stream = new MemoryStream(request.PdfBytes);
                var result = await ingestion.IndexDocumentAsync(new IndexDocumentRequest(
                    DocumentStream: stream,
                    FileName: request.FileName,
                    ContentType: request.ContentType,
                    TenantId: request.TenantId,
                    DocumentId: request.DocumentId,
                    Progress: stage =>
                    {
                        var latest = _queue.GetJob(request.JobId);
                        if (latest is not null) _queue.UpdateJob(latest with { Stage = stage });
                    }), stoppingToken);

                var current = _queue.GetJob(request.JobId) ?? job;
                if (result.IsSuccess)
                {
                    var o = result.Value!;
                    _queue.UpdateJob((current ?? IndexingJob.Create(request.FileName)) with
                    {
                        JobId = request.JobId,
                        DocumentId = o.DocumentId,
                        Status = IndexingJobStatus.Completed,
                        Stage = "Completed",
                        IndexedChunks = o.IndexedChunks,
                        TotalChunks = o.IndexedChunks,
                        CompletedAt = DateTimeOffset.UtcNow
                    });
                }
                else
                {
                    // Keep internal error text in logs; expose only a stable code to clients.
                    _log.LogWarning("Background indexing job {JobId} failed: {Error}", request.JobId, result.Error);
                    _queue.UpdateJob((current ?? IndexingJob.Create(request.FileName)) with
                    {
                        JobId = request.JobId,
                        Status = IndexingJobStatus.Failed,
                        Stage = "Failed",
                        Error = result.Error?.StartsWith("DOCUMENT_ALREADY_INDEXED:", StringComparison.Ordinal) == true
                            ? "DOCUMENT_DUPLICATE" : result.Error?.StartsWith("INDEXING_FAILED:", StringComparison.Ordinal) == true
                                ? result.Error.Split(':', 2)[1] : "DOCUMENT_INDEXING_INVALID",
                        CompletedAt = DateTimeOffset.UtcNow
                    });
                }
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Background indexing job {JobId} failed.", request.JobId);
                var current = _queue.GetJob(request.JobId);
                if (current != null)
                    _queue.UpdateJob(current with { Status = IndexingJobStatus.Failed, Error = "INDEXING_FAILED", CompletedAt = DateTimeOffset.UtcNow });
            }
        }
    }
}
