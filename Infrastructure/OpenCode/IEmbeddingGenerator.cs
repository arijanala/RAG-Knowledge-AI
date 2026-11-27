namespace RAG.Knowledge.AI.Infrastructure.OpenCode;

public interface IEmbeddingGenerator
{
    int VectorSize { get; }
    Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken);
    Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken);
}
