using System.ComponentModel.DataAnnotations;

namespace RAG.Knowledge.AI.Options;

/// <summary>Local ONNX embedding model used for both indexing and queries.</summary>
public sealed class EmbeddingOptions
{
    public const string SectionName = "Embedding";

    [Required, MinLength(1)]
    public string ModelId { get; set; } = "BAAI/bge-small-en-v1.5";

    /// <summary>Directory containing the ONNX model and vocabulary. Relative to the content root.</summary>
    [Required, MinLength(1)]
    public string ModelPath { get; set; } = "Models/bge-small-en-v1.5";

    [Required, MinLength(1)]
    public string ModelFile { get; set; } = "model_int8.onnx";

    [Required, MinLength(1)]
    public string VocabFile { get; set; } = "vocab.txt";

    /// <summary>Must match the Qdrant collection vector size.</summary>
    [Range(1, 8192)]
    public int VectorSize { get; set; } = 384;

    /// <summary>Counts CLS and SEP tokens, so the model maximum of 512 is safe.</summary>
    [Range(3, 512)]
    public int MaxTokenCount { get; set; } = 512;

    [Range(1, 1024)]
    public int BatchSize { get; set; } = 32;

    /// <summary>Maximum number of concurrent ONNX batch calls; 1 avoids CPU oversubscription.</summary>
    [Range(1, 32)]
    public int MaxBatchConcurrency { get; set; } = 2;

    /// <summary>0 lets ONNX Runtime choose; set to match a container CPU limit if needed.</summary>
    [Range(0, 256)]
    public int IntraOpThreadCount { get; set; }

    [Range(1, 256)]
    public int InterOpThreadCount { get; set; } = 1;
}
