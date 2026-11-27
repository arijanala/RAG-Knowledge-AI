namespace RAG.Knowledge.AI.Domain;

public readonly record struct PdfValidationResult(bool IsValid, string? Error)
{
    public static PdfValidationResult Ok() => new(true, null);
    public static PdfValidationResult Fail(string error) => new(false, error);
}
