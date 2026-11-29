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
            if (job != null) _queue.UpdateJob(job with { Status = IndexingJobStatus.Running });

            try
            {
                using var scope = _scopes.CreateScope();
                var ingestion = scope.ServiceProvider.GetRequiredService<IDocumentIngestionService>();

                using var stream = new MemoryStream(request.PdfBytes);
                var result = await ingestion.IndexPdfAsync(new IndexPdfRequest(
                    PdfStream: stream,
                    FileName: request.FileName,
                    TenantId: request.TenantId,
                    DocumentId: request.DocumentId), stoppingToken);

                var current = _queue.GetJob(request.JobId) ?? job;
                if (result.IsSuccess)
                {
                    var o = result.Value!;
                    _queue.UpdateJob((current ?? IndexingJob.Create(request.FileName)) with
                    {
                        JobId = request.JobId,
                        DocumentId = o.DocumentId,
                        Status = IndexingJobStatus.Completed,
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
                        Error = "INDEXING_FAILED",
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
