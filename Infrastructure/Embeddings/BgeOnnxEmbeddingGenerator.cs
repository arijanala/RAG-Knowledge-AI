using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;
using RAG.Knowledge.AI.Infrastructure.OpenCode;
using RAG.Knowledge.AI.Options;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Infrastructure.Embeddings;

/// <summary>
/// Local BGE-small-en-v1.5 embeddings via ONNX Runtime. Uses the model's
/// original [CLS] pooling and L2 normalization; no network service is involved.
/// </summary>
public sealed class BgeOnnxEmbeddingGenerator : IEmbeddingGenerator, IDisposable
{
    private readonly EmbeddingOptions _options;
    private readonly InferenceSession _session;
    private readonly BertTokenizer _tokenizer;
    private readonly string _inputIdsName;
    private readonly string _attentionMaskName;
    private readonly string? _tokenTypeIdsName;
    private readonly string _outputName;
    private bool _disposed;

    public BgeOnnxEmbeddingGenerator(
        IOptions<EmbeddingOptions> options,
        IHostEnvironment environment,
        ILogger<BgeOnnxEmbeddingGenerator> logger)
    {
        _options = options.Value;

        var modelDir = Path.GetFullPath(Path.Combine(environment.ContentRootPath, _options.ModelPath));
        var modelPath = Path.Combine(modelDir, _options.ModelFile);
        var vocabPath = Path.Combine(modelDir, _options.VocabFile);

        if (!File.Exists(modelPath))
            throw new FileNotFoundException($"Embedding model not found: {modelPath}. Restore {_options.ModelId} under {_options.ModelPath}.", modelPath);
        if (!File.Exists(vocabPath))
            throw new FileNotFoundException($"Embedding vocabulary not found: {vocabPath}.", vocabPath);

        var sessionOptions = new Microsoft.ML.OnnxRuntime.SessionOptions
        {
            IntraOpNumThreads = _options.IntraOpThreadCount,
            InterOpNumThreads = _options.InterOpThreadCount,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };

        _session = new InferenceSession(modelPath, sessionOptions);
        _tokenizer = BertTokenizer.Create(vocabPath, new BertOptions
        {
            LowerCaseBeforeTokenization = true,
            ApplyBasicTokenization = true,
            IndividuallyTokenizeCjk = true,
            RemoveNonSpacingMarks = false
        });

        _inputIdsName = ResolveInputName("input_ids", 0);
        _attentionMaskName = ResolveInputName("attention_mask", 1);
        _tokenTypeIdsName = FindInputName("token_type_ids", 2);
        _outputName = FindOutputName("last_hidden_state") ?? _session.OutputNames.FirstOrDefault()
            ?? throw new InvalidOperationException("ONNX embedding model has no outputs.");

        logger.LogInformation(
            "Embedding model loaded: {ModelId} ({ModelFile}), vector size {VectorSize}, inputs [{Inputs}], output {Output}, threads {IntraOp}/{InterOp}",
            _options.ModelId, _options.ModelFile, _options.VectorSize,
            string.Join(", ", _session.InputNames), _outputName,
            _options.IntraOpThreadCount == 0 ? "auto" : _options.IntraOpThreadCount,
            _options.InterOpThreadCount);
    }

    public string ModelId => _options.ModelId;

    public int VectorSize => _options.VectorSize;

