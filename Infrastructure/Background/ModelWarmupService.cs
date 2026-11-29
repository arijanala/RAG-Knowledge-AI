using RAG.Knowledge.AI.Infrastructure.OpenCode;
using RAG.Knowledge.AI.Options;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Infrastructure.Background;

/// <summary>Warms the local ONNX embedding model and chat CLI so first request isn't cold. Best-effort.</summary>
public sealed class ModelWarmupService : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly OpenCodeOptions _options;
    private readonly ILogger<ModelWarmupService> _log;

    public ModelWarmupService(IServiceProvider sp, IOptions<OpenCodeOptions> options, ILogger<ModelWarmupService> log)
    {
        _sp = sp; _options = options.Value; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Warmup) return;
        try
        {
            using var scope = _sp.CreateScope();
            var embeddings = scope.ServiceProvider.GetRequiredService<IEmbeddingGenerator>();
            var chat = scope.ServiceProvider.GetRequiredService<IOpenCodeChatClient>();

            await embeddings.EmbedAsync("warmup", stoppingToken);

            try
            {
                await chat.ChatAsync(_options.Model,
                    new[] { new ChatMessage("user", "hi /no_think") },
                    new ChatOptions(NumPredict: 1, NumCtx: _options.NumCtx, Temperature: _options.Temperature),
                    think: _options.Think, stoppingToken);
            }
            catch (Exception ex) { _log.LogWarning(ex, "Chat warmup failed."); }

            _log.LogInformation("Model warmup complete.");
        }
        catch (Exception ex) { _log.LogWarning(ex, "Model warmup failed (will retry on first request)."); }
    }
}
