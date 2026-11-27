namespace RAG.Knowledge.AI.Options;

public sealed class RagOptions
{
    public const string SectionName = "Rag";

    public string Domain { get; set; } = "general";
    public string CitationStyle { get; set; } = "[Source N, p. X]";
    public int NumPredict { get; set; } = 512;
    public int MaxConcurrency { get; set; } = 4;
    public string SystemPrompt { get; set; } = "";
}