    public async Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken)
    {
        var vectors = await EmbedBatchAsync(new[] { text }, cancellationToken).ConfigureAwait(false);
        return vectors[0];
    }

    public async Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        if (texts.Count == 0) return Array.Empty<float[]>();

        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        var encoded = new List<IReadOnlyList<int>>(texts.Count);
        foreach (var text in texts)
        {
            encoded.Add(_tokenizer.EncodeToIds(
                string.IsNullOrWhiteSpace(text) ? " " : text,
                _options.MaxTokenCount,
                addSpecialTokens: true,
                out _, out _));
        }

        return await Task.Run(() => Embed(encoded, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private IReadOnlyList<float[]> Embed(IReadOnlyList<IReadOnlyList<int>> encoded, CancellationToken cancellationToken)
    {
        var batch = encoded.Count;
        var sequenceLength = encoded.Max(ids => ids.Count);
        if (sequenceLength > _options.MaxTokenCount)
            throw new InvalidOperationException($"Tokenized length {sequenceLength} exceeds configured maximum {_options.MaxTokenCount}.");

        var inputIds = new DenseTensor<long>(new[] { batch, sequenceLength });
        var attentionMask = new DenseTensor<long>(new[] { batch, sequenceLength });
        var tokenTypeIds = new DenseTensor<long>(new[] { batch, sequenceLength });

        for (var b = 0; b < batch; b++)
        {
            var ids = encoded[b];
            for (var s = 0; s < sequenceLength; s++)
            {
                var id = s < ids.Count ? ids[s] : _tokenizer.PaddingTokenId;
                inputIds[b, s] = id;
                attentionMask[b, s] = s < ids.Count ? 1L : 0L;
                tokenTypeIds[b, s] = 0L;
            }
        }

        var inputs = new List<NamedOnnxValue>(3)
        {
            NamedOnnxValue.CreateFromTensor(_inputIdsName, inputIds),
            NamedOnnxValue.CreateFromTensor(_attentionMaskName, attentionMask)
        };
        if (_tokenTypeIdsName is not null)
            inputs.Add(NamedOnnxValue.CreateFromTensor(_tokenTypeIdsName, tokenTypeIds));

        cancellationToken.ThrowIfCancellationRequested();

        using var outputs = _session.Run(inputs);
        cancellationToken.ThrowIfCancellationRequested();

        var output = outputs.FirstOrDefault(o => o.Name.Equals(_outputName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"ONNX embedding output '{_outputName}' was not produced.");

        var tensor = output.AsTensor<float>();
        var dims = tensor.Dimensions;
        if (dims.Length < 2 || dims[dims.Length - 1] != VectorSize || dims[0] != batch)
            throw new InvalidOperationException(
                $"Unexpected ONNX embedding shape [{string.Join(",", dims.ToArray())}]; expected [{batch}, sequence, {VectorSize}].");

        var vectors = new float[batch][];
        for (var b = 0; b < batch; b++)
        {
            var vector = new float[VectorSize];
            if (dims.Length == 2)
            {
                for (var h = 0; h < VectorSize; h++) vector[h] = tensor[b, h];
            }
            else
            {
                // BGE sentence-transformers pooling uses the [CLS] token at position 0.
                for (var h = 0; h < VectorSize; h++) vector[h] = tensor[b, 0, h];
            }

            L2Normalize(vector);
            vectors[b] = vector;
        }

        return vectors;
    }

    private string ResolveInputName(string canonical, int fallbackIndex)
        => FindInputName(canonical, fallbackIndex)
            ?? throw new InvalidOperationException($"ONNX embedding model is missing input '{canonical}'. Inputs: {string.Join(", ", _session.InputNames)}");

    private string? FindInputName(string canonical, int fallbackIndex)
    {
        var exact = _session.InputNames.FirstOrDefault(n => n.Equals(canonical, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;

        var prefixed = _session.InputNames.FirstOrDefault(n => n.StartsWith(canonical, StringComparison.OrdinalIgnoreCase));
        if (prefixed is not null) return prefixed;

        return _session.InputNames.ElementAtOrDefault(fallbackIndex);
    }

    private string? FindOutputName(string canonical)
        => _session.OutputNames.FirstOrDefault(n => n.Equals(canonical, StringComparison.OrdinalIgnoreCase))
            ?? _session.OutputNames.FirstOrDefault(n => n.StartsWith(canonical, StringComparison.OrdinalIgnoreCase));

    private static void L2Normalize(float[] vector)
    {
        double sum = 0;
        foreach (var value in vector) sum += value * value;
        if (sum <= 0) return;

        var scale = (float)(1.0 / Math.Sqrt(sum));
        for (var i = 0; i < vector.Length; i++) vector[i] *= scale;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(BgeOnnxEmbeddingGenerator));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _session.Dispose();
        _disposed = true;
    }
}
