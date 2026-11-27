namespace RAG.Knowledge.AI.Domain;

public sealed record VectorQuery(
    float[] Vector,
    int Limit,
    double ScoreThreshold = 0.0,
    string? DocumentId = null,
    string? TenantId = null,
    string? FileName = null,
    bool WithPayload = true,
    bool WithVector = false,
    bool Hybrid = false,
    string? HybridQueryText = null);
