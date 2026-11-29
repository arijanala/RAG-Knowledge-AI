using RAG.Knowledge.AI.Application;
using RAG.Knowledge.AI.Contracts;
using RAG.Knowledge.AI.Infrastructure.OpenCode;
using RAG.Knowledge.AI.Options;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Endpoints;

public static class ChatEndpoints
{
    public static RouteGroupBuilder MapChatEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/chat", async (
            ChatRequest request,
            IChatService chat,
            IOptions<OpenCodeOptions> options,
            CancellationToken cancellationToken) =>
        {
            if (request is null || string.IsNullOrWhiteSpace(request.Message))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["message"] = new[] { "Message cannot be empty." } });

            if (request.Message.Length > options.Value.MaxQueryLength)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["message"] = new[] { $"Message too long (max {options.Value.MaxQueryLength})." } });

            try
            {
                var response = await chat.ChatAsync(request, cancellationToken);
                return Results.Ok(response);
            }
            catch (ChatGenerationException)
            {
                return Results.Problem(title: "Answer generation failed", detail: "Model returned an empty answer.", statusCode: 502);
            }
            catch (OpenCodeCliException ex)
            {
                // Status is inferred from sanitized CLI error patterns; raw stderr is never returned.
                return Results.Problem(title: "OpenCode CLI error", statusCode: ex.Status);
            }
            catch (HttpRequestException)
            {
                return Results.Problem(title: "LLM connection error", statusCode: 503);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Results.Problem(title: "LLM request timed out", statusCode: 504);
            }
            catch (Polly.ExecutionRejectedException)
            {
                return Results.Problem(title: "LLM service unavailable", statusCode: 503);
            }
        })
        
        
        .WithSummary("Standalone LLM chat.");

        return group;
    }
}
