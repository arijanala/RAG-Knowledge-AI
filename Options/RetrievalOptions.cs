namespace RAG.Knowledge.AI.Options;

public sealed class RetrievalOptions
{
    public const string SectionName = "Retrieval";

    public int DefaultLimit { get; set; } = 3;
    public int MaxLimit { get; set; } = 20;
    public double ScoreThreshold { get; set; }
    public bool Hybrid { get; set; }
    public bool Rerank { get; set; }
    public int MaxContextTokens { get; set; } = 4096;
    public bool CacheEmbeddings { get; set; } = true;
    public bool CacheQueryResults { get; set; } = true;
    public int CacheTtlSeconds { get; set; } = 60;
}
