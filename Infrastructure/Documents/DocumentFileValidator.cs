using RAG.Knowledge.AI.Domain;
using RAG.Knowledge.AI.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Infrastructure.Documents;

public interface IDocumentFileValidator
{
    PdfValidationResult Validate(IFormFile? file);
}

public sealed class DocumentFileValidator(IOptions<PdfOptions> options) : IDocumentFileValidator
{
    private static readonly HashSet<string> Supported = [".pdf", ".docx", ".md", ".markdown", ".txt"];

    public PdfValidationResult Validate(IFormFile? file)
    {
        if (file is null || file.Length == 0) return PdfValidationResult.Fail("The uploaded file is empty.");
        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!Supported.Contains(extension)) return PdfValidationResult.Fail("Supported formats are PDF, DOCX, Markdown (.md/.markdown), and plain text (.txt).");
        long max = options.Value.MaxFileSizeMb * 1024L * 1024L;
        if (file.Length > max) return PdfValidationResult.Fail($"Maximum document size is {options.Value.MaxFileSizeMb} MB.");
        return PdfValidationResult.Ok();
    }
}
