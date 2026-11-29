using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RAG.Knowledge.AI.Application;
using RAG.Knowledge.AI.Contracts;
using RAG.Knowledge.AI.Domain;
using RAG.Knowledge.AI.Infrastructure.Chunking;
using RAG.Knowledge.AI.Infrastructure.OpenCode;
using RAG.Knowledge.AI.Infrastructure.Prompts;
using RAG.Knowledge.AI.Infrastructure.Qdrant;
using RAG.Knowledge.AI.Options;

namespace RAG.Knowledge.AI.Tests;

public class ProductionHardeningTests
{
    [Fact]
    public async Task AskAsync_DoesNotRetryWhenPrimaryAnswerIsNonEmpty()
    {
        var chat = new FakeChat("Answer [Source 1, p. 1]");
        var service = CreateRagService(chat, chunks: 2);

        var response = await service.AskAsync(new DocumentAskRequest("question"), CancellationToken.None);

        Assert.Equal(AnswerStatus.Answered, response.Status);
        Assert.Equal(1, chat.CallCount);
        Assert.Single(response.Citations!);
    }

    [Fact]
    public async Task AskAsync_ReturnsUsableAnswerFromRetry()
    {
        var chat = new FakeChat("", "Retry [Source 1]");
        var service = CreateRagService(chat, chunks: 1);

        var response = await service.AskAsync(new DocumentAskRequest("question"), CancellationToken.None);

        Assert.Equal(AnswerStatus.Answered, response.Status);
        Assert.Equal(2, chat.CallCount);
    }

    [Fact]
    public async Task AskAsync_DoesNotThrowWhenRetryFails()
    {
        var chat = new FakeChat();
        chat.Results.Enqueue(() => Chat(""));
        chat.Results.Enqueue(() => throw new InvalidOperationException("retry exploded"));
        var service = CreateRagService(chat, chunks: 1);

        var response = await service.AskAsync(new DocumentAskRequest("question"), CancellationToken.None);

        Assert.Equal(AnswerStatus.RetrievalOnly, response.Status);
        Assert.Equal(2, chat.CallCount);
    }

    [Fact]
    public async Task AskAsync_WithholdsAnswerCitingAnUnincludedChunk()
    {
        var chat = new FakeChat("[Source 3, p. 1]");
        var service = CreateRagService(chat, chunks: 3, maxContextTokens: 24);

        var response = await service.AskAsync(new DocumentAskRequest("question"), CancellationToken.None);

        Assert.Equal(AnswerStatus.RetrievalOnly, response.Status);
        Assert.Empty(response.Citations!);
        Assert.Contains("no valid citations", response.Answer, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SearchCacheKey_DistinguishesQueryFromFilterValues()
    {
        var colliding = new DocumentSearchRequest("foo", Limit: 3, DocumentId: null);
        var filtered = new DocumentSearchRequest("foo:3:0:bar", Limit: 3);

        var a = SemanticSearchService.BuildCacheKey(colliding, 3, 0, false);
        var b = SemanticSearchService.BuildCacheKey(filtered, 3, 0, false);

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void ScoreThreshold_IsNormalized()
    {
        Assert.Equal(0, SemanticSearchService.NormalizeScoreThreshold(double.NaN));
        Assert.Equal(0, SemanticSearchService.NormalizeScoreThreshold(-2));
        Assert.Equal(1, SemanticSearchService.NormalizeScoreThreshold(4));
        Assert.Equal(0.5, SemanticSearchService.NormalizeScoreThreshold(0.5));
    }

    [Fact]
    public async Task ChatAsync_CancellationDoesNotTriggerFallback()
    {
        using var internalTimeout = new CancellationTokenSource();
        internalTimeout.Cancel();
        var chat = new FakeChat();
        chat.Results.Enqueue(() => throw new OperationCanceledException(internalTimeout.Token));

        var service = new ChatService(
            chat,
            new FakeTokens(),
            Microsoft.Extensions.Options.Options.Create(new OpenCodeOptions { FallbackModel = "fallback/model" }),
            NullLogger<ChatService>.Instance);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => service.ChatAsync(new ChatRequest("hello"), CancellationToken.None));
        Assert.Equal(1, chat.CallCount);
    }

    [Fact]
    public void Options_RejectInvalidConfiguration()
    {
        AssertInvalid(new ChunkingOptions { ChunkSizeTokens = 64, ChunkOverlapTokens = 64 });
        AssertInvalid(new RetrievalOptions { DefaultLimit = 50, MaxLimit = 10 });
        AssertInvalid(new OpenCodeOptions { MaxQueryLength = int.MaxValue });
        AssertInvalid(new QdrantOptions { CollectionName = "bad/name" });

        AssertValid(new ChunkingOptions());
        AssertValid(new RetrievalOptions());
    }

    [Fact]
    public void Prompt_EscapesUntrustedEvidenceAndPlacesRulesLast()
    {
        var template = new RagPromptTemplate(Microsoft.Extensions.Options.Options.Create(new RagOptions()));
        var prompt = template.BuildUserPrompt("<script>alert(1)</script>", new[] { "[Source 1]\n<script>bad</script>" });

        Assert.Contains("&lt;script&gt;", prompt);
        Assert.DoesNotContain("<script>", prompt);
        Assert.True(prompt.IndexOf("Rules", StringComparison.Ordinal) > prompt.IndexOf("</evidence>", StringComparison.Ordinal));
    }

    private static void AssertInvalid(object options)
    {
        var results = new List<ValidationResult>();
        Assert.False(Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true));
    }

    private static void AssertValid(object options)
    {
        var results = new List<ValidationResult>();
        Assert.True(Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true));
    }

