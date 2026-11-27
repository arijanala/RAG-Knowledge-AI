namespace RAG.Knowledge.AI.Options;

public sealed class ChunkingOptions
{
    public const string SectionName = "Chunking";

    public int ChunkSizeTokens { get; set; } = 384;
    public int ChunkOverlapTokens { get; set; } = 64;
    public string Strategy { get; set; } = "Token";
    public bool CrossPage { get; set; } = true;
    public int MaxPages { get; set; }
    public int MaxChunks { get; set; }
    public int MinChunkChars { get; set; } = 1;
}
