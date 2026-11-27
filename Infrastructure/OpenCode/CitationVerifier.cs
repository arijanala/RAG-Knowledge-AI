using System.Text.RegularExpressions;

namespace RAG.Knowledge.AI.Infrastructure.OpenCode;

/// <summary>Verifies inline [Source N, ...] citations reference real provided sources; drops hallucinated ones.</summary>
public static partial class CitationVerifier
{
    [GeneratedRegex(@"\[Source\s+(\d+)(?:\s*,[^\]]*)?\]", RegexOptions.IgnoreCase | RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SourceCitationRegex();

    public static (string CleanedAnswer, HashSet<int> CitedSources) Verify(string answer, int availableSources)
    {
        var cited = new HashSet<int>();
        var cleaned = SourceCitationRegex().Replace(answer, match =>
        {
            if (int.TryParse(match.Groups[1].Value, out var n) && n >= 1 && n <= availableSources)
            {
                cited.Add(n);
                return match.Value;
            }
            return ""; // drop hallucinated source number
        });
        return (cleaned.Trim(), cited);
    }
}
