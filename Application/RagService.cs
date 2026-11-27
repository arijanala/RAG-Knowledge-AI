using System.Diagnostics;
using RAG.Knowledge.AI.Contracts;
using RAG.Knowledge.AI.Domain;
using RAG.Knowledge.AI.Infrastructure.Chunking;
using RAG.Knowledge.AI.Infrastructure.OpenCode;
using RAG.Knowledge.AI.Infrastructure.Prompts;
using RAG.Knowledge.AI.Infrastructure.Qdrant;
using RAG.Knowledge.AI.Options;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Application;

public sealed class RagService : IRagService
{
    private readonly IEmbeddingGenerator _embeddings;
    private readonly IOpenCodeChatClient _chat;
    private readonly IVectorStore _store;
    private readonly IPromptTemplate _prompt;
    private readonly ITokenCounter _tokens;
    private readonly RetrievalOptions _retrieval;
    private readonly OpenCodeOptions _openCode;
    private readonly RagOptions _rag;
    private readonly ILogger<RagService> _log;

    public RagService(
        IEmbeddingGenerator embeddings,
        IOpenCodeChatClient chat,
        IVectorStore store,
        IPromptTemplate prompt,
        ITokenCounter tokens,
        IOptions<RetrievalOptions> retrieval,
        IOptions<OpenCodeOptions> openCode,
        IOptions<RagOptions> rag,
        ILogger<RagService> log)
    {
        _embeddings = embeddings;
        _chat = chat;
        _store = store;
        _prompt = prompt;
        _tokens = tokens;
        _retrieval = retrieval.Value;
        _openCode = openCode.Value;
        _rag = rag.Value;
        _log = log;
    }

