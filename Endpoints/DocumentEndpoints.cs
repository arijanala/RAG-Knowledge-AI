using RAG.Knowledge.AI.Application;
using RAG.Knowledge.AI.Contracts;
using RAG.Knowledge.AI.Domain;
using RAG.Knowledge.AI.Infrastructure.Background;
using RAG.Knowledge.AI.Infrastructure.Pdf;
using RAG.Knowledge.AI.Options;
using RAG.Knowledge.AI.Infrastructure.Qdrant;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Endpoints;

public static class DocumentEndpoints
{
    public static RouteGroupBuilder MapDocumentEndpoints(this RouteGroupBuilder group)
    {
        var docs = group.MapGroup("/documents");

        // ---------------- Preview ----------------
        docs.MapPost("/preview", (
            IFormFile file,
            IPdfValidator validator,
            IPdfTextExtractor extractor,
            RAG.Knowledge.AI.Infrastructure.Chunking.ITextChunker chunker,
            IOptions<ChunkingOptions> chunkingOptions,
            CancellationToken cancellationToken) =>
        {
            var validation = validator.Validate(file);
            if (!validation.IsValid) return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = new[] { validation.Error! } });

            try
            {
                using var stream = file.OpenReadStream();
                var content = extractor.Extract(stream);
                var docChunks = chunker.ChunkDocument(content.Pages, chunkingOptions.Value);
                var chunks = docChunks
                    .Select(c => new DocumentChunkDto(c.ChunkIndex, c.PageNumber, c.Text))
                    .ToList();

                return Results.Ok(new PreviewResponse(
                    FileName: Path.GetFileName(file.FileName),
                    PageCount: content.PageCount,
                    TotalCharacters: content.TotalCharacters,
                    ChunkCount: chunks.Count,
                    Chunks: chunks));
            }
            catch (InvalidDataException ex) { return Results.UnprocessableEntity(new { error = "Could not process the PDF.", detail = ex.Message }); }
            catch (Exception) { return Results.UnprocessableEntity(new { error = "Could not process the PDF." }); }
        })
        .DisableAntiforgery();

        // ---------------- Index (sync) ----------------
        docs.MapPost("/index", async (
            IFormFile file,
            IPdfValidator validator,
            IDocumentIngestionService ingestion,
            CancellationToken cancellationToken) =>
        {
            var validation = validator.Validate(file);
            if (!validation.IsValid) return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = new[] { validation.Error! } });

            using var stream = file.OpenReadStream();
            var result = await ingestion.IndexPdfAsync(new IndexPdfRequest(
                PdfStream: stream,
                FileName: Path.GetFileName(file.FileName),
                ContentType: file.ContentType), cancellationToken);

            return result.IsSuccess
                ? Results.Ok(ToIndexResponse(result.Value!))
                : result.Kind == RAG.Knowledge.AI.Common.ResultErrorKind.Validation
                    ? Results.UnprocessableEntity(new { error = result.Error })
                    : Results.Problem(title: "Document indexing failed", statusCode: 500);
        })
        .DisableAntiforgery();

        // ---------------- Index (async, 202) ----------------
        docs.MapPost("/index/async", async (
            IFormFile file,
            IPdfValidator validator,
            IIndexingJobQueue queue,
            CancellationToken cancellationToken) =>
        {
            var validation = validator.Validate(file);
            if (!validation.IsValid) return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = new[] { validation.Error! } });

            byte[] bytes;
            await using (var stream = file.OpenReadStream())
            {
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms, cancellationToken);
                bytes = ms.ToArray();
            }

            var jobId = Guid.NewGuid().ToString("N");
            await queue.EnqueueAsync(new IndexingJobRequest(jobId, bytes, Path.GetFileName(file.FileName), null, null), cancellationToken);

            return Results.Accepted($"/api/v1/documents/index/jobs/{jobId}", new { jobId, status = "Queued" });
        })
        .DisableAntiforgery();

        // ---------------- Job status ----------------
        docs.MapGet("/index/jobs/{jobId}", (string jobId, IIndexingJobQueue queue) =>
        {
            var job = queue.GetJob(jobId);
            if (job == null) return Results.NotFound();
            return Results.Ok(new IndexingJobResponse(
                job.JobId, job.DocumentId, job.FileName, job.Status.ToString(),
                job.IndexedChunks, job.TotalChunks, job.Error, job.CreatedAt, job.CompletedAt));
        });

        // ---------------- Search ----------------
        docs.MapPost("/search", async (
            DocumentSearchRequest request,
            ISemanticSearchService search,
            IOptions<OpenCodeOptions> options,
            IOptions<RetrievalOptions> retrieval,
            CancellationToken cancellationToken) =>
        {
            var invalid = ValidateQuery(request.Query, options.Value.MaxQueryLength, request.Limit, retrieval.Value.MaxLimit);
            if (invalid != null) return invalid;
            var response = await search.SearchAsync(request, cancellationToken);
            return Results.Ok(response);
        });

        // ---------------- Ask (RAG) ----------------
        docs.MapPost("/ask", async (
            DocumentAskRequest request,
            IRagService rag,
            IOptions<OpenCodeOptions> options,
            IOptions<RetrievalOptions> retrieval,
            CancellationToken cancellationToken) =>
        {
            var invalid = ValidateQuery(request.Query, options.Value.MaxQueryLength, request.Limit, retrieval.Value.MaxLimit);
            if (invalid != null) return invalid;
            var response = await rag.AskAsync(request, cancellationToken);
            return Results.Ok(response);
        });

        // ---------------- Delete document ----------------
        docs.MapDelete("/{documentId}", async (
            string documentId,
            IDocumentIngestionService ingestion,
            CancellationToken cancellationToken) =>
        {
            var deleted = await ingestion.DeleteDocumentAsync(documentId, null, cancellationToken);
            return Results.Ok(new DeleteDocumentResponse(documentId, deleted, "Document removed from the index."));
        });

        // ---------------- List / get documents ----------------
        docs.MapGet("/", async (IVectorStore store, CancellationToken cancellationToken) =>
        {
            var docsList = await store.ListDocumentsAsync(null, cancellationToken);
            return Results.Ok(docsList);
        });

        docs.MapGet("/{documentId}", async (string documentId, IVectorStore store, CancellationToken cancellationToken) =>
        {
            var doc = await store.GetDocumentAsync(documentId, null, cancellationToken);
            return doc == null ? Results.NotFound() : Results.Ok(doc);
        });

        return group;
    }

    private static IResult? ValidateQuery(string? query, int maxQueryLength, int? limit, int maxLimit)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(query)) errors["query"] = new[] { "Query cannot be empty." };
        else if (query!.Length > maxQueryLength) errors["query"] = new[] { $"Query too long (max {maxQueryLength})." };
        if (limit.HasValue && (limit.Value < 1 || limit.Value > maxLimit))
            errors["limit"] = new[] { $"Limit must be between 1 and {maxLimit}." };
        return errors.Count > 0 ? Results.ValidationProblem(errors) : null;
    }

    private static IndexResponse ToIndexResponse(IndexOutcome o) => new(
        Message: "Document indexed successfully.",
        DocumentId: o.DocumentId,
        FileName: o.FileName,
        PageCount: o.PageCount,
        TotalCharacters: o.TotalCharacters,
        IndexedChunks: o.IndexedChunks,
        DocumentHash: o.DocumentHash,
        DocumentVersion: o.DocumentVersion,
        Collection: o.Collection,
        ElapsedMs: o.ElapsedMs,
        Warnings: o.Warnings);
}
// (no marker needed)
