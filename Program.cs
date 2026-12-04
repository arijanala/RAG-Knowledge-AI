using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using RAG.Knowledge.AI.Application;
using RAG.Knowledge.AI.Endpoints;
using RAG.Knowledge.AI.Infrastructure.Background;
using RAG.Knowledge.AI.Infrastructure.Caching;
using RAG.Knowledge.AI.Infrastructure.Chunking;
using RAG.Knowledge.AI.Infrastructure.Documents;
using RAG.Knowledge.AI.Infrastructure.Embeddings;
using RAG.Knowledge.AI.Infrastructure.ExceptionHandling;
using RAG.Knowledge.AI.Infrastructure.HealthChecks;
using RAG.Knowledge.AI.Infrastructure.OpenCode;
using RAG.Knowledge.AI.Infrastructure.Pdf;
using RAG.Knowledge.AI.Infrastructure.Prompts;
using RAG.Knowledge.AI.Infrastructure.Qdrant;
using RAG.Knowledge.AI.Options;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Hybrid;

var builder = WebApplication.CreateBuilder(args);

// JSON
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
});

// Options
void RegisterOptions<T>(string section) where T : class
    => builder.Services.AddOptions<T>().BindConfiguration(section).ValidateDataAnnotations().ValidateOnStart();

RegisterOptions<OpenCodeOptions>(OpenCodeOptions.SectionName);
RegisterOptions<EmbeddingOptions>(EmbeddingOptions.SectionName);
RegisterOptions<QdrantOptions>(QdrantOptions.SectionName);
RegisterOptions<ChunkingOptions>(ChunkingOptions.SectionName);
RegisterOptions<RetrievalOptions>(RetrievalOptions.SectionName);
RegisterOptions<RagOptions>(RagOptions.SectionName);
RegisterOptions<PdfOptions>(PdfOptions.SectionName);
RegisterOptions<DocumentStoreOptions>(DocumentStoreOptions.SectionName);
RegisterOptions<ResilienceOptions>(ResilienceOptions.SectionName);
RegisterOptions<RateLimitingOptions>(RateLimitingOptions.SectionName);

// Problem details
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

var resilience = builder.Configuration.GetSection(ResilienceOptions.SectionName).Get<ResilienceOptions>() ?? new ResilienceOptions();
var openCodeCfg = builder.Configuration.GetSection(OpenCodeOptions.SectionName).Get<OpenCodeOptions>() ?? new OpenCodeOptions();
var embeddingCfg = builder.Configuration.GetSection(EmbeddingOptions.SectionName).Get<EmbeddingOptions>() ?? new EmbeddingOptions();
var qdrantCfg = builder.Configuration.GetSection(QdrantOptions.SectionName).Get<QdrantOptions>() ?? new QdrantOptions();

if (embeddingCfg.VectorSize != qdrantCfg.VectorSize)
    throw new InvalidOperationException(
        $"Embedding.VectorSize ({embeddingCfg.VectorSize}) must match Qdrant.VectorSize ({qdrantCfg.VectorSize}). Reindex into a model-versioned collection after changing either value.");

var embeddingModelDir = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, embeddingCfg.ModelPath));
foreach (var modelFile in new[] { embeddingCfg.ModelFile, embeddingCfg.VocabFile })
{
    var modelFilePath = Path.Combine(embeddingModelDir, modelFile);
    if (!File.Exists(modelFilePath))
        throw new FileNotFoundException(
            $"Embedding model file not found: {modelFilePath}. Restore {embeddingCfg.ModelId} under {embeddingCfg.ModelPath}.",
            modelFilePath);
}

// Qdrant resilient HTTP — one canonical client for the store and health check.
builder.Services.AddHttpClient("Qdrant", c =>
{
    c.BaseAddress = new Uri(qdrantCfg.BaseUrl);
    c.Timeout = Timeout.InfiniteTimeSpan;
    if (!string.IsNullOrWhiteSpace(qdrantCfg.ApiKey)) c.DefaultRequestHeaders.TryAddWithoutValidation("api-key", qdrantCfg.ApiKey);
}).AddStandardResilienceHandler(o =>
{
    o.Retry.MaxRetryAttempts = Math.Max(1, resilience.RetryCount);
    o.Retry.UseJitter = true;
    o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(resilience.TimeoutPerAttemptSeconds);
    o.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(resilience.TotalTimeoutSeconds);
    o.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(Math.Max(resilience.CircuitBreakerSamplingSeconds, resilience.TimeoutPerAttemptSeconds * 2 + 1));
});

// opencode.exe chat (no HTTP LLM server)
builder.Services.AddSingleton<IOpenCodeChatClient, OpenCodeChatClient>();

