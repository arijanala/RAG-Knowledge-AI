using System.Collections.Concurrent;
using System.Threading.Channels;
using RAG.Knowledge.AI.Domain;

namespace RAG.Knowledge.AI.Infrastructure.Background;

public sealed record IndexingJobRequest(
    string JobId,
    byte[] PdfBytes,
    string FileName,
    string? TenantId,
    string? DocumentId);

public interface IIndexingJobQueue
{
    ValueTask EnqueueAsync(IndexingJobRequest request, CancellationToken cancellationToken);
    ChannelReader<IndexingJobRequest> Reader { get; }
    IndexingJob? GetJob(string jobId);
    void UpdateJob(IndexingJob job);
}

public sealed class IndexingJobQueue : IIndexingJobQueue
{
    private readonly Channel<IndexingJobRequest> _channel = Channel.CreateUnbounded<IndexingJobRequest>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly ConcurrentDictionary<string, IndexingJob> _jobs = new();

    public ChannelReader<IndexingJobRequest> Reader => _channel.Reader;

    public ValueTask EnqueueAsync(IndexingJobRequest request, CancellationToken cancellationToken)
    {
        _jobs[request.JobId] = IndexingJob.Create(request.FileName) with { JobId = request.JobId };
        return _channel.Writer.WriteAsync(request, cancellationToken);
    }

    public IndexingJob? GetJob(string jobId) => _jobs.TryGetValue(jobId, out var j) ? j : null;

    public void UpdateJob(IndexingJob job) => _jobs[job.JobId] = job;

    public void Complete() => _channel.Writer.TryComplete();
}
