using RAG.Knowledge.AI.Infrastructure.Text;
using Xunit;

namespace RAG.Knowledge.AI.Tests;

public class StableGuidTests
{
    [Fact] public void Deterministic() => Assert.Equal(StableGuid.FromName("doc:x:1"), StableGuid.FromName("doc:x:1"));
    [Fact] public void Different_names_differ() => Assert.NotEqual(StableGuid.FromName("a"), StableGuid.FromName("b"));
}
