using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RAG.Knowledge.AI.Infrastructure.Text;

/// <summary>Cleans PDF-extracted text: removes U+FFFD, control chars, normalizes Unicode, fixes common spacing noise.</summary>
public static partial class PdfSanitizer
{
    // Replacement char + private-use + control + format chars (keep \n, \t, \r).
    [GeneratedRegex(@"[\uFFFD\uFFFE\uFFFF\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F-\u009F\u200B-\u200F\u2028\u2029\uFEFF]+", RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NoiseRegex();

    [GeneratedRegex(@"[ \t]+", RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SpacesRegex();

    [GeneratedRegex(@"\r\n?|\n", RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NewlineRegex();

    [GeneratedRegex(@"\n{3,}", RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BlankLinesRegex();

    [GeneratedRegex(@"^[ \t]*\d{1,4}[ \t]*$", RegexOptions.Multiline | RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PageNumberLineRegex();

    // Separators glued between words by PDF extraction.
    [GeneratedRegex(@"\u00AD|\u2010|\u2011", RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HyphenJoinRegex();

    public static string Clean(string? text, bool sanitizeUnicode = true, bool removePageNumbers = true)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        var s = text;

        if (sanitizeUnicode)
        {
            s = s.Normalize(NormalizationForm.FormKC);
            s = NoiseRegex().Replace(s, "");
            s = HyphenJoinRegex().Replace(s, ""); // soft hyphen / non-breaking hyphen inside words
            s = s.Replace('\u2018', '\'').Replace('\u2019', '\'')
                 .Replace('\u201C', '"').Replace('\u201D', '"')
                 .Replace('\u2013', '-').Replace('\u2014', '-')
                 .Replace('\u00A0', ' ').Replace('\u2022', '-').Replace('\u25CF', '-')
                 .Replace('\u00B7', ' ').Replace('\u2027', ' ').Replace('\u30FB', ' ');
        }

        s = NewlineRegex().Replace(s, "\n");
        s = SpacesRegex().Replace(s, " ");
        s = BlankLinesRegex().Replace(s, "\n\n");

        if (removePageNumbers)
            s = PageNumberLineRegex().Replace(s, "");

        s = BlankLinesRegex().Replace(s, "\n\n");

        return s.Trim();
    }

    /// <summary>Heuristic space repair for PDFs that emit no space glyphs. Conservative; off by default.</summary>
    public static string RepairSpacing(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        // lowerUpper -> lower Upper
        s = Regex.Replace(s, @"(?<=[\p{Ll}\p{Nd}])(?=[\p{Lu}])", " ", RegexOptions.None, TimeSpan.FromSeconds(1));
        // letter,letter with no space after comma handled naturally; digit,letter
        s = Regex.Replace(s, @"(?<=[\p{L}\p{Nd}])(?=[\p{Nd}])", " ", RegexOptions.None, TimeSpan.FromSeconds(1));
        return s;
    }

    public static bool IsWellFormedUnicode(string s)
    {
        try { _ = s.Normalize(); return true; }
        catch (ArgumentException) { return false; }
    }

    public static string SafeNormalize(string s)
    {
        try { return s.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { return s; }
    }

    public static string SanitizeUnicode(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat == UnicodeCategory.OtherNotAssigned ||
                cat == UnicodeCategory.PrivateUse ||
                cat == UnicodeCategory.Surrogate ||
                c == '\uFFFD')
                continue;
            sb.Append(c);
        }
        return sb.ToString();
    }
}
