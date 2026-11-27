namespace RAG.Knowledge.AI.Infrastructure.OpenCode;

public sealed record ChatMessage(string Role, string Content);

public sealed record ChatOptions(
    int? NumPredict = null,
    int? NumCtx = null,
    double? Temperature = null,
    string[]? Stop = null);

public interface IOpenCodeChatClient
{
    Task<ChatResult> ChatAsync(
        string model,
        IReadOnlyList<ChatMessage> messages,
        ChatOptions? options,
        bool think,
        CancellationToken cancellationToken);
}

public sealed record ChatResult(
    string RawContent,
    string? Thinking,
    string Answer,
    bool Truncated,
    string? DoneReason,
    int PromptTokens,
    int GeneratedTokens,
    long LoadDurationNs,
    long PromptEvalDurationNs,
    long EvalDurationNs);

public sealed class OpenCodeCliException : Exception
{
    public int Status { get; }
    public OpenCodeCliException(string message, int status = 502) : base(message) => Status = status;
}
