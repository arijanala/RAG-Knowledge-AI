namespace RAG.Knowledge.AI.Infrastructure.Chunking;

public interface ITokenCounter
{
    int CountTokens(string text);
}