// Embeddings: local BGE-small-en-v1.5 ONNX model -> Qdrant.
builder.Services.AddSingleton<BgeOnnxEmbeddingGenerator>();
builder.Services.AddSingleton<IEmbeddingGenerator>(sp =>
    new CachedEmbeddingGenerator(
        sp.GetRequiredService<BgeOnnxEmbeddingGenerator>(),
        sp.GetRequiredService<HybridCache>(),
        sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<RetrievalOptions>>()));

builder.Services.AddSingleton<QdrantVectorStore>(sp => new QdrantVectorStore(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("Qdrant"),
    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<QdrantOptions>>(),
    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<RetrievalOptions>>(),
    sp.GetRequiredService<ILogger<QdrantVectorStore>>()));
builder.Services.AddSingleton<IVectorStore>(sp => sp.GetRequiredService<QdrantVectorStore>());

// Caching
builder.Services.AddMemoryCache();
builder.Services.AddHybridCache();

// Domain services
builder.Services.AddSingleton<PdfPigTextExtractor>();
builder.Services.AddSingleton<IPdfTextExtractor, OcrFallbackTextExtractor>();
builder.Services.AddSingleton<IPdfValidator, PdfValidator>();
builder.Services.AddSingleton<IDocumentFileValidator, DocumentFileValidator>();
builder.Services.AddSingleton<IDocumentTextExtractor, DocumentTextExtractor>();
builder.Services.AddSingleton<IDocumentBlobStore, LocalDocumentBlobStore>();
builder.Services.AddSingleton<ITokenCounter, ApproxTokenCounter>();
builder.Services.AddSingleton<ITextChunker, TokenTextChunker>();
builder.Services.AddSingleton<IPromptTemplate, RagPromptTemplate>();
builder.Services.AddScoped<IChatService, ChatService>();
builder.Services.AddScoped<IDocumentIngestionService, DocumentIngestionService>();
builder.Services.AddScoped<ISemanticSearchService, SemanticSearchService>();
builder.Services.AddScoped<IRagService, RagService>();

// Background
builder.Services.AddSingleton<IIndexingJobQueue, IndexingJobQueue>();
builder.Services.AddHostedService<IndexingBackgroundService>();
builder.Services.AddHostedService<ModelWarmupService>();

// Health
builder.Services.AddHealthChecks()
    .AddCheck<OpenCodeHealthCheck>("opencode", tags: new[] { "ready" })
    .AddCheck<QdrantHealthCheck>("qdrant", tags: new[] { "ready" });

// Blazor
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
var apiBaseUrl = builder.Configuration["App:ApiBaseUrl"] ?? builder.Configuration.GetSection("App")["ApiBaseUrl"] ?? "http://localhost:5085";
builder.Services.AddHttpClient<RAG.Knowledge.AI.Infrastructure.Api.ApiClient>(c => c.BaseAddress = new Uri(apiBaseUrl))
    .AddStandardResilienceHandler(o =>
    {
        o.Retry.MaxRetryAttempts = 1; // Polly requires >=1
        o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(60);
        o.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(120);
        o.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(240);
    });

// OpenAPI
builder.Services.AddOpenApi();

// Rate limiting: partition by client so one caller cannot exhaust everyone's quota.
var rl = builder.Configuration.GetSection(RateLimitingOptions.SectionName).Get<RateLimitingOptions>() ?? new RateLimitingOptions();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = (context, _) =>
    {
        context.HttpContext.Response.Headers.RetryAfter = rl.WindowSeconds.ToString();
        return ValueTask.CompletedTask;
    };
    o.AddPolicy<string>("fixed", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = rl.PermitLimit,
                Window = TimeSpan.FromSeconds(rl.WindowSeconds),
                QueueLimit = rl.QueueLimit,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                AutoReplenishment = true
            }));
});

// CORS: explicit allowlist only. Same-origin Blazor UI needs no CORS at all.
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? Array.Empty<string>();
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    if (allowedOrigins.Length > 0)
        p.WithOrigins(allowedOrigins).AllowAnyMethod().AllowAnyHeader();
}));

// Upload limits
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = 32L * 1024 * 1024; o.ValueLengthLimit = int.MaxValue; o.MultipartHeadersLengthLimit = 16 * 1024;
});
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 32L * 1024 * 1024);

var app = builder.Build();

if (!app.Environment.IsDevelopment()) app.UseHsts();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.UseStaticFiles();
app.UseRateLimiter();

app.MapHealthEndpoints();
app.MapGroup("/api/v1").MapChatEndpoints().MapDocumentEndpoints().RequireRateLimiting("fixed");

if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.UseAntiforgery();
app.MapRazorComponents<RAG.Knowledge.AI.Components.App>().AddInteractiveServerRenderMode();

app.Run();
