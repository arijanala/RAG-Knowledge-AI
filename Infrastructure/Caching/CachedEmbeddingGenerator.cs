using System.Security.Cryptography;
using System.Text;
using RAG.Knowledge.AI.Infrastructure.OpenCode;
using RAG.Knowledge.AI.Options;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Infrastructure.Caching;

/// <summary>Decorator adding an embedding cache (HybridCache) around IEmbeddingGenerator.</summary>
public sealed class CachedEmbeddingGenerator : IEmbeddingGenerator
{
    private readonly IEmbeddingGenerator _inner;
    private readonly HybridCache _cache;
    private readonly RetrievalOptions _retrieval;

    public CachedEmbeddingGenerator(
        IEmbeddingGenerator inner,
        HybridCache cache,
        IOptions<RetrievalOptions> retrieval)
    {
        _inner = inner;
        _cache = cache;
        _retrieval = retrieval.Value;
    }

    public string ModelId => _inner.ModelId;

    public int VectorSize => _inner.VectorSize;

    public async Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken)
    {
        if (!_retrieval.CacheEmbeddings)
            return await _inner.EmbedAsync(text, cancellationToken);

        return await _cache.GetOrCreateAsync<float[]>(
            Key(text),
            async ct => await _inner.EmbedAsync(text, ct),
            new HybridCacheEntryOptions { Expiration = TimeSpan.FromSeconds(_retrieval.CacheTtlSeconds) },
            cancellationToken: cancellationToken);
    }

    public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        => _inner.EmbedBatchAsync(texts, cancellationToken); // batches (indexing) not cached

    private string Key(string text)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        // Model identity and vector size prevent stale vectors surviving an embedder change.
        return $"emb:v3:{_inner.ModelId}:{_inner.VectorSize}:{hash}";
    }
}