    private static RagService CreateRagService(FakeChat chat, int chunks, int maxContextTokens = 4096)
    {
        var hits = Enumerable.Range(1, chunks)
            .Select(i => new RetrievedChunk(null, 0.9 - i * 0.01, "doc", "file.pdf", i, 1, $"chunk {i} text"))
            .ToList();
        return new RagService(
            new FakeEmbeddings(),
            chat,
            new FakeStore(hits),
            new RagPromptTemplate(Microsoft.Extensions.Options.Options.Create(new RagOptions())),
            new FakeTokens(),
            Microsoft.Extensions.Options.Options.Create(new RetrievalOptions { MaxContextTokens = maxContextTokens }),
            Microsoft.Extensions.Options.Options.Create(new OpenCodeOptions()),
            Microsoft.Extensions.Options.Options.Create(new RagOptions()),
            NullLogger<RagService>.Instance);
    }

    private static ChatResult Chat(string answer) => new("", null, answer, false, "stop", 0, 0, 0, 0, 0);

    private sealed class FakeChat : IOpenCodeChatClient
    {
        public Queue<Func<ChatResult>> Results { get; } = new();
        public int CallCount { get; private set; }

        public FakeChat(params string[] answers)
        {
            foreach (var answer in answers) Results.Enqueue(() => Chat(answer));
        }

        public Task<ChatResult> ChatAsync(string model, IReadOnlyList<ChatMessage> messages, ChatOptions? options, bool think, CancellationToken cancellationToken)
        {
            CallCount++;
            cancellationToken.ThrowIfCancellationRequested();
            if (Results.Count == 0) return Task.FromResult(Chat("fallback answer"));
            return Task.FromResult(Results.Dequeue()());
        }
    }

    private sealed class FakeEmbeddings : IEmbeddingGenerator
    {
        public int VectorSize => 8;
        public Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken) => Task.FromResult(new float[8]);
        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new float[8]).ToList());
    }

    private sealed class FakeStore : IVectorStore
    {
        private readonly List<RetrievedChunk> _hits;
        public FakeStore(List<RetrievedChunk> hits) => _hits = hits;
        public Task EnsureCollectionAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task UpsertAsync(IReadOnlyList<StoredPoint> points, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<List<RetrievedChunk>> SearchAsync(VectorQuery query, CancellationToken cancellationToken) => Task.FromResult(_hits);
        public Task<long> DeleteDocumentAsync(string documentId, string? tenantId, CancellationToken cancellationToken) => Task.FromResult(0L);
        public Task<List<DocumentInfo>> ListDocumentsAsync(string? tenantId, CancellationToken cancellationToken) => Task.FromResult(new List<DocumentInfo>());
        public Task<DocumentInfo?> GetDocumentAsync(string documentId, string? tenantId, CancellationToken cancellationToken) => Task.FromResult<DocumentInfo?>(null);
    }

    private sealed class FakeTokens : ITokenCounter
    {
        public int CountTokens(string text) => Math.Max(1, text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
    }
}
