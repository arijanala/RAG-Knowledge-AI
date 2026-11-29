using System.ComponentModel.DataAnnotations;

namespace RAG.Knowledge.AI.Options;

public sealed class ResilienceOptions : IValidatableObject
{
    public const string SectionName = "Resilience";

    [Range(1, 20)]
    public int RetryCount { get; set; } = 3;
    [Range(0, 60_000)]
    public int RetryBaseDelayMs { get; set; } = 200;
    [Range(0, 1)]
    public double CircuitBreakerFailureRatio { get; set; } = 0.5;
    [Range(1, 3600)]
    public int CircuitBreakerSamplingSeconds { get; set; } = 30;
    [Range(1, 3600)]
    public int TimeoutPerAttemptSeconds { get; set; } = 30;
    [Range(1, 86_400)]
    public int TotalTimeoutSeconds { get; set; } = 120;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (TotalTimeoutSeconds < TimeoutPerAttemptSeconds)
            yield return new ValidationResult(
                "Resilience:TotalTimeoutSeconds must be at least TimeoutPerAttemptSeconds.",
                new[] { nameof(TotalTimeoutSeconds) });
    }
}
