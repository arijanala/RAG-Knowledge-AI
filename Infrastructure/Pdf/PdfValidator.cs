using RAG.Knowledge.AI.Domain;
using RAG.Knowledge.AI.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Infrastructure.Pdf;

public sealed class PdfValidator : IPdfValidator
{
    private readonly PdfOptions _options;
    public PdfValidator(IOptions<PdfOptions> options) => _options = options.Value;

    public PdfValidationResult Validate(IFormFile? file)
    {
        if (file is null || file.Length == 0)
            return PdfValidationResult.Fail("Please upload a PDF file.");

        if (!string.Equals(Path.GetExtension(file.FileName), ".pdf", StringComparison.OrdinalIgnoreCase))
            return PdfValidationResult.Fail("Only PDF files are supported.");

        // content-type is a hint, not proof; we also sniff the %PDF header in extraction
        if (!string.IsNullOrWhiteSpace(file.ContentType) &&
            !file.ContentType.Contains("pdf", StringComparison.OrdinalIgnoreCase) &&
            !file.ContentType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
            return PdfValidationResult.Fail("Content-Type must be application/pdf.");

        long maxBytes = _options.MaxFileSizeMb * 1024L * 1024L;
        if (file.Length > maxBytes)
            return PdfValidationResult.Fail($"Maximum PDF size is {_options.MaxFileSizeMb} MB.");

        return PdfValidationResult.Ok();
    }
}
