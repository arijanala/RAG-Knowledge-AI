using System.ComponentModel.DataAnnotations;

namespace RAG.Knowledge.AI.Options;

public sealed class QdrantOptions
{
    public const string SectionName = "Qdrant";

    [Required, Url]
    public string BaseUrl { get; set; } = "http://localhost:6333";
    [Required, RegularExpression(@"^[A-Za-z0-9_-]+$")]
    public string CollectionName { get; set; } = "knowledge_chunks";
    [Range(1, 8192)]
    public int VectorSize { get; set; } = 768;
    public string Distance { get; set; } = "Cosine";
    public bool OnDiskPayload { get; set; } = true;
    public bool CreatePayloadIndexes { get; set; } = true;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
    public string? ApiKey { get; set; }
    public bool WaitForResult { get; set; } = true;
    public string[] PayloadIndexes { get; set; } =
    {
        "documentId", "tenantId", "fileName", "pageNumber", "chunkIndex", "documentHash", "documentVersion"
    };
}
