using RAG.Knowledge.AI.Contracts;

namespace RAG.Knowledge.AI.Application;

public interface IRagService
{
    Task<AskResponse> AskAsync(DocumentAskRequest request, CancellationToken cancellationToken);
}
