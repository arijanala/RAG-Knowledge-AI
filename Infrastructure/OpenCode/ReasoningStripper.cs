using System.Text.RegularExpressions;

namespace RAG.Knowledge.AI.Infrastructure.OpenCode;

/// <summary>
/// Removes chain-of-thought that "thinking" models may emit in `content`, plus common meta
/// preambles and trailing analysis sections. Defensive: never trust
/// model formatting. Handles <think>...</think>, orphan </think>, orphan <think>, unclosed <think>,
/// FINAL markers, and untagged "Okay, I need to…"/"Direct evidence:"/"I'll extract…" style reasoning.
/// </summary>
public static partial class ReasoningStripper
{
    [GeneratedRegex(@"<think\b[^>]*>.*?</think\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ThinkBlockRegex();

    [GeneratedRegex(@"<think\b[^>]*>.*$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UnclosedThinkRegex();

    [GeneratedRegex(@"</think\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OrphanCloseThinkRegex();

    [GeneratedRegex(@"<think\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OrphanOpenThinkRegex();

    // Untagged meta preambles at the start.
    [GeneratedRegex(@"^\s*(?:okay|alright|let me|first|sure|hmm|well|i need to|i'll|i will|i should|the user|to answer|now i|here'?s my|my reasoning|based on the provided)\b[\s\S]*?(?=\n\s*\n|\n\s*[-*]|\n\s*[A-Z]|\Z)", RegexOptions.IgnoreCase | RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MetaPreambleRegex();

    // Trailing analysis sections that aren't the final answer.
    [GeneratedRegex(@"\n\s*(?:direct evidence|related evidence|evidence|analysis|reasoning|note|summary|conclusion|in summary|to summarize|let me summarize)\s*:[\s\S]*$", RegexOptions.IgnoreCase | RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TrailingAnalysisRegex();

    private static readonly string[] FinalMarkers =
    {
        "Final Answer:", "Final answer:", "FINAL ANSWER:", "Answer:", "answer:",
        "Final response:", "Final:", "Final Answer", "Concise answer:", "</think>"
    };

    public static string Strip(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";

        var original = s.Trim();

        // 1. Tagged thinking.
        s = ThinkBlockRegex().Replace(s, "");
        s = UnclosedThinkRegex().Replace(s, "");

        // 2. Orphan </think>: keep only what follows the last close.
        var closeMatch = OrphanCloseThinkRegex().Match(s);
        if (closeMatch.Success)
            s = s[(closeMatch.Index + closeMatch.Length)..].Trim();

        // 3. Orphan <think> without close.
        var openIdx = s.IndexOf("<think", StringComparison.OrdinalIgnoreCase);
        if (openIdx >= 0) s = s[..openIdx].Trim();

        s = OrphanOpenThinkRegex().Replace(s, "").Trim();
        s = OrphanCloseThinkRegex().Replace(s, "").Trim();

        // 4. Explicit final-answer marker.
        foreach (var m in FinalMarkers)
        {
            var idx = s.LastIndexOf(m, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var candidate = s[(idx + m.Length)..].Trim();
                if (candidate.Length > 0) { s = candidate; break; }
            }
        }

        // 5. Untagged meta preamble at start.
        s = MetaPreambleRegex().Replace(s, "").Trim();

        // 6. Trailing analysis sections.
        s = TrailingAnalysisRegex().Replace(s, "").Trim();

        s = s.Trim();
        // Fall back to original only if we accidentally emptied everything.
        return s.Length == 0 ? original : s;
    }

    public static bool LooksLikeReasoning(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        return s.Contains("<think", StringComparison.OrdinalIgnoreCase)
            || s.Contains("</think", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("Okay,", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("Let me", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("First,", StringComparison.OrdinalIgnoreCase)
            || s.Contains("the user wants", StringComparison.OrdinalIgnoreCase)
            || s.Contains("go through each source", StringComparison.OrdinalIgnoreCase)
            || s.Contains("*Double-checking*", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Direct evidence:", StringComparison.OrdinalIgnoreCase);
    }
}
