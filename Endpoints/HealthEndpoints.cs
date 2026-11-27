namespace RAG.Knowledge.AI.Endpoints;

public static class HealthEndpoints
{
    public static WebApplication MapHealthEndpoints(this WebApplication app)
    {
        app.MapHealthChecks("/health");
        app.MapHealthChecks("/ready"); // same checks; readiness vs liveness can diverge later

        app.MapOpenApi(); // /openapi/v1.json

        return app;
    }
}
