using RAG.Knowledge.AI.Contracts;

namespace RAG.Knowledge.AI.Application;

public interface ISemanticSearchService
{
    Task<SearchResponse> SearchAsync(DocumentSearchRequest request, CancellationToken cancellationToken);
}
