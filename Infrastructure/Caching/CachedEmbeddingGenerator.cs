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
    private readonly OpenCodeOptions _opencode;

    public CachedEmbeddingGenerator(
        IEmbeddingGenerator inner,
        HybridCache cache,
        IOptions<RetrievalOptions> retrieval,
        IOptions<OpenCodeOptions> openCode)
    {
        _inner = inner;
        _cache = cache;
        _retrieval = retrieval.Value;
        _opencode = openCode.Value;
    }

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
        // Vector size/implementation identity prevents stale vectors surviving an embedder change.
        return $"emb:v2:{_inner.GetType().Name}:{_inner.VectorSize}:{_opencode.Model}:{hash}";
    }
}
