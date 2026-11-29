using System.ComponentModel.DataAnnotations;

namespace RAG.Knowledge.AI.Options;

public sealed class PdfOptions
{
    public const string SectionName = "Pdf";

    [Range(1, 1024)]
    public int MaxFileSizeMb { get; set; } = 20;
    [Range(0, 100_000)]
    public int MaxPages { get; set; }
    [Range(0, 10_000_000)]
    public int MaxChunks { get; set; }       // legacy/unused; Chunking:MaxChunks is authoritative
    public bool OcrFallback { get; set; }    // not implemented
    public bool SanitizeUnicode { get; set; } = true;
    public bool RemovePageNumbers { get; set; } = true;
    public bool RemoveHeadersFooters { get; set; }  // not implemented
}
