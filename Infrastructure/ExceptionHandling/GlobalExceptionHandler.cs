using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using RAG.Knowledge.AI.Infrastructure.OpenCode;

namespace RAG.Knowledge.AI.Infrastructure.ExceptionHandling;

/// <summary>Converts unhandled exceptions to ProblemDetails. Never leaks ex.Message or stack traces.</summary>
public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private readonly ILogger<GlobalExceptionHandler> _log;
    public GlobalExceptionHandler(ILogger<GlobalExceptionHandler> log) => _log = log;

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        int status = exception switch
        {
            Microsoft.AspNetCore.Http.BadHttpRequestException => 400,
            OpenCodeCliException cli => cli.Status,
            OperationCanceledException when cancellationToken.IsCancellationRequested => 499,
            OperationCanceledException => 504,
            Polly.Timeout.TimeoutRejectedException => 504,
            Polly.ExecutionRejectedException => 503,
            HttpRequestException => 503,
            InvalidDataException => 422,
            KeyNotFoundException => 404,
            _ => 500
        };

        var title = status switch
        {
            400 => "Bad request",
            429 => "Too many requests",
            502 => "Bad gateway",
            499 => "Client closed request",
            504 => "Gateway timeout",
            503 => "External service unavailable",
            422 => "Unprocessable content",
            404 => "Not found",
            _ => "Internal server error"
        };

        _log.LogError(exception, "Unhandled exception -> {Status}.", status);

        httpContext.Response.StatusCode = status;
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Type = $"https://httpstatuses.com/{status}",
            Instance = httpContext.Request.Path
        };
        // include trace id; never the raw exception message
        problem.Extensions["traceId"] = httpContext.TraceIdentifier;

        await httpContext.Response.WriteAsJsonAsync(problem, cancellationToken);
        return true;
    }
}
