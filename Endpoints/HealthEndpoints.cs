using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace RAG.Knowledge.AI.Endpoints;

public static class HealthEndpoints
{
    public static WebApplication MapHealthEndpoints(this WebApplication app)
    {
        // Liveness: process-level only. Must not depend on Qdrant or the CLI.
        app.MapGet("/live", () => Results.Ok(new { status = "alive" }));

        app.MapHealthChecks("/health");
        app.MapHealthChecks("/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready")
        });

        return app;
    }
}
