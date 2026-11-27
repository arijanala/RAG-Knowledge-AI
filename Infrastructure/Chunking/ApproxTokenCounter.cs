using System.Text.RegularExpressions;

namespace RAG.Knowledge.AI.Infrastructure.Chunking;

/// <summary>
/// Offline approximation of token counting (no model-specific tokenizer package required).
/// ~1 token per 4 chars, plus per-word and punctuation heuristics. Good enough for budgeting; swap for
/// Microsoft.ML.Tokenizers / Tiktoken when exactness matters.
/// </summary>
public sealed partial class ApproxTokenCounter : ITokenCounter
{
    [GeneratedRegex(@"\p{L}+|\p{N}+|[^\s\p{L}\p{N}]", RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TokenRegex();

    public int CountTokens(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var pieces = TokenRegex().Matches(text).Count;
        var byChars = (int)Math.Ceiling(text.Length / 4.0);
        // blend word/punct pieces with char heuristic
        return Math.Max(pieces, (int)Math.Round((pieces + byChars) / 2.0));
    }
}
