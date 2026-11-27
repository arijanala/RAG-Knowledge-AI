using RAG.Knowledge.AI.Domain;
using RAG.Knowledge.AI.Options;

namespace RAG.Knowledge.AI.Infrastructure.Chunking;

/// <summary>
/// Chunker. Public API is token-oriented; internally approximates tokens with a character budget
/// (~4 chars/token) so no model-specific tokenizer package is required. Preserves word boundaries
/// and overlap; optionally spans pages. Falls back to the original per-page character chunking.
/// </summary>
public sealed class TokenTextChunker : ITextChunker
{
    private readonly ITokenCounter _tokens;
    public TokenTextChunker(ITokenCounter tokens) => _tokens = tokens;

    public List<DocumentChunk> ChunkPage(string text, int pageNumber, int firstChunkIndex, ChunkingOptions options)
    {
        var chunkSize = CharsForTokens(options.ChunkSizeTokens);
        var overlap = CharsForTokens(options.ChunkOverlapTokens);
        return CreateChunks(text, pageNumber, firstChunkIndex, chunkSize, overlap, options.MinChunkChars);
    }

    public List<DocumentChunk> ChunkDocument(IReadOnlyList<(int PageNumber, string Text)> pages, ChunkingOptions options)
    {
        if (!options.CrossPage || pages.Count == 0)
        {
            // per-page
            var chunks = new List<DocumentChunk>();
            int idx = 0;
            foreach (var (pageNumber, text) in pages)
            {
                var pageChunks = ChunkPage(text, pageNumber, idx, options);
                chunks.AddRange(pageChunks);
                idx += pageChunks.Count;
                if (options.MaxChunks > 0 && chunks.Count >= options.MaxChunks) break;
            }
            return options.MaxChunks > 0 ? chunks.Take(options.MaxChunks).ToList() : chunks;
        }

        // Cross-page: build one stream with recorded page boundaries.
        var sb = new System.Text.StringBuilder();
        var boundaries = new List<(int Offset, int Page)>();
        foreach (var (pageNumber, text) in pages)
        {
            if (sb.Length > 0) sb.Append("\n\n");
            boundaries.Add((sb.Length, pageNumber));
            sb.Append(text);
        }

        var full = sb.ToString();
        var chunkSize = CharsForTokens(options.ChunkSizeTokens);
        var overlap = CharsForTokens(options.ChunkOverlapTokens);

        var result = new List<DocumentChunk>();
        int start = 0;
        int chunkIndex = 0;

        while (start < full.Length)
        {
            int end = Math.Min(start + chunkSize, full.Length);

            if (end < full.Length)
            {
                int split = end;
                while (split > start + chunkSize / 2 && !char.IsWhiteSpace(full[split - 1]))
                    split--;
                if (split > start + chunkSize / 2) end = split;
            }

            var chunkText = full[start..end].Trim();
            if (chunkText.Length >= Math.Max(1, options.MinChunkChars))
            {
                var pageNumber = PageForOffset(boundaries, start);
                result.Add(new DocumentChunk(chunkIndex++, pageNumber, chunkText));
                if (options.MaxChunks > 0 && result.Count >= options.MaxChunks) break;
            }

            if (end >= full.Length) break;
            start = Math.Max(end - overlap, start + 1);
            while (start < end && !char.IsWhiteSpace(full[start])) start++;
            while (start < end && char.IsWhiteSpace(full[start])) start++;
        }

        return result;
    }

    private static int PageForOffset(List<(int Offset, int Page)> boundaries, int offset)
    {
        int page = boundaries.Count > 0 ? boundaries[0].Page : 1;
        foreach (var b in boundaries)
        {
            if (b.Offset <= offset) page = b.Page;
            else break;
        }
        return page;
    }

    private static int CharsForTokens(int tokens) => Math.Max(1, tokens * 4);

    private static List<DocumentChunk> CreateChunks(
        string text, int pageNumber, int firstChunkIndex, int chunkSize, int overlap, int minChunkChars)
    {
        var chunks = new List<DocumentChunk>();
        int start = 0;
        int chunkIndex = firstChunkIndex;
        overlap = Math.Clamp(overlap, 0, chunkSize - 1);

        while (start < text.Length)
        {
            int end = Math.Min(start + chunkSize, text.Length);

            if (end < text.Length)
            {
                int split = end;
                while (split > start + chunkSize / 2 && !char.IsWhiteSpace(text[split - 1]))
                    split--;
                if (split > start + chunkSize / 2) end = split;
            }

            var chunkText = text[start..end].Trim();
            if (chunkText.Length >= Math.Max(1, minChunkChars))
                chunks.Add(new DocumentChunk(chunkIndex++, pageNumber, chunkText));

            if (end >= text.Length) break;

            start = Math.Max(end - overlap, start + 1);
            while (start < end && !char.IsWhiteSpace(text[start])) start++;
            while (start < end && char.IsWhiteSpace(text[start])) start++;
        }

        return chunks;
    }
}
