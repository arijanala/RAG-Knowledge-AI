using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using RAG.Knowledge.AI.Infrastructure.Pdf;

namespace RAG.Knowledge.AI.Infrastructure.Documents;

public sealed record ExtractedDocument(int PageCount, int TotalCharacters, List<(int PageNumber, string Text)> Pages);

public interface IDocumentTextExtractor
{
    ExtractedDocument Extract(Stream stream, string fileName, int maxPages = 0);
}

/// <summary>Local text extraction for PDF, DOCX, Markdown, and plain text.</summary>
public sealed class DocumentTextExtractor(IPdfTextExtractor pdf) : IDocumentTextExtractor
{
    public ExtractedDocument Extract(Stream stream, string fileName, int maxPages = 0)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension == ".pdf")
        {
            var content = pdf.Extract(stream, maxPages);
            return new(content.PageCount, content.TotalCharacters, content.Pages);
        }

        string text = extension switch
        {
            ".docx" => ExtractDocx(stream),
            ".md" or ".markdown" => NormalizeMarkdown(ReadText(stream)),
            ".txt" => ReadText(stream),
            _ => throw new InvalidDataException("Unsupported file format. Upload PDF, DOCX, Markdown (.md/.markdown), or plain text (.txt).")
        };

        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException("No readable text was found in the document.");
        return new(1, text.Length, [(1, text)]);
    }

    private static string ExtractDocx(Stream stream)
    {
        try
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var entry = archive.GetEntry("word/document.xml")
                ?? throw new InvalidDataException("The DOCX file is missing its main document content.");
            using var xmlStream = entry.Open();
            using var reader = XmlReader.Create(xmlStream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 50_000_000
            });
            var document = XDocument.Load(reader);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            var paragraphs = document.Descendants(w + "p").Select(p => string.Concat(p.Descendants()
                .Where(e => e.Name == w + "t" || e.Name == w + "tab" || e.Name == w + "br")
                .Select(e => e.Name == w + "t" ? e.Value : e.Name == w + "tab" ? "\t" : "\n")));
            return string.Join("\n", paragraphs);
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) when (ex is IOException or XmlException or InvalidOperationException)
        {
            throw new InvalidDataException("The DOCX file is invalid or could not be read.", ex);
        }
    }

    private static string ReadText(Stream stream)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(false, false), detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return reader.ReadToEnd();
    }

    private static string NormalizeMarkdown(string markdown)
    {
        // Keep headings, list text, and code while removing common inline markup.
        markdown = Regex.Replace(markdown, @"!\[([^\]]*)\]\([^)]*\)", "$1");
        markdown = Regex.Replace(markdown, @"\[([^\]]+)\]\([^)]*\)", "$1");
        markdown = Regex.Replace(markdown, @"(`{1,3}|\*\*|__|~~|\*|_)", "");
        markdown = Regex.Replace(markdown, @"(?m)^\s{0,3}#{1,6}\s*", "");
        markdown = Regex.Replace(markdown, @"(?m)^\s{0,3}(?:>|[-*+]\s|\d+\.\s)", "");
        return markdown;
    }
}
