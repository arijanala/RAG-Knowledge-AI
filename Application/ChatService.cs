using System.Diagnostics;
using RAG.Knowledge.AI.Contracts;
using RAG.Knowledge.AI.Infrastructure.OpenCode;
using RAG.Knowledge.AI.Options;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Application;

public sealed class ChatService : IChatService
{
    private readonly IOpenCodeChatClient _chat;
    private readonly OpenCodeOptions _options;
    private readonly ILogger<ChatService> _log;

    public ChatService(IOpenCodeChatClient chat, IOptions<OpenCodeOptions> options, ILogger<ChatService> log)
    {
        _chat = chat;
        _options = options.Value;
        _log = log;
    }

    public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();

        var messages = new List<ChatMessage>();
        if (!string.IsNullOrWhiteSpace(request.System))
            messages.Add(new ChatMessage("system", request.System));
        messages.Add(new ChatMessage("user", request.Message));

        var opts = new ChatOptions(
            NumPredict: request.NumPredict ?? _options.NumPredict,
            NumCtx: _options.NumCtx,
            Temperature: request.Temperature ?? _options.Temperature);

        var model = _options.Model;
        ChatResult result;
        try
        {
            result = await _chat.ChatAsync(model, messages, opts, think: _options.Think, cancellationToken);
        }
        catch (Exception ex) when (!string.IsNullOrWhiteSpace(_options.FallbackModel) && _options.FallbackModel != model)
        {
            _log.LogWarning(ex, "Primary chat model {Model} failed; falling back to {Fallback}.", model, _options.FallbackModel);
            result = await _chat.ChatAsync(_options.FallbackModel!, messages, opts, think: _options.Think, cancellationToken);
            model = _options.FallbackModel!;
        }

        // Retry once on EMPTY answer only (no num_predict doubling; CPU latency + cap matter). Not on truncation.
        if (string.IsNullOrWhiteSpace(result.Answer))
        {
            var retry = await _chat.ChatAsync(model, messages, opts, think: _options.Think, cancellationToken);
            if (!string.IsNullOrWhiteSpace(retry.Answer)) result = retry;
        }

        var answer = result.Answer;
        if (string.IsNullOrWhiteSpace(answer))
            throw new ChatGenerationException("Model returned an empty answer after retry.");

        sw.Stop();
        var tokPerSec = result.EvalDurationNs > 0
            ? Math.Round(result.GeneratedTokens / (result.EvalDurationNs / 1_000_000_000.0), 2) : 0;

        return new ChatResponse(
            Answer: answer,
            Model: model,
            Performance: new PerformanceMeta(
                TotalTimeMs: sw.ElapsedMilliseconds,
                EmbeddingTimeMs: 0,
                RetrievalTimeMs: 0,
                GenerationTimeMs: result.EvalDurationNs / 1_000_000,
                PromptTokens: result.PromptTokens,
                GeneratedTokens: result.GeneratedTokens,
                TokensPerSecond: tokPerSec));
    }
}

public sealed class ChatGenerationException : Exception
{
    public ChatGenerationException(string message) : base(message) { }
}
