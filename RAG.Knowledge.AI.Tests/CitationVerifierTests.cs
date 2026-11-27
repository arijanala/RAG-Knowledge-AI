using RAG.Knowledge.AI.Infrastructure.OpenCode;
using Xunit;

namespace RAG.Knowledge.AI.Tests;

public class CitationVerifierTests
{
    [Fact] public void Keeps_valid_drops_hallucinated()
    {
        var (cleaned, cited) = CitationVerifier.Verify("Claim [Source 1, p. 1] and fake [Source 9].", availableSources: 3);
        Assert.Contains("[Source 1, p. 1]", cleaned);
        Assert.DoesNotContain("[Source 9]", cleaned);
        Assert.Contains(1, cited);
        Assert.DoesNotContain(9, cited);
    }
}
