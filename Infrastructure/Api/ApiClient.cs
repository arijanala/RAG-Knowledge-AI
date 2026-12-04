using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using RAG.Knowledge.AI.Contracts;

namespace RAG.Knowledge.AI.Infrastructure.Api;

/// <summary>Typed client for the API, used by the Blazor UI. Mirrors /api/v1.</summary>
public sealed class ApiClient
{
    private readonly HttpClient _http;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public ApiClient(HttpClient http) => _http = http;

    public async Task<ChatResponse?> ChatAsync(ChatRequest request, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/chat", request, ct);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<ChatResponse>(JsonOptions, ct);
    }

    public async Task<ChatResponse?> ChatSafeAsync(ChatRequest request, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/chat", request, ct);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<ChatResponse>(JsonOptions, ct);
    }

    public async Task<AskResponse?> AskAsync(DocumentAskRequest request, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/documents/ask", request, ct);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<AskResponse>(JsonOptions, ct);
    }

    public async Task<SearchResponse?> SearchAsync(DocumentSearchRequest request, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/documents/search", request, ct);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<SearchResponse>(JsonOptions, ct);
    }

    public async Task<PreviewResponse?> PreviewPdfAsync(Stream pdf, string fileName, CancellationToken ct = default)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StreamContent(pdf), "file", fileName);
        using var resp = await _http.PostAsync("/api/v1/documents/preview", content, ct);
        if (!resp.IsSuccessStatusCode) throw await ApiError(resp, ct);
        return await resp.Content.ReadFromJsonAsync<PreviewResponse>(JsonOptions, ct);
    }

    public async Task<IndexResponse?> IndexPdfAsync(Stream pdf, string fileName, CancellationToken ct = default)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StreamContent(pdf), "file", fileName);
        using var resp = await _http.PostAsync("/api/v1/documents/index", content, ct);
        if (!resp.IsSuccessStatusCode) throw await ApiError(resp, ct);
        return await resp.Content.ReadFromJsonAsync<IndexResponse>(JsonOptions, ct);
    }

    private static async Task<HttpRequestException> ApiError(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        try
        {
            using var json = JsonDocument.Parse(body);
            var message = json.RootElement.TryGetProperty("error", out var error) ? error.GetString()
                : json.RootElement.TryGetProperty("detail", out var detail) ? detail.GetString() : null;
            return new HttpRequestException(message ?? $"Document request failed ({(int)response.StatusCode}).", null, response.StatusCode);
        }
        catch (JsonException)
        {
            return new HttpRequestException($"Document request failed ({(int)response.StatusCode}).", null, response.StatusCode);
        }
    }

    public async Task<List<DocumentInfo>> ListDocumentsAsync(CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync("/api/v1/documents", ct);
        if (!resp.IsSuccessStatusCode) return new();
        return await resp.Content.ReadFromJsonAsync<List<DocumentInfo>>(JsonOptions, ct) ?? new();
    }

    public async Task<DeleteDocumentResponse?> DeleteDocumentAsync(string documentId, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"/api/v1/documents/{documentId}", ct);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<DeleteDocumentResponse>(JsonOptions, ct);
    }
}

// Reuse Qdrant DocumentInfo shape returned by GET /documents without depending on infra in the UI layer.
public sealed record DocumentInfo(
    string DocumentId,
    string? FileName,
    int ChunkCount,
    int? PageCount,
    string? DocumentHash,
    int DocumentVersion,
    string? TenantId);
