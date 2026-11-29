namespace RAG.Knowledge.AI.Infrastructure.OpenCode;

public interface IEmbeddingGenerator
{
    /// <summary>Stable identifier of the embedding model; used in cache keys.</summary>
    string ModelId { get; }

    int VectorSize { get; }
    Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken);
    Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken);
}
