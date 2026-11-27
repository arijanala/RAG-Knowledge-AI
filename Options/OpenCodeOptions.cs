namespace RAG.Knowledge.AI.Options;

/// <summary>opencode.exe CLI configuration. Chat/agent CLI; NOT an embedding service.</summary>
public sealed class OpenCodeOptions
{
    public const string SectionName = "OpenCode";

    public string CliPath { get; set; } = "";               // OPENCODE_CLI_PATH; empty -> resolve opencode.exe / opencode
    public string Model { get; set; } = "opencode/big-pickle";
    public string? FallbackModel { get; set; }
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(2);
    public string WorkingDirectory { get; set; } = "";       // empty -> temp dir
    public string Format { get; set; } = "json";
    public string LogLevel { get; set; } = "ERROR";
    public bool NoColor { get; set; } = true;

    // No generation limits: `opencode run` has no num_predict/num_ctx CLI flags, and no concise token cap is injected.
    public int NumPredict { get; set; }                      // retained for API compatibility; not applied
    public int NumCtx { get; set; }                          // retained for API compatibility; not applied
    public double Temperature { get; set; } = 0.1;           // retained; OpenCode CLI has no temperature flag
    public bool Think { get; set; } = true;                  // do not disable thinking; `opencode run --thinking`
    public bool Warmup { get; set; } = true;
    public int MaxConcurrency { get; set; } = 4;
    public int EmbeddingBatchSize { get; set; } = 32;        // not used by opencode; hashing embedder
    public int MaxQueryLength { get; set; } = int.MaxValue;

    // concise system prompt is owned by Rag; CLI just receives a flat prompt
}
