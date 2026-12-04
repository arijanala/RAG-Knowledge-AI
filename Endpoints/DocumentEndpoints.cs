using RAG.Knowledge.AI.Application;
using RAG.Knowledge.AI.Contracts;
using RAG.Knowledge.AI.Domain;
using RAG.Knowledge.AI.Infrastructure.Background;
using RAG.Knowledge.AI.Infrastructure.Documents;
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
            IDocumentFileValidator validator,
            IDocumentTextExtractor extractor,
            RAG.Knowledge.AI.Infrastructure.Chunking.ITextChunker chunker,
            IOptions<ChunkingOptions> chunkingOptions,
            CancellationToken cancellationToken) =>
        {
            var validation = validator.Validate(file);
            if (!validation.IsValid) return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = new[] { validation.Error! } });

            try
            {
                using var stream = file.OpenReadStream();
                var content = extractor.Extract(stream, file.FileName);
                var docChunks = chunker.ChunkDocument(content.Pages, chunkingOptions.Value);
                var totalChunkCount = docChunks.Count;
                var chunks = new List<DocumentChunkDto>();
                int chars = 0;
                foreach (var c in docChunks)
                {
                    if (chunks.Count >= 20 || chars + c.Text.Length > 20_000) break;
                    chunks.Add(new DocumentChunkDto(c.ChunkIndex, c.PageNumber, c.Text));
                    chars += c.Text.Length;
                }

                return Results.Ok(new PreviewResponse(
                    FileName: SafeFileName(file.FileName),
                    PageCount: Path.GetExtension(file.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? content.PageCount : 0,
                    TotalCharacters: content.TotalCharacters,
                    ChunkCount: totalChunkCount,
                    Chunks: chunks));
            }
            catch (InvalidDataException ex) { return Results.UnprocessableEntity(new { error = ex.Message, code = "DOCUMENT_EXTRACTION_FAILED" }); }
            catch (Exception) { return Results.UnprocessableEntity(new { error = "Could not extract text from the document.", code = "DOCUMENT_PROCESSING_FAILED" }); }
        })
        .DisableAntiforgery();

        // ---------------- Index (sync) ----------------
        docs.MapPost("/index", async (
            IFormFile file,
            IDocumentFileValidator validator,
            IDocumentIngestionService ingestion,
            CancellationToken cancellationToken) =>
        {
            var validation = validator.Validate(file);
            if (!validation.IsValid) return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = new[] { validation.Error! } });

            using var stream = file.OpenReadStream();
            var result = await ingestion.IndexDocumentAsync(new IndexDocumentRequest(
                DocumentStream: stream,
                FileName: SafeFileName(file.FileName),
                ContentType: file.ContentType), cancellationToken);

            if (result.IsSuccess) return Results.Ok(ToIndexResponse(result.Value!));
            if (result.Kind == RAG.Knowledge.AI.Common.ResultErrorKind.Conflict)
            {
                var existingId = result.Error!.Split(':', 2).Last();
                return Results.Conflict(new { error = "This file's contents are already indexed.", code = "DOCUMENT_DUPLICATE", documentId = existingId });
            }
            return result.Kind == RAG.Knowledge.AI.Common.ResultErrorKind.Validation
                ? Results.UnprocessableEntity(new { error = result.Error, code = "DOCUMENT_INDEXING_INVALID" })
                : Results.Problem(title: "Document indexing failed", detail: IndexingFailureMessage(result.Error), statusCode: 500);
        })
        .DisableAntiforgery();

        // ---------------- Index (async, 202) ----------------
        docs.MapPost("/index/async", async (
            IFormFile file,
            IDocumentFileValidator validator,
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
            var accepted = queue.TryEnqueue(new IndexingJobRequest(jobId, bytes, SafeFileName(file.FileName), null, null, file.ContentType));
            if (!accepted)
                return Results.Problem(title: "Indexing queue is full", statusCode: StatusCodes.Status503ServiceUnavailable);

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
                job.IndexedChunks, job.TotalChunks, job.Error, job.CreatedAt, job.CompletedAt, job.Stage));
        });

        // ---------------- Search ----------------
        docs.MapPost("/search", async (
            DocumentSearchRequest request,
            ISemanticSearchService search,
            IOptions<OpenCodeOptions> options,
            IOptions<RetrievalOptions> retrieval,
            CancellationToken cancellationToken) =>
        {
            var invalid = ValidateQuery(request.Query, options.Value.MaxQueryLength, request.Limit, retrieval.Value.MaxLimit, request.ScoreThreshold);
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
            IOptions<RagOptions> ragOptions,
            CancellationToken cancellationToken) =>
        {
            var invalid = ValidateQuery(request.Query, options.Value.MaxQueryLength, request.Limit, retrieval.Value.MaxLimit, request.ScoreThreshold);
            if (invalid != null) return invalid;
            var invalidHistory = ValidateConversationHistory(request.History, ragOptions.Value);
            if (invalidHistory != null) return invalidHistory;
            var response = await rag.AskAsync(request, cancellationToken);
            return Results.Ok(response);
        });

        // ---------------- Source PDF for citation deep links ----------------
        docs.MapGet("/{documentId}/file", async (
            string documentId,
            HttpContext httpContext,
            IDocumentBlobStore blobs,
            IVectorStore store,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(documentId) || documentId.Length > 200)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["documentId"] = new[] { "Invalid document id." } });

            var stored = await blobs.ReadAsync(documentId, null, cancellationToken);
            if (stored is null)
            {
                var known = await store.GetDocumentAsync(documentId, null, cancellationToken);
                return Results.NotFound(new
                {
                    error = known is null ? "Unknown document." : "Source file was not retained; re-index the document to enable source links.",
                    code = known is null ? "DOCUMENT_NOT_FOUND" : "SOURCE_NOT_STORED"
                });
            }

            // PDFs open in the native viewer; other original formats download safely.
            var disposition = Path.GetExtension(stored.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? "inline" : "attachment";
            httpContext.Response.Headers.ContentDisposition = $"{disposition}; filename=\"{SafeFileName(stored.FileName)}\"";
            return Results.File(
                stored.Bytes,
                stored.ContentType,
                enableRangeProcessing: true);
        });

        // ---------------- Delete document ----------------
        docs.MapDelete("/{documentId}", async (
            string documentId,
            IDocumentIngestionService ingestion,
            CancellationToken cancellationToken) =>
        {
            var deleted = await ingestion.DeleteDocumentAsync(documentId, null, cancellationToken);
            if (deleted == 0)
                return Results.NotFound(new { error = "Document not found in the index." });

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

    private static IResult? ValidateQuery(string? query, int maxQueryLength, int? limit, int maxLimit, double? scoreThreshold)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(query)) errors["query"] = new[] { "Query cannot be empty." };
        else if (query!.Length > maxQueryLength) errors["query"] = new[] { $"Query too long (max {maxQueryLength})." };
        if (limit.HasValue && (limit.Value < 1 || limit.Value > maxLimit))
            errors["limit"] = new[] { $"Limit must be between 1 and {maxLimit}." };
        if (scoreThreshold.HasValue && (double.IsNaN(scoreThreshold.Value) || scoreThreshold.Value < 0 || scoreThreshold.Value > 1))
            errors["scoreThreshold"] = new[] { "Score threshold must be between 0 and 1." };
        return errors.Count > 0 ? Results.ValidationProblem(errors) : null;
    }

    private static IResult? ValidateConversationHistory(List<ConversationTurn>? history, RagOptions options)
    {
        if (history is null || history.Count == 0) return null;

        var errors = new Dictionary<string, string[]>();
        if (history.Count > options.ConversationMaxTurns)
            errors["history"] = [$"At most {options.ConversationMaxTurns} prior turns are allowed."];

        long totalChars = 0;
        foreach (var turn in history)
        {
            if (turn is null || string.IsNullOrWhiteSpace(turn.Question) || string.IsNullOrWhiteSpace(turn.Answer))
            {
                errors["history"] = ["Each prior turn must include a question and an answer."];
                break;
            }
            totalChars += (long)turn.Question.Length + turn.Answer.Length;
        }

        if (totalChars > options.ConversationMaxChars)
            errors["history"] = [$"Conversation history exceeds the {options.ConversationMaxChars}-character limit."];

        return errors.Count > 0 ? Results.ValidationProblem(errors) : null;
    }

    private static string SafeFileName(string? fileName)
    {
        var name = Path.GetFileName((fileName ?? "upload.pdf").Replace('\\', '/').Replace('/', '_'));
        foreach (var invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        name = name.Trim().TrimStart('.', '_');
        return string.IsNullOrWhiteSpace(name) ? "upload.pdf" : name;
    }

    private static string IndexingFailureMessage(string? error) => error switch
    {
        "INDEXING_FAILED:embedding and vector storage" => "Text was extracted, but local embedding or Qdrant indexing failed. Check that Qdrant is running and retry.",
        "INDEXING_FAILED:source file storage" => "Vectors were created, but the original file could not be saved. Check local document storage permissions and retry.",
        "INDEXING_FAILED:chunking" => "Text was extracted, but it could not be split into searchable chunks.",
        "INDEXING_FAILED:text extraction" => "The file could not be converted to readable text. Check that it is a valid, unprotected document.",
        _ => "Document indexing failed. Check the API logs for details and retry."
    };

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
