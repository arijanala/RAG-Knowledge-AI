using System.ComponentModel.DataAnnotations;

namespace RAG.Knowledge.AI.Options;

public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    [Range(1, 100_000)]
    public int PermitLimit { get; set; } = 100;
    [Range(1, 3600)]
    public int WindowSeconds { get; set; } = 60;
    [Range(0, 10_000)]
    public int QueueLimit { get; set; }
}
