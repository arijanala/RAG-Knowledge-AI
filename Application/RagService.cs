using System.Diagnostics;
using RAG.Knowledge.AI.Contracts;
using RAG.Knowledge.AI.Domain;
using RAG.Knowledge.AI.Infrastructure.Chunking;
using RAG.Knowledge.AI.Infrastructure.Documents;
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
        var history = PrepareHistory(request.History);
        var retrievalQuery = history.Count == 0
            ? request.Query
            : $"{request.Query}\nRecent conversation for context:\n{history[^1].Question}\n{history[^1].Answer}";
        int limit = Math.Clamp(request.Limit ?? _retrieval.DefaultLimit, 1, _retrieval.MaxLimit);
        double scoreThreshold = SemanticSearchService.NormalizeScoreThreshold(request.ScoreThreshold ?? _retrieval.ScoreThreshold);

        // 1. Embed
        var embeddingSw = Stopwatch.StartNew();
        var queryVector = await _embeddings.EmbedAsync(retrievalQuery, cancellationToken);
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

        // 3. Build evidence with token budget (reserve room for the system prompt and question).
        var system = _prompt.SystemPrompt;
        var historyTokens = history.Sum(turn => _tokens.CountTokens($"Prior question: {turn.Question}\nPrior answer: {turn.Answer}"))
            + history.Count * 16;
        var reservedTokens = _tokens.CountTokens(system) + _tokens.CountTokens(request.Query) + historyTokens + 32;
        var evidence = BuildEvidence(retrieved, _retrieval.MaxContextTokens, reservedTokens);

        // 4. Generate answer with LLM + fallbacks.
        var generationSw = Stopwatch.StartNew();
        var user = _prompt.BuildUserPrompt(request.Query, evidence.Blocks, history);
        var messages = new List<ChatMessage> { new("system", system), new("user", user) };
        var numPredict = _rag.NumPredict > 0 ? _rag.NumPredict : _openCode.NumPredict;
        ChatOptions Options() => new(
            NumPredict: numPredict, NumCtx: _openCode.NumCtx, Temperature: _openCode.Temperature);

        ChatResult? result = null;
        string? notice = null;
        var model = _openCode.Model;

        try
        {
            result = await _chat.ChatAsync(model, messages, Options(), think: _openCode.Think, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "LLM generation failed.");
            notice = "Answer generation failed; no synthesized answer.";
        }

        // Retry once on EMPTY answer only. A failed retry must not discard a usable primary answer.
        if (result is not null && string.IsNullOrWhiteSpace(result.Answer))
        {
            try
            {
                var retry = await _chat.ChatAsync(model, messages, Options(), think: _openCode.Think, cancellationToken);
                if (!string.IsNullOrWhiteSpace(retry.Answer)) result = retry;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Retry for {Model} failed; keeping the primary response.", model);
                notice ??= "Retry failed; kept the primary response.";
            }
        }

        if ((result is null || string.IsNullOrWhiteSpace(result.Answer)) &&
            !string.IsNullOrWhiteSpace(_openCode.FallbackModel) && _openCode.FallbackModel != model)
        {
            _log.LogWarning("Primary model produced no answer; trying fallback {Fallback}.", _openCode.FallbackModel);
            try
            {
                result = await _chat.ChatAsync(_openCode.FallbackModel!, messages, Options(), think: _openCode.Think, cancellationToken);
                model = _openCode.FallbackModel!;
                notice = null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Fallback model {Fallback} failed.", _openCode.FallbackModel);
            }
        }

        generationSw.Stop();
        totalSw.Stop();

        string answer;
        AnswerStatus status;
        var citations = new List<CitationDto>();

        if (result is not null && !string.IsNullOrWhiteSpace(result.Answer))
        {
            // Validate against the chunks actually sent to the model, not all retrieved hits.
            var (cleaned, cited) = CitationVerifier.Verify(result.Answer, evidence.Included.Count);
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                answer = "The model produced no valid citations; answer withheld.";
                status = AnswerStatus.RetrievalOnly;
                notice ??= "All citations were invalid.";
            }
            else
            {
                answer = cleaned;
                status = AnswerStatus.Answered;
                citations = evidence.Included
                    .Select((chunk, i) => (Chunk: chunk, Source: i + 1))
                    .Where(x => cited.Contains(x.Source))
                    .Select(x => new CitationDto(
                        DocumentId: x.Chunk.DocumentId,
                        FileName: x.Chunk.FileName,
                        PageNumber: x.Chunk.PageNumber,
                        ChunkIndex: x.Chunk.ChunkIndex,
                        Score: Math.Round(x.Chunk.Score, 6),
                        Text: Excerpt(x.Chunk.Text, 240),
                        SourceUrl: CitationUrlBuilder.Build(x.Chunk.DocumentId, x.Chunk.PageNumber),
                        SourceNumber: x.Source))
                    .ToList();
            }
        }
        else
        {
            answer = "The model could not produce an answer.";
            status = AnswerStatus.RetrievalOnly;
            notice ??= "Answer generation failed; no synthesized answer.";
        }

        // The CLI does not report token usage; estimate from the actual prompt/answer.
        int promptTokens = result?.PromptTokens > 0 ? result!.PromptTokens : _tokens.CountTokens(system + user);
        int generatedTokens = result?.GeneratedTokens > 0 ? result!.GeneratedTokens : _tokens.CountTokens(result?.Answer ?? "");
        double seconds = generationSw.Elapsed.TotalSeconds;
        double tokPerSec = seconds > 0 ? Math.Round(generatedTokens / seconds, 2) : 0;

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
            Notice: notice,
            Citations: citations);
    }

    private List<ConversationTurn> PrepareHistory(List<ConversationTurn>? requested)
    {
        if (requested is null || _rag.ConversationMaxTurns == 0 || _rag.ConversationMaxTokens == 0)
            return [];

        var bounded = new List<ConversationTurn>();
        var usedTokens = 0;
        foreach (var turn in requested.TakeLast(_rag.ConversationMaxTurns).Reverse())
        {
            if (string.IsNullOrWhiteSpace(turn.Question) || string.IsNullOrWhiteSpace(turn.Answer))
                continue;

            var turnTokens = _tokens.CountTokens($"Prior question: {turn.Question}\nPrior answer: {turn.Answer}");
            if (usedTokens + turnTokens > _rag.ConversationMaxTokens)
                break;

            bounded.Insert(0, turn);
            usedTokens += turnTokens;
        }
        return bounded;
    }

    private (List<string> Blocks, List<RetrievedChunk> Included) BuildEvidence(
        List<RetrievedChunk> retrieved, int maxContextTokens, int reservedTokens)
    {
        var blocks = new List<string>();
        var included = new List<RetrievedChunk>();
        long budget = maxContextTokens > 0 ? Math.Max(1, (long)maxContextTokens - reservedTokens) : long.MaxValue;
        long used = 0;

        for (int i = 0; i < retrieved.Count; i++)
        {
            var c = retrieved[i];
            int allowance = (int)Math.Clamp(budget - used, 1, int.MaxValue);
            var text = TruncateToTokens(c.Text!, allowance);
            var block = $"[Source {i + 1}]\nFile: {c.FileName ?? "Unknown"}\nPage: {c.PageNumber?.ToString() ?? "Unknown"}\nChunk index: {c.ChunkIndex?.ToString() ?? "Unknown"}\nContent:\n{text}";
            blocks.Add(block);
            included.Add(c);
            used += _tokens.CountTokens(block);
            if (used >= budget) break;
        }

        return (blocks, included);
    }

    private static string? Excerpt(string? text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var normalized = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length <= maxChars ? normalized : normalized[..maxChars] + "…";
    }

    private string TruncateToTokens(string text, int maxTokens)
    {
        if (_tokens.CountTokens(text) <= maxTokens) return text;

        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo + 1) / 2;
            if (_tokens.CountTokens(text[..mid]) <= maxTokens) lo = mid;
            else hi = mid - 1;
        }
        return text[..lo] + "…";
    }
}