    public async Task<AskResponse> AskAsync(DocumentAskRequest request, CancellationToken cancellationToken)
    {
        var totalSw = Stopwatch.StartNew();
        int limit = Math.Clamp(request.Limit ?? _retrieval.DefaultLimit, 1, _retrieval.MaxLimit);
        double scoreThreshold = request.ScoreThreshold ?? _retrieval.ScoreThreshold;

        // 1. Embed
        var embeddingSw = Stopwatch.StartNew();
        var queryVector = await _embeddings.EmbedAsync(request.Query, cancellationToken);
        embeddingSw.Stop();

        // 2. Retrieve
        var retrievalSw = Stopwatch.StartNew();
        var hits = await _store.SearchAsync(new VectorQuery(
            Vector: queryVector,
            Limit: limit,
            ScoreThreshold: scoreThreshold,
            DocumentId: request.DocumentId,
            TenantId: request.TenantId,
            FileName: request.FileName,
            Hybrid: _retrieval.Hybrid,
            HybridQueryText: request.Query), cancellationToken);
        retrievalSw.Stop();

        var retrieved = hits.Where(h => !string.IsNullOrWhiteSpace(h.Text)).ToList();

        // No relevant evidence -> insufficient_evidence (not a fabricated answer).
        if (retrieved.Count == 0)
        {
            totalSw.Stop();
            return new AskResponse(
                Answer: "I couldn't find any relevant passages in the indexed documents to answer this question.",
                Status: AnswerStatus.InsufficientEvidence,
                Model: _openCode.Model,
                Performance: new PerformanceMeta(totalSw.ElapsedMilliseconds, embeddingSw.ElapsedMilliseconds, retrievalSw.ElapsedMilliseconds, 0, 0, 0, 0),
                Notice: "No chunks met the score threshold.");
        }

        // 3. Build evidence with token budget.
        var evidence = BuildEvidence(retrieved, _retrieval.MaxContextTokens);

        // 4. Generate answer with LLM + fallbacks.
        var generationSw = Stopwatch.StartNew();
        var system = _prompt.SystemPrompt;
        var user = _prompt.BuildUserPrompt(request.Query, evidence);
        var messages = new List<ChatMessage> { new("system", system), new("user", user) };
        var numPredict = _rag.NumPredict > 0 ? _rag.NumPredict : _openCode.NumPredict;

        ChatResult? result = null;
        string? notice = null;
        var model = _openCode.Model;

        try
        {
            result = await _chat.ChatAsync(model, messages, new ChatOptions(
                NumPredict: numPredict, NumCtx: _openCode.NumCtx, Temperature: _openCode.Temperature), think: _openCode.Think, cancellationToken);

            // Retry once on EMPTY answer only (no num_predict doubling; CPU latency + cap matter). Not on truncation.`n            if (string.IsNullOrWhiteSpace(result.Answer))
            {
                var retry = await _chat.ChatAsync(model, messages, new ChatOptions(
                    NumPredict: numPredict, NumCtx: _openCode.NumCtx, Temperature: _openCode.Temperature), think: _openCode.Think, cancellationToken);
                if (!string.IsNullOrWhiteSpace(retry.Answer)) result = retry;
            }

            // Fallback model.
            if (string.IsNullOrWhiteSpace(result.Answer) && !string.IsNullOrWhiteSpace(_openCode.FallbackModel))
            {
                _log.LogWarning("Primary model produced empty answer; trying fallback {Fallback}.", _openCode.FallbackModel);
                result = await _chat.ChatAsync(_openCode.FallbackModel!, messages, new ChatOptions(
                    NumPredict: numPredict, NumCtx: _openCode.NumCtx, Temperature: _openCode.Temperature), think: _openCode.Think, cancellationToken);
                model = _openCode.FallbackModel!;
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "LLM generation failed.");
            result = null;
            notice = "Answer generation failed; no synthesized answer.";
        }

        generationSw.Stop();
        totalSw.Stop();

        string answer;
        AnswerStatus status;

        if (result != null && !string.IsNullOrWhiteSpace(result.Answer))
        {
            var (cleaned, _) = CitationVerifier.Verify(result.Answer, retrieved.Count);
            answer = string.IsNullOrWhiteSpace(cleaned) ? result.Answer.Trim() : cleaned;
            status = AnswerStatus.Answered;
        }
        else
        {
            // Retrieval-only fallback: no synthesized answer.
            answer = "The model could not produce an answer.";
            status = AnswerStatus.RetrievalOnly;
            notice ??= "Answer generation failed; no synthesized answer.";
        }

        int promptTokens = result?.PromptTokens ?? 0;
        int generatedTokens = result?.GeneratedTokens ?? 0;
        long evalNs = result?.EvalDurationNs ?? 0;
        double tokPerSec = evalNs > 0 ? Math.Round(generatedTokens / (evalNs / 1_000_000_000.0), 2) : 0;

        return new AskResponse(
            Answer: answer,
            Status: status,
            Model: model,
            Performance: new PerformanceMeta(
                totalSw.ElapsedMilliseconds,
                embeddingSw.ElapsedMilliseconds,
                retrievalSw.ElapsedMilliseconds,
                generationSw.ElapsedMilliseconds,
                promptTokens,
                generatedTokens,
                tokPerSec),
            Notice: notice);
    }

    private List<string> BuildEvidence(List<RetrievedChunk> retrieved, int maxContextTokens)
    {
        var blocks = new List<string>();
        int budget = maxContextTokens > 0 ? maxContextTokens : int.MaxValue;
        int used = 0;

        for (int i = 0; i < retrieved.Count; i++)
        {
            var c = retrieved[i];
            var block = $"[Source {i + 1}]\nFile: {c.FileName ?? "Unknown"}\nPage: {c.PageNumber?.ToString() ?? "Unknown"}\nChunk index: {c.ChunkIndex?.ToString() ?? "Unknown"}\nContent:\n{c.Text}";
            int t = _tokens.CountTokens(block);
            if (used + t > budget && blocks.Count > 0) break; // keep at least one
            blocks.Add(block);
            used += t;
        }
        return blocks;
    }
}
