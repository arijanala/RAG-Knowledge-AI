using System.Text;
using System.Text.RegularExpressions;

namespace RAG.Knowledge.AI.Infrastructure.OpenCode;

/// <summary>
/// Local, no-service embedding generator. Deterministic feature-hashed
/// bag-of-words + char n-grams -> L2-normalized `VectorSize` vector.
/// Swap for a real `IEmbeddingGenerator`. Keeps Qdrant.
/// </summary>
public sealed partial class HashingEmbeddingGenerator : IEmbeddingGenerator
{
    [GeneratedRegex(@"\p{L}+|\p{N}+", RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TokenRegex();

    public int VectorSize { get; }

    public HashingEmbeddingGenerator(int vectorSize = 768) => VectorSize = vectorSize;

    public Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken)
        => Task.FromResult(Embed(text));

    public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<float[]>>(texts.Select(Embed).ToList());

    private float[] Embed(string text)
    {
        var v = new float[VectorSize];
        if (string.IsNullOrWhiteSpace(text)) return v;

        var norm = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();

        foreach (Match m in TokenRegex().Matches(norm))
        {
            var token = m.Value;
            Add(v, token, 1.0f);
            // char trigrams for partial matching
            for (int i = 0; i + 3 <= token.Length; i++)
                Add(v, "#" + token.Substring(i, 3), 0.3f);
        }

        // L2 normalize
        double sum = 0;
        for (int i = 0; i < v.Length; i++) sum += v[i] * v[i];
        if (sum > 0)
        {
            float inv = (float)(1.0 / Math.Sqrt(sum));
            for (int i = 0; i < v.Length; i++) v[i] *= inv;
        }
        return v;
    }

    private void Add(float[] v, string feature, float weight)
    {
        uint h = Fnv1a(feature);
        int idx = (int)(h % (uint)VectorSize);
        float sign = ((h >> 31) & 1) == 0 ? 1f : -1f;
        v[idx] += weight * sign;
    }

    private static uint Fnv1a(string s)
    {
        uint h = 2166136261u;
        foreach (char c in s) { h ^= c; h *= 16777619u; }
        return h;
    }
}
