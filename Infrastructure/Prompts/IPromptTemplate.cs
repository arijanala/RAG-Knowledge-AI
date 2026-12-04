using RAG.Knowledge.AI.Contracts;

namespace RAG.Knowledge.AI.Infrastructure.Prompts;

public interface IPromptTemplate
{
    string SystemPrompt { get; }
    string BuildUserPrompt(string query, IReadOnlyList<string> evidenceBlocks, IReadOnlyList<ConversationTurn>? history = null);
}
