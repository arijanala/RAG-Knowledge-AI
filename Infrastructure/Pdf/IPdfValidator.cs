using RAG.Knowledge.AI.Domain;
using Microsoft.AspNetCore.Http;

namespace RAG.Knowledge.AI.Infrastructure.Pdf;

public interface IPdfValidator
{
    PdfValidationResult Validate(IFormFile? file);
}
