using System.ComponentModel.DataAnnotations;

namespace RAG.Knowledge.AI.Options;

/// <summary>opencode.exe CLI configuration. Chat/agent CLI; NOT an embedding service.</summary>
public sealed class OpenCodeOptions
{
    public const string SectionName = "OpenCode";

    public string CliPath { get; set; } = "";               // OPENCODE_CLI_PATH; empty -> resolve opencode.exe / opencode
    [Required, MinLength(1)]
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
    public bool Think { get; set; } = true;                  // applies to /ask (RAG); /chat always runs without --thinking
    public bool Warmup { get; set; } = true;
    [Range(1, 64)]
    public int MaxConcurrency { get; set; } = 4;
    [Range(1, 10_000)]
    public int EmbeddingBatchSize { get; set; } = 32;        // not used by opencode; hashing embedder
    [Range(1, 100_000)]
    public int MaxQueryLength { get; set; } = 8_000;

    // concise system prompt is owned by Rag; CLI just receives a flat prompt
}
