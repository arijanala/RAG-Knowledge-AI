namespace RAG.Knowledge.AI.Contracts;

public sealed record ChatRequest(string Message, string? System = null, int? NumPredict = null, double? Temperature = null);

public sealed record DocumentSearchRequest(
    string Query,
    int? Limit = null,
    double? ScoreThreshold = null,
    string? DocumentId = null,
    string? TenantId = null,
    string? FileName = null,
    bool IncludeText = true);

public sealed record DocumentAskRequest(
    string Query,
    int? Limit = null,
    double? ScoreThreshold = null,
    string? DocumentId = null,
    string? TenantId = null,
    string? FileName = null,
    List<ConversationTurn>? History = null);

public sealed record ConversationTurn(string Question, string Answer);
