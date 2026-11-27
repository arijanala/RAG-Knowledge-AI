namespace RAG.Knowledge.AI.Options;

public sealed class PdfOptions
{
    public const string SectionName = "Pdf";

    public int MaxFileSizeMb { get; set; } = 20;
    public int MaxPages { get; set; }
    public int MaxChunks { get; set; }
    public bool OcrFallback { get; set; }
    public bool SanitizeUnicode { get; set; } = true;
    public bool RemovePageNumbers { get; set; } = true;
    public bool RemoveHeadersFooters { get; set; }
}
