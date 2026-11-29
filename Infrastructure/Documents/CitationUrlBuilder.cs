namespace RAG.Knowledge.AI.Infrastructure.Documents;

/// <summary>Builds a deep link that opens the stored PDF at the cited page and text.</summary>
public static class CitationUrlBuilder
{
    private const int QuoteLimit = 600;

    public static string? Build(string? documentId, int? pageNumber, int? chunkIndex, string? quote)
    {
        if (string.IsNullOrWhiteSpace(documentId)) return null;

        var url = $"/api/v1/documents/{Uri.EscapeDataString(documentId)}/file";
        var parameters = new List<string>();

        if (pageNumber is > 0) parameters.Add($"page={pageNumber.Value}");
        if (chunkIndex is >= 0) parameters.Add($"chunk={chunkIndex.Value}");

        if (!string.IsNullOrWhiteSpace(quote))
        {
            var excerpt = quote.Length > QuoteLimit ? quote[..QuoteLimit] : quote;
            parameters.Add($"quote={Uri.EscapeDataString(excerpt)}");
        }

        return parameters.Count == 0 ? url : url + "?" + string.Join('&', parameters);
    }
}
