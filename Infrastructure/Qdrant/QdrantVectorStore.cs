using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using RAG.Knowledge.AI.Domain;
using RAG.Knowledge.AI.Options;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Infrastructure.Qdrant;

public sealed class QdrantVectorStore : IVectorStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly QdrantOptions _options;
    private readonly RetrievalOptions _retrieval;
    private readonly ILogger<QdrantVectorStore> _log;
    private readonly SemaphoreSlim _ensureLock = new(1, 1);
    private volatile bool _collectionReady;

    public QdrantVectorStore(HttpClient http, IOptions<QdrantOptions> options, IOptions<RetrievalOptions> retrieval, ILogger<QdrantVectorStore> log)
    {
        _http = http;
        _options = options.Value;
        _retrieval = retrieval.Value;
        _log = log;
    }

    private string Collection => _options.CollectionName;

    public async Task EnsureCollectionAsync(CancellationToken cancellationToken)
    {
        if (_collectionReady) return;
        await _ensureLock.WaitAsync(cancellationToken);
        try
        {
            if (_collectionReady) return;

            var getResp = await _http.GetAsync($"/collections/{Collection}", cancellationToken);
            if (getResp.IsSuccessStatusCode)
            {
                await VerifyCollectionAsync(getResp, cancellationToken);
                await EnsurePayloadIndexesAsync(cancellationToken);
                _collectionReady = true;
                return;
            }

            if (getResp.StatusCode != HttpStatusCode.NotFound)
                getResp.EnsureSuccessStatusCode();

            var body = new JsonObject
            {
                ["vectors"] = new JsonObject
                {
                    ["size"] = _options.VectorSize,
                    ["distance"] = _options.Distance
                },
                ["on_disk_payload"] = _options.OnDiskPayload
            };

            var createResp = await _http.PutAsJsonAsync($"/collections/{Collection}", body, Json, cancellationToken);
            if (createResp.StatusCode != HttpStatusCode.Conflict) // 409: someone else created it
                createResp.EnsureSuccessStatusCode();

            await EnsurePayloadIndexesAsync(cancellationToken);
            _collectionReady = true;
        }
        finally { _ensureLock.Release(); }
    }

    private async Task VerifyCollectionAsync(HttpResponseMessage getResp, CancellationToken cancellationToken)
    {
        var json = await getResp.Content.ReadFromJsonAsync<JsonNode>(Json, cancellationToken);
        var vectors = json?["result"]?["config"]?["params"]?["vectors"];
        if (vectors is JsonObject vo && vo.TryGetPropertyValue("size", out var sizeNode))
        {
            var size = sizeNode?.GetValue<int>() ?? -1;
            if (size != _options.VectorSize)
                throw new InvalidOperationException(
                    $"Existing collection '{Collection}' has vector size {size}, expected {_options.VectorSize}. " +
                    "Re-index into a model-versioned collection or drop it.");
        }
    }

    private async Task EnsurePayloadIndexesAsync(CancellationToken cancellationToken)
    {
        var fields = _options.CreatePayloadIndexes
            ? _options.PayloadIndexes.ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        if (_retrieval.Hybrid) fields.Add("text");

        foreach (var field in fields)
        {
            var schema = field switch
            {
                "pageNumber" or "chunkIndex" or "documentVersion" => "integer",
                "text" => "text",
                _ => "keyword"
            };
            var body = new JsonObject { ["field_name"] = field, ["field_schema"] = schema };
            if (field == "text")
                body["field_schema"] = new JsonObject
                {
                    ["type"] = "text",
                    ["tokenizer"] = "word",
                    ["lowercase"] = true,
                    ["min_token_len"] = 2,
                    ["max_token_len"] = 64
                };
            var resp = await _http.PutAsJsonAsync($"/collections/{Collection}/index", body, Json, cancellationToken);
            // Tolerate "already exists"; anything else degrades filtered queries and must be visible.
            if (!resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.Conflict)
            {
                var detail = await resp.Content.ReadAsStringAsync(cancellationToken);
                _log.LogWarning(
                    "Could not create Qdrant payload index {Field} on {Collection}: {Status} {Detail}",
                    field, Collection, (int)resp.StatusCode, detail.Length > 300 ? detail[..300] : detail);
            }
        }
    }

    public async Task UpsertAsync(IReadOnlyList<StoredPoint> points, CancellationToken cancellationToken)
    {
        if (points.Count == 0) return;
        await EnsureCollectionAsync(cancellationToken);

        var arr = new JsonArray();
        foreach (var p in points)
        {
            var payload = new JsonObject();
            foreach (var kv in p.Payload) payload[kv.Key] = ToJsonNode(kv.Value);
            arr.Add(new JsonObject
            {
                ["id"] = p.Id.ToString(),
                ["vector"] = JsonSerializer.SerializeToNode(p.Vector, Json),
                ["payload"] = payload
            });
        }

        var body = new JsonObject { ["points"] = arr };
        var wait = _options.WaitForResult ? "true" : "false";
        var resp = await _http.PutAsJsonAsync($"/collections/{Collection}/points?wait={wait}", body, Json, cancellationToken);
        resp.EnsureSuccessStatusCode();

        if (_options.WaitForResult)
        {
            var json = await resp.Content.ReadFromJsonAsync<JsonNode>(Json, cancellationToken);
            var status = json?["result"]?["status"]?.GetValue<string>();
            var acknowledged = json?["result"]?["acknowledged"]?.GetValue<bool>() ?? true;
            var topStatus = json?["status"]?.GetValue<string>();
            if (!acknowledged || (topStatus != null && topStatus != "ok") ||
                (status != null && status != "acknowledged" && status != "completed"))
                throw new InvalidOperationException($"Qdrant upsert not acknowledged: status={status} acknowledged={acknowledged}.");
        }
    }

    public async Task<List<RetrievedChunk>> SearchAsync(VectorQuery query, CancellationToken cancellationToken)
    {
        await EnsureCollectionAsync(cancellationToken);

        var vectorHits = await SearchVectorAsync(query, query.Hybrid ? Math.Min(100, query.Limit * 5) : query.Limit, cancellationToken);
        if (!query.Hybrid || string.IsNullOrWhiteSpace(query.HybridQueryText))
            return vectorHits.Take(query.Limit).ToList();

        var textHits = await SearchTextAsync(query, cancellationToken);
        return FuseRanks(vectorHits, textHits, query.Limit);
    }

    private async Task<List<RetrievedChunk>> SearchVectorAsync(VectorQuery query, int limit, CancellationToken cancellationToken)
    {

        var body = new JsonObject
        {
            ["query"] = JsonSerializer.SerializeToNode(query.Vector, Json),
            ["limit"] = limit,
            ["with_payload"] = query.WithPayload,
            ["with_vector"] = query.WithVector
        };

        if (query.ScoreThreshold > 0) body["score_threshold"] = query.ScoreThreshold;

        var filter = BuildFilter(query.DocumentId, query.TenantId, query.FileName);
        if (filter != null) body["filter"] = filter;

        var resp = await _http.PostAsJsonAsync($"/collections/{Collection}/points/query", body, Json, cancellationToken);
        resp.EnsureSuccessStatusCode();

        var json = await resp.Content.ReadFromJsonAsync<JsonNode>(Json, cancellationToken);
        var points = json?["result"]?["points"]?.AsArray();
        if (points == null)
            throw new InvalidOperationException("Qdrant did not return result.points.");

        var list = new List<RetrievedChunk>();
        foreach (var p in points)
        {
            if (p == null) continue;
            var payload = p["payload"];
            list.Add(new RetrievedChunk(
                Id: p["id"]?.ToString(),
                Score: p["score"]?.GetValue<double>() ?? 0.0,
                DocumentId: Str(payload, "documentId"),
                FileName: Str(payload, "fileName"),
                ChunkIndex: Int(payload, "chunkIndex"),
                PageNumber: Int(payload, "pageNumber"),
                Text: Str(payload, "text"),
                TenantId: Str(payload, "tenantId")));
        }
        return list;
    }

    private async Task<List<RetrievedChunk>> SearchTextAsync(VectorQuery query, CancellationToken cancellationToken)
    {
        const int pageSize = 256;
        const int maxCandidates = 5000;
        var filter = BuildFilter(query.DocumentId, query.TenantId, query.FileName) ?? new JsonObject();
        var must = filter["must"] as JsonArray ?? new JsonArray();
        if (filter["must"] is not JsonArray)
            filter["must"] = must;
        must.Add(new JsonObject
        {
            ["key"] = "text",
            ["match"] = new JsonObject { ["text"] = query.HybridQueryText }
        });

        var hits = new List<RetrievedChunk>();
        JsonNode? offset = null;
        while (hits.Count < maxCandidates)
        {
            var body = new JsonObject
            {
                ["limit"] = pageSize,
                ["with_payload"] = true,
                ["with_vector"] = false,
                ["filter"] = filter.DeepClone()
            };
            if (offset is not null) body["offset"] = offset.DeepClone();

            var response = await _http.PostAsJsonAsync($"/collections/{Collection}/points/scroll", body, Json, cancellationToken);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadFromJsonAsync<JsonNode>(Json, cancellationToken);
            var result = json?["result"];
            var points = result?["points"]?.AsArray() ?? new JsonArray();
            foreach (var point in points)
            {
                var hit = ParsePoint(point, score: 0);
                if (hit is not null) hits.Add(hit);
            }
            offset = result?["next_page_offset"]?.DeepClone();
            if (points.Count < pageSize || offset is null || offset.GetValueKind() == JsonValueKind.Null) break;
        }

        var terms = Regex.Matches(query.HybridQueryText!, @"[\p{L}\p{N}]{2,}")
            .Select(m => m.Value.ToLowerInvariant()).Distinct().ToArray();
        return hits
            .Select(h => (Hit: h, Score: terms.Sum(term => CountOccurrences(h.Text ?? "", term))))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .Select(x => x.Hit)
            .ToList();
    }

    private static List<RetrievedChunk> FuseRanks(List<RetrievedChunk> vectorHits, List<RetrievedChunk> textHits, int limit)
    {
        const double rankConstant = 60;
        var fused = new Dictionary<string, (RetrievedChunk Hit, double Score)>();
        void AddRanked(IEnumerable<RetrievedChunk> hits)
        {
            var rank = 0;
            foreach (var hit in hits)
            {
                rank++;
                var id = hit.Id ?? $"{hit.DocumentId}:{hit.ChunkIndex}";
                var contribution = 1.0 / (rankConstant + rank);
                if (fused.TryGetValue(id, out var current))
                    fused[id] = (current.Hit, current.Score + contribution);
                else fused[id] = (hit, contribution);
            }
        }
        AddRanked(vectorHits);
        AddRanked(textHits);
        return fused.Values.OrderByDescending(x => x.Score).Take(limit)
            .Select(x => x.Hit with { Score = Math.Round(x.Score, 6) }).ToList();
    }

    private static int CountOccurrences(string text, string term)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(term, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            index += term.Length;
        }
        return count;
    }

    private static RetrievedChunk? ParsePoint(JsonNode? point, double score)
    {
        if (point is null) return null;
        var payload = point["payload"];
        return new RetrievedChunk(
            Id: point["id"]?.ToString(),
            Score: score,
            DocumentId: Str(payload, "documentId"),
            FileName: Str(payload, "fileName"),
            ChunkIndex: Int(payload, "chunkIndex"),
            PageNumber: Int(payload, "pageNumber"),
            Text: Str(payload, "text"),
            TenantId: Str(payload, "tenantId"));
    }

    public async Task<long> DeleteDocumentAsync(string documentId, string? tenantId, CancellationToken cancellationToken)
    {
        await EnsureCollectionAsync(cancellationToken);

        // count first for reporting
        long countBefore = 0;
        try
        {
            var countBody = new JsonObject { ["filter"] = BuildFilter(documentId, tenantId, null)!, ["exact"] = true };
            var countResp = await _http.PostAsJsonAsync($"/collections/{Collection}/points/count", countBody, Json, cancellationToken);
            if (countResp.IsSuccessStatusCode)
            {
                var cj = await countResp.Content.ReadFromJsonAsync<JsonNode>(Json, cancellationToken);
                countBefore = cj?["result"]?["count"]?.GetValue<long>() ?? 0;
            }
        }
        catch { /* best effort */ }

        var body = new JsonObject { ["filter"] = BuildFilter(documentId, tenantId, null)! };
        var resp = await _http.PostAsJsonAsync($"/collections/{Collection}/points/delete?wait=true", body, Json, cancellationToken);
        resp.EnsureSuccessStatusCode();
        return countBefore;
    }

    public async Task<List<DocumentInfo>> ListDocumentsAsync(string? tenantId, CancellationToken cancellationToken)
    {
        await EnsureCollectionAsync(cancellationToken);

        var docs = new Dictionary<string, DocumentInfo>();
        JsonNode? offset = null;
        int pages = 0;

        do
        {
            var body = new JsonObject { ["limit"] = 256, ["with_payload"] = true, ["with_vector"] = false };
            if (offset is not null) body["offset"] = offset.DeepClone();
            if (tenantId != null)
                body["filter"] = new JsonObject { ["must"] = new JsonArray { new JsonObject { ["key"] = "tenantId", ["match"] = new JsonObject { ["value"] = tenantId } } } };

            var resp = await _http.PostAsJsonAsync($"/collections/{Collection}/points/scroll", body, Json, cancellationToken);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadFromJsonAsync<JsonNode>(Json, cancellationToken);
            var result = json?["result"];
            var points = result?["points"]?.AsArray() ?? new JsonArray();
            foreach (var p in points)
            {
                var payload = p?["payload"];
                var docId = Str(payload, "documentId");
                if (docId == null) continue;
                if (!docs.TryGetValue(docId, out var existing))
                {
                    docs[docId] = new DocumentInfo(
                        docId,
                        Str(payload, "fileName"),
                        1,
                        Int(payload, "pageNumber"),
                        Str(payload, "documentHash"),
                        Int(payload, "documentVersion") ?? 1,
                        Str(payload, "tenantId"));
                }
                else docs[docId] = existing with { ChunkCount = existing.ChunkCount + 1 };
            }
            // Preserve the JSON type: string offsets must not be double-quoted.
            offset = result?["next_page_offset"]?.DeepClone();
            pages++;
        } while (offset is not null && offset.GetValueKind() != JsonValueKind.Null && pages < 10_000);

        return docs.Values.OrderBy(d => d.FileName).ToList();
    }

    public async Task<DocumentInfo?> GetDocumentAsync(string documentId, string? tenantId, CancellationToken cancellationToken)
    {
        await EnsureCollectionAsync(cancellationToken);

        var body = new JsonObject
        {
            ["limit"] = 1,
            ["with_payload"] = true,
            ["with_vector"] = false,
            ["filter"] = BuildFilter(documentId, tenantId, null)
        };
        var resp = await _http.PostAsJsonAsync($"/collections/{Collection}/points/scroll", body, Json, cancellationToken);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadFromJsonAsync<JsonNode>(Json, cancellationToken);
        var point = json?["result"]?["points"]?.AsArray().FirstOrDefault();
        var payload = point?["payload"];
        var foundId = Str(payload, "documentId");
        if (foundId is null) return null;

        return new DocumentInfo(
            foundId,
            Str(payload, "fileName"),
            1,
            Int(payload, "pageNumber"),
            Str(payload, "documentHash"),
            Int(payload, "documentVersion") ?? 1,
            Str(payload, "tenantId"));
    }

    public async Task<DocumentInfo?> FindDocumentBySourceHashAsync(string sourceHash, string? tenantId, CancellationToken cancellationToken)
    {
        await EnsureCollectionAsync(cancellationToken);
        var must = new JsonArray
        {
            new JsonObject { ["key"] = "sourceHash", ["match"] = new JsonObject { ["value"] = sourceHash } }
        };
        if (tenantId is not null)
            must.Add(new JsonObject { ["key"] = "tenantId", ["match"] = new JsonObject { ["value"] = tenantId } });
        var body = new JsonObject
        {
            ["limit"] = 1,
            ["with_payload"] = true,
            ["with_vector"] = false,
            ["filter"] = new JsonObject { ["must"] = must }
        };
        var resp = await _http.PostAsJsonAsync($"/collections/{Collection}/points/scroll", body, Json, cancellationToken);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadFromJsonAsync<JsonNode>(Json, cancellationToken);
        var payload = json?["result"]?["points"]?.AsArray().FirstOrDefault()?["payload"];
        var id = Str(payload, "documentId");
        return id is null ? null : new DocumentInfo(id, Str(payload, "fileName"), 1,
            Int(payload, "pageNumber"), Str(payload, "documentHash"), Int(payload, "documentVersion") ?? 1,
            Str(payload, "tenantId"));
    }

    private static JsonObject? BuildFilter(string? documentId, string? tenantId, string? fileName)
    {
        var must = new JsonArray();
        if (!string.IsNullOrWhiteSpace(documentId))
            must.Add(new JsonObject { ["key"] = "documentId", ["match"] = new JsonObject { ["value"] = documentId } });
        if (!string.IsNullOrWhiteSpace(tenantId))
            must.Add(new JsonObject { ["key"] = "tenantId", ["match"] = new JsonObject { ["value"] = tenantId } });
        if (!string.IsNullOrWhiteSpace(fileName))
            must.Add(new JsonObject { ["key"] = "fileName", ["match"] = new JsonObject { ["value"] = fileName } });
        if (must.Count == 0) return null;
        return new JsonObject { ["must"] = must };
    }

    private static JsonNode? ToJsonNode(object? value) => value switch
    {
        null => null,
        string s => s,
        bool b => b,
        int i => i,
        long l => l,
        double d => d,
        float f => f,
        Guid g => g.ToString(),
        _ => JsonSerializer.SerializeToNode(value, Json)
    };

    private static string? Str(JsonNode? node, string name) =>
        node?[name] is { } v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    private static int? Int(JsonNode? node, string name)
    {
        var v = node?[name];
        if (v == null) return null;
        try { return v.GetValue<int>(); } catch { return null; }
    }
}
