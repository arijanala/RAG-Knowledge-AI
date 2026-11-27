namespace RAG.Knowledge.AI.Options;

public sealed class ResilienceOptions
{
    public const string SectionName = "Resilience";

    public int RetryCount { get; set; } = 3;
    public int RetryBaseDelayMs { get; set; } = 200;
    public double CircuitBreakerFailureRatio { get; set; } = 0.5;
    public int CircuitBreakerSamplingSeconds { get; set; } = 30;
    public int TimeoutPerAttemptSeconds { get; set; } = 30;
    public int TotalTimeoutSeconds { get; set; } = 120;
}
