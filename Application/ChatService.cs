using System.Diagnostics;
using RAG.Knowledge.AI.Contracts;
using RAG.Knowledge.AI.Infrastructure.Chunking;
using RAG.Knowledge.AI.Infrastructure.OpenCode;
using RAG.Knowledge.AI.Options;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Application;

public sealed class ChatService : IChatService
{
    private readonly IOpenCodeChatClient _chat;
    private readonly ITokenCounter _tokens;
    private readonly OpenCodeOptions _options;
    private readonly ILogger<ChatService> _log;

    public ChatService(IOpenCodeChatClient chat, ITokenCounter tokens, IOptions<OpenCodeOptions> options, ILogger<ChatService> log)
    {
        _chat = chat;
        _tokens = tokens;
        _options = options.Value;
        _log = log;
    }

    public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();

        if (request.Message.Length > _options.MaxQueryLength)
            throw new ChatGenerationException($"Message exceeds the {_options.MaxQueryLength}-character limit.");

        var messages = new List<ChatMessage>();
        if (!string.IsNullOrWhiteSpace(request.System))
        {
            if (request.System.Length > _options.MaxQueryLength)
                throw new ChatGenerationException($"System prompt exceeds the {_options.MaxQueryLength}-character limit.");
            messages.Add(new ChatMessage("system", request.System));
        }
        messages.Add(new ChatMessage("user", request.Message));

        // Client-supplied generation parameters are clamped server-side; callers cannot
        // request unbounded work even though the CLI does not apply these flags today.
        var opts = new ChatOptions(
            NumPredict: request.NumPredict is > 0 and <= 4096
                ? request.NumPredict.Value
                : _options.NumPredict,
            NumCtx: _options.NumCtx,
            Temperature: request.Temperature is >= 0 and <= 1
                ? request.Temperature.Value
                : _options.Temperature);

        var model = _options.Model;
        string? fallback = !string.IsNullOrWhiteSpace(_options.FallbackModel) && _options.FallbackModel != model
            ? _options.FallbackModel!
            : null;
        bool fallbackTried = false;
        ChatResult? result = null;

        try
        {
            // Standalone chat does not need reasoning tokens; skip --thinking to cut latency.
            result = await _chat.ChatAsync(model, messages, opts, think: false, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (fallback is not null)
        {
            _log.LogWarning(ex, "Primary chat model {Model} failed; falling back to {Fallback}.", model, fallback);
            try
            {
                result = await _chat.ChatAsync(fallback!, messages, opts, think: false, cancellationToken);
                model = fallback!;
                fallbackTried = true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception fallbackEx)
            {
                _log.LogError(fallbackEx, "Fallback chat model {Fallback} failed.", fallback);
                throw;
            }
        }

        // Retry once on an empty answer only. A failed retry must not erase a usable result.
        if (result is not null && string.IsNullOrWhiteSpace(result.Answer))
        {
            try
            {
                var retry = await _chat.ChatAsync(model, messages, opts, think: false, cancellationToken);
                if (!string.IsNullOrWhiteSpace(retry.Answer)) result = retry;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Retry for {Model} failed; keeping the primary response.", model);
            }
        }

        if (result is not null && string.IsNullOrWhiteSpace(result.Answer) && fallback is not null && !fallbackTried)
        {
            _log.LogWarning("Primary chat model returned no answer; trying fallback {Fallback}.", fallback);
            try
            {
                result = await _chat.ChatAsync(fallback!, messages, opts, think: false, cancellationToken);
                model = fallback!;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Fallback chat model {Fallback} failed.", fallback);
            }
        }

        if (result is null || string.IsNullOrWhiteSpace(result.Answer))
            throw new ChatGenerationException("Model returned an empty answer after retry.");

        sw.Stop();
        var generated = result.GeneratedTokens > 0
            ? result.GeneratedTokens
            : _tokens.CountTokens(result.Answer);
        var seconds = sw.Elapsed.TotalSeconds;
        var tokPerSec = seconds > 0 ? Math.Round(generated / seconds, 2) : 0;

        return new ChatResponse(
            Answer: result.Answer,
            Model: model,
            Performance: new PerformanceMeta(
                TotalTimeMs: sw.ElapsedMilliseconds,
                EmbeddingTimeMs: 0,
                RetrievalTimeMs: 0,
                GenerationTimeMs: sw.ElapsedMilliseconds,
                PromptTokens: result.PromptTokens,
                GeneratedTokens: generated,
                TokensPerSecond: tokPerSec));
    }
}

public sealed class ChatGenerationException : Exception
{
    public ChatGenerationException(string message) : base(message) { }
}
