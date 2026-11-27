namespace RAG.Knowledge.AI.Infrastructure.Pdf;

/// <summary>Cleaned page content. Chunking is a separate concern (ITextChunker).</summary>
public sealed record PdfContent(int PageCount, int TotalCharacters, List<(int PageNumber, string Text)> Pages);

public interface IPdfTextExtractor
{
    PdfContent Extract(Stream stream, int maxPages = 0);
}
