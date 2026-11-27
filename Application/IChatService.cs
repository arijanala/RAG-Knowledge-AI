using RAG.Knowledge.AI.Contracts;

namespace RAG.Knowledge.AI.Application;

public interface IChatService
{
    Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken cancellationToken);
}
