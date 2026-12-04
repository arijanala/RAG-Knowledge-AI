using System.Net.Http.Headers;
using System.Text;

static class DemoCorpus
{
    private static readonly (string FileName, string[] Lines)[] Documents =
    [
        ("retrieval-eval-vector-store.pdf",
        [
            "VECTOR STORAGE AND SEARCH",
            "The knowledge assistant stores document passages as vectors in Qdrant.",
            "Each vector is produced locally by the BGE small English embedding model.",
            "At question time the API embeds the query and searches Qdrant using cosine similarity.",
            "Point payloads keep the document name, page number, chunk number, and source text."
        ]),
        ("retrieval-eval-scanned-pdf.pdf",
        [
            "OCR FOR SCANNED DOCUMENTS",
            "A scanned PDF page may contain only an image and no selectable text.",
            "Poppler renders such a page to a bounded size image on the local machine.",
            "Tesseract recognizes the words locally and the extracted text can then be indexed.",
            "OCR is optional because image conversion and text recognition use extra CPU time."
        ]),
        ("retrieval-eval-search-metrics.pdf",
        [
            "RETRIEVAL EVALUATION METRICS",
            "Recall at K measures how many manually relevant passages appear in the first K results.",
            "Mean reciprocal rank rewards placing the first relevant passage near the top.",
            "Precision at K is the share of the first K results judged relevant.",
            "Hit rate counts queries that return at least one relevant passage."
        ]),
        ("retrieval-eval-citations.pdf",
        [
            "SOURCE PDF CITATIONS",
            "The document store retains original PDF files on the local filesystem.",
            "A citation link identifies the source document and the page that supports an answer.",
            "The browser opens the retained PDF directly at that page.",
            "The passage excerpt is displayed with the citation so a reader can verify its context."
        ])
    ];

    public static async Task<List<string>> SeedAsync(HttpClient client, string baseUrl)
    {
        var endpoint = new Uri(new Uri(baseUrl.TrimEnd('/') + "/"), "api/v1/documents/index");
        var documentIds = new List<string>();
        try
        {
            foreach (var document in Documents)
            {
                using var form = new MultipartFormDataContent();
                using var pdf = new ByteArrayContent(CreatePdf(document.Lines));
                pdf.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
                form.Add(pdf, "file", document.FileName);

                using var response = await client.PostAsync(endpoint, form);
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException($"Indexing {document.FileName} failed: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                documentIds.Add(json.RootElement.GetProperty("documentId").GetString()!);
                Console.WriteLine($"Seeded demo document: {document.FileName}");
            }
            return documentIds;
        }
        catch
        {
            await CleanupAsync(client, baseUrl, documentIds);
            throw;
        }
    }

    public static async Task CleanupAsync(HttpClient client, string baseUrl, IEnumerable<string> documentIds)
    {
        var root = new Uri(new Uri(baseUrl.TrimEnd('/') + "/"), "api/v1/documents/");
        foreach (var documentId in documentIds)
        {
            try
            {
                using var response = await client.DeleteAsync(new Uri(root, Uri.EscapeDataString(documentId)));
                if (!response.IsSuccessStatusCode)
                    Console.Error.WriteLine($"Warning: could not remove temporary demo document {documentId}: {(int)response.StatusCode}");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                Console.Error.WriteLine($"Warning: could not remove temporary demo document {documentId}: {ex.Message}");
            }
        }
    }

    private static byte[] CreatePdf(IEnumerable<string> lines)
    {
        var content = new StringBuilder("BT\n/F1 12 Tf\n50 740 Td\n");
        foreach (var line in lines)
            content.Append('(').Append(Escape(line)).Append(") Tj\n0 -24 Td\n");
        content.Append("ET\n");
        var contentBytes = Encoding.ASCII.GetBytes(content.ToString());

        using var output = new MemoryStream();
        Write(output, "%PDF-1.4\n");
        var offsets = new List<long> { 0 };
        AddObject(output, offsets, "<< /Type /Catalog /Pages 2 0 R >>");
        AddObject(output, offsets, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        AddObject(output, offsets, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>");
        AddObject(output, offsets, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        offsets.Add(output.Position);
        Write(output, $"5 0 obj\n<< /Length {contentBytes.Length} >>\nstream\n");
        output.Write(contentBytes);
        Write(output, "endstream\nendobj\n");

        var xrefOffset = output.Position;
        Write(output, "xref\n0 6\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1))
            Write(output, $"{offset:0000000000} 00000 n \n");
        Write(output, $"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return output.ToArray();
    }

    private static void AddObject(Stream output, List<long> offsets, string value)
    {
        offsets.Add(output.Position);
        Write(output, $"{offsets.Count - 1} 0 obj\n{value}\nendobj\n");
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
    private static void Write(Stream stream, string value) => stream.Write(Encoding.ASCII.GetBytes(value));
}
