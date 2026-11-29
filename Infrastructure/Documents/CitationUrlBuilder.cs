namespace RAG.Knowledge.AI.Infrastructure.Documents;

/// <summary>Builds a link that opens the stored PDF directly at the cited page.</summary>
public static class CitationUrlBuilder
{
    /// <summary>
    /// Native PDF viewers use a <c>#page=N</c> fragment. The file endpoint serves the
    /// PDF inline, so no intermediate viewer page is needed.
    /// </summary>
    public static string? Build(string? documentId, int? pageNumber)
    {
        if (string.IsNullOrWhiteSpace(documentId)) return null;

        var url = $"/api/v1/documents/{Uri.EscapeDataString(documentId)}/file";
        return pageNumber is > 0 ? url + $"#page={pageNumber.Value}" : url;
    }
}
