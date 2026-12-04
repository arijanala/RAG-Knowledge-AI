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
    public bool OcrFallback { get; set; }
    [Range(600, 5000)]
    public int OcrMaxDimension { get; set; } = 2400;
    /// <summary>Total OCR time budget per document, including time waiting for the OCR worker.</summary>
    [Range(1, 600)]
    public int OcrTimeoutSeconds { get; set; } = 180;
    [RegularExpression(@"^[A-Za-z0-9_+-]+$")]
    public string OcrLanguage { get; set; } = "eng";
    [Required]
    public string PdfToPpmPath { get; set; } = "pdftoppm";
    [Required]
    public string TesseractPath { get; set; } = "tesseract";
    public bool SanitizeUnicode { get; set; } = true;
    public bool RemovePageNumbers { get; set; } = true;
    public bool RemoveHeadersFooters { get; set; }  // not implemented
}
