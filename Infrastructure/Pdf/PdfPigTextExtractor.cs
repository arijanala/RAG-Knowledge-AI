using RAG.Knowledge.AI.Infrastructure.Text;
using RAG.Knowledge.AI.Options;
using Microsoft.Extensions.Options;
using UglyToad.PdfPig;

namespace RAG.Knowledge.AI.Infrastructure.Pdf;

public sealed class PdfPigTextExtractor : IPdfTextExtractor
{
    private readonly PdfOptions _options;

    public PdfPigTextExtractor(IOptions<PdfOptions> options) => _options = options.Value;

    public PdfContent Extract(Stream stream, int maxPages = 0)
    {
        SniffPdfHeader(stream);

        using var pdf = PdfDocument.Open(stream);

        int effectiveMaxPages = maxPages > 0 ? maxPages : _options.MaxPages;
        int totalCharacters = 0;
        var pages = new List<(int PageNumber, string Text)>();

        foreach (var page in pdf.GetPages())
        {
            if (effectiveMaxPages > 0 && page.Number > effectiveMaxPages) break;

            var raw = page.Text ?? "";
            var text = PdfSanitizer.Clean(raw, _options.SanitizeUnicode, _options.RemovePageNumbers);
            if (string.IsNullOrWhiteSpace(text)) continue;

            totalCharacters += text.Length;
            pages.Add((page.Number, text));
        }

        return new PdfContent(pdf.NumberOfPages, totalCharacters, pages);
    }

    private static void SniffPdfHeader(Stream stream)
    {
        if (!stream.CanSeek) return;
        var head = new byte[5];
        int read = stream.Read(head, 0, 5);
        stream.Position = 0;
        var header = System.Text.Encoding.ASCII.GetString(head, 0, read);
        if (!header.StartsWith("%PDF", StringComparison.Ordinal))
            throw new InvalidDataException("Stream is not a PDF (missing %PDF header).");
    }
}
