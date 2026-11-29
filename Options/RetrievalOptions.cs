using System.ComponentModel.DataAnnotations;

namespace RAG.Knowledge.AI.Options;

public sealed class RetrievalOptions : IValidatableObject
{
    public const string SectionName = "Retrieval";

    [Range(1, 1000)]
    public int DefaultLimit { get; set; } = 3;
    [Range(1, 1000)]
    public int MaxLimit { get; set; } = 20;
    [Range(0, 1)]
    public double ScoreThreshold { get; set; }
    public bool Hybrid { get; set; }                 // not implemented by QdrantVectorStore; see README
    public bool Rerank { get; set; }                 // not implemented
    [Range(1, 1_000_000)]
    public int MaxContextTokens { get; set; } = 4096;
    public bool CacheEmbeddings { get; set; } = true;
    public bool CacheQueryResults { get; set; } = true;
    [Range(0, int.MaxValue)]
    public int CacheTtlSeconds { get; set; } = 60;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (DefaultLimit > MaxLimit)
            yield return new ValidationResult(
                "Retrieval:DefaultLimit cannot exceed Retrieval:MaxLimit.",
                new[] { nameof(DefaultLimit) });
    }
}
