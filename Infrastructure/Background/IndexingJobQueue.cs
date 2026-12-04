using System.Collections.Concurrent;
using System.Threading.Channels;
using RAG.Knowledge.AI.Domain;

namespace RAG.Knowledge.AI.Infrastructure.Background;

public sealed record IndexingJobRequest(
    string JobId,
    byte[] PdfBytes,
    string FileName,
    string? TenantId,
    string? DocumentId,
    string? ContentType = null);

public interface IIndexingJobQueue
{
    ValueTask EnqueueAsync(IndexingJobRequest request, CancellationToken cancellationToken);
    /// <summary>Non-blocking enqueue; returns false when the queue is full.</summary>
    bool TryEnqueue(IndexingJobRequest request);
    ChannelReader<IndexingJobRequest> Reader { get; }
    IndexingJob? GetJob(string jobId);
    void UpdateJob(IndexingJob job);
}

public sealed class IndexingJobQueue : IIndexingJobQueue
{
    private static readonly TimeSpan JobTtl = TimeSpan.FromHours(1);

    // Bounded queue: an unbounded channel plus full PDF byte arrays can exhaust memory.
    private readonly Channel<IndexingJobRequest> _channel = Channel.CreateBounded<IndexingJobRequest>(
        new BoundedChannelOptions(64)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });
    private readonly ConcurrentDictionary<string, IndexingJob> _jobs = new();

    public ChannelReader<IndexingJobRequest> Reader => _channel.Reader;

    public async ValueTask EnqueueAsync(IndexingJobRequest request, CancellationToken cancellationToken)
    {
        Register(request);
        try
        {
            await _channel.Writer.WriteAsync(request, cancellationToken);
        }
        catch
        {
            _jobs.TryRemove(request.JobId, out _);
            throw;
        }
    }

    public bool TryEnqueue(IndexingJobRequest request)
    {
        Register(request);
        if (_channel.Writer.TryWrite(request)) return true;

        _jobs.TryRemove(request.JobId, out _);
        return false;
    }

    private void Register(IndexingJobRequest request)
    {
        PruneCompletedJobs();
        _jobs[request.JobId] = IndexingJob.Create(request.FileName) with { JobId = request.JobId };
    }

    private void PruneCompletedJobs()
    {
        var cutoff = DateTimeOffset.UtcNow - JobTtl;
        foreach (var (id, job) in _jobs)
            if (job.CompletedAt is { } completed && completed < cutoff)
                _jobs.TryRemove(id, out _);
    }

    public IndexingJob? GetJob(string jobId) => _jobs.TryGetValue(jobId, out var j) ? j : null;

    public void UpdateJob(IndexingJob job) => _jobs[job.JobId] = job;

    public void Complete() => _channel.Writer.TryComplete();
}
