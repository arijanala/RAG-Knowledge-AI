using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RAG.Knowledge.AI.Infrastructure.Embeddings;
using RAG.Knowledge.AI.Options;

namespace RAG.Knowledge.AI.Tests;

public class EmbeddingTests
{
    [Fact]
    public async Task BgeOnnxEmbeddingGenerator_ProducesL2NormalizedVectors()
    {
        var environment = new TestHostEnvironment { ContentRootPath = AppContext.BaseDirectory };

        using var generator = new BgeOnnxEmbeddingGenerator(
            Microsoft.Extensions.Options.Options.Create(new EmbeddingOptions()),
            environment,
            NullLogger<BgeOnnxEmbeddingGenerator>.Instance);

        var vectors = await generator.EmbedBatchAsync(
            new[] { "Docker deployment uses Kestrel.", "The quick brown fox jumps over the lazy dog." },
            CancellationToken.None);

        Assert.Equal(2, vectors.Count);
        Assert.Equal(384, generator.VectorSize);
        Assert.Equal("BAAI/bge-small-en-v1.5", generator.ModelId);

        foreach (var vector in vectors)
        {
            Assert.Equal(384, vector.Length);
            var norm = Math.Sqrt(vector.Sum(v => v * v));
            Assert.InRange(norm, 0.99, 1.01);
        }
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string ApplicationName { get; set; } = "Tests";
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
