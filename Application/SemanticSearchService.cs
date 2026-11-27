using System.Diagnostics;
using RAG.Knowledge.AI.Contracts;
using RAG.Knowledge.AI.Domain;
using RAG.Knowledge.AI.Infrastructure.OpenCode;
using RAG.Knowledge.AI.Infrastructure.Qdrant;
using RAG.Knowledge.AI.Options;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Application;

public sealed class SemanticSearchService : ISemanticSearchService
{
    private readonly IEmbeddingGenerator _embeddings;
    private readonly IVectorStore _store;
    private readonly RetrievalOptions _retrieval;
    private readonly HybridCache _cache;

    public SemanticSearchService(
        IEmbeddingGenerator embeddings,
        IVectorStore store,
        IOptions<RetrievalOptions> retrieval,
        HybridCache cache)
    {
        _embeddings = embeddings;
        _store = store;
        _retrieval = retrieval.Value;
        _cache = cache;
    }

    public async Task<SearchResponse> SearchAsync(DocumentSearchRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        int limit = Math.Clamp(request.Limit ?? _retrieval.DefaultLimit, 1, _retrieval.MaxLimit);
        double scoreThreshold = request.ScoreThreshold ?? _retrieval.ScoreThreshold;

        async ValueTask<SearchResponse> Compute(CancellationToken ct)
        {
            var vector = await _embeddings.EmbedAsync(request.Query, ct);
            var hits = await _store.SearchAsync(new VectorQuery(
                Vector: vector,
                Limit: limit,
                ScoreThreshold: scoreThreshold,
                DocumentId: request.DocumentId,
                TenantId: request.TenantId,
                FileName: request.FileName,
                Hybrid: _retrieval.Hybrid,
                HybridQueryText: request.Query), ct);

            var results = hits
                .Where(h => !string.IsNullOrWhiteSpace(h.Text))
                .Select((h, i) => new CitationDto(
                    DocumentId: h.DocumentId,
                    FileName: h.FileName,
                    PageNumber: h.PageNumber,
                    ChunkIndex: h.ChunkIndex,
                    Score: Math.Round(h.Score, 6),
                    Text: request.IncludeText ? h.Text : null))
                .ToList();

            sw.Stop();
            return new SearchResponse(request.Query, results.Count, results, sw.ElapsedMilliseconds);
        }

        if (!_retrieval.CacheQueryResults) return await Compute(cancellationToken);

        var key = $"search:{request.Query}:{limit}:{scoreThreshold}:{request.DocumentId}:{request.TenantId}:{request.FileName}:{request.IncludeText}";
        return await _cache.GetOrCreateAsync<SearchResponse>(key, Compute, new HybridCacheEntryOptions { Expiration = TimeSpan.FromSeconds(_retrieval.CacheTtlSeconds) }, cancellationToken: cancellationToken);
    }
}
