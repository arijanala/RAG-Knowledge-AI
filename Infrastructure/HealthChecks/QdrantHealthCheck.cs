using RAG.Knowledge.AI.Options;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Infrastructure.HealthChecks;

public sealed class QdrantHealthCheck : IHealthCheck
{
    private readonly IHttpClientFactory _factory;
    private readonly QdrantOptions _options;
    public QdrantHealthCheck(IHttpClientFactory factory, IOptions<QdrantOptions> options) { _factory = factory; _options = options.Value; }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var client = _factory.CreateClient("Qdrant");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            var resp = await client.GetAsync("/readyz", cts.Token);
            if (!resp.IsSuccessStatusCode)
                resp = await client.GetAsync("/", cts.Token);
            return resp.IsSuccessStatusCode
                ? HealthCheckResult.Healthy("Qdrant reachable.")
                : HealthCheckResult.Unhealthy($"Qdrant -> {(int)resp.StatusCode}.");
        }
        catch (Exception ex) { return HealthCheckResult.Unhealthy("Qdrant unreachable.", ex); }
    }
}
