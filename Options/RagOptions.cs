using System.ComponentModel.DataAnnotations;

namespace RAG.Knowledge.AI.Options;

public sealed class RagOptions
{
    public const string SectionName = "Rag";

    public string Domain { get; set; } = "general";
    public string CitationStyle { get; set; } = "[Source N, p. X]"; // display hint; not used to format answers
    [Range(0, 100_000)]
    public int NumPredict { get; set; } = 512;
    [Range(0, 10)]
    public int ConversationMaxTurns { get; set; } = 3;
    [Range(0, 20_000)]
    public int ConversationMaxChars { get; set; } = 6_000;
    [Range(0, 4_096)]
    public int ConversationMaxTokens { get; set; } = 512;
    public int MaxConcurrency { get; set; } = 4;                    // unused; OpenCode:MaxConcurrency is authoritative
    public string SystemPrompt { get; set; } = "";
}
