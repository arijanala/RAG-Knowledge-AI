using System.ComponentModel.DataAnnotations;

namespace RAG.Knowledge.AI.Options;

public sealed class ChunkingOptions : IValidatableObject
{
    public const string SectionName = "Chunking";

    [Range(1, 100_000)]
    public int ChunkSizeTokens { get; set; } = 384;
    [Range(0, 100_000)]
    public int ChunkOverlapTokens { get; set; } = 64;
    public string Strategy { get; set; } = "Token";
    public bool CrossPage { get; set; } = true;
    [Range(0, 100_000)]
    public int MaxPages { get; set; }
    [Range(0, 10_000_000)]
    public int MaxChunks { get; set; }
    [Range(0, 100_000)]
    public int MinChunkChars { get; set; } = 1;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ChunkOverlapTokens >= ChunkSizeTokens)
            yield return new ValidationResult(
                "Chunking:ChunkOverlapTokens must be smaller than ChunkSizeTokens.",
                new[] { nameof(ChunkOverlapTokens) });
    }
}
