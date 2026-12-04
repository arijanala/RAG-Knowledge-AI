using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

CliOptions options;
try { options = ParseArgs(args); }
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    PrintHelp();
    return 2;
}
if (options.ShowHelp)
{
    PrintHelp();
    return 0;
}

if (options.CasesPath is null)
{
    Console.Error.WriteLine("Missing required --cases file.");
    PrintHelp();
    return 2;
}

EvaluationSuite suite;
try
{
    var json = await File.ReadAllTextAsync(options.CasesPath);
    suite = JsonSerializer.Deserialize<EvaluationSuite>(json, EvalJson.Options)
        ?? throw new JsonException("Cases file is empty.");
}
catch (Exception ex) when (ex is IOException or JsonException)
{
    Console.Error.WriteLine($"Could not read cases file: {ex.Message}");
    return 2;
}

if (suite.Cases is null || suite.Cases.Count == 0)
{
    Console.Error.WriteLine("Cases file must contain at least one case.");
    return 2;
}

if (options.K < 1 || options.TimeoutSeconds <= 0)
{
    Console.Error.WriteLine("K and timeout must be greater than zero.");
    return 2;
}

using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds) };
var endpoint = new Uri(new Uri(options.BaseUrl.TrimEnd('/') + "/"), "api/v1/documents/search");
var demoDocumentIds = new List<string>();
try
{
if (options.SeedDemo)
{
    try { demoDocumentIds = await DemoCorpus.SeedAsync(client, options.BaseUrl); }
    catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or InvalidOperationException)
    {
        Console.Error.WriteLine($"Could not seed demo corpus: {ex.Message}");
        return 2;
    }
}

var caseReports = new List<CaseScore>();

for (var index = 0; index < suite.Cases.Count; index++)
{
    var testCase = suite.Cases[index];
    if (string.IsNullOrWhiteSpace(testCase.Query) || testCase.Relevant.Count == 0 ||
        testCase.Relevant.Any(p => string.IsNullOrWhiteSpace(p.DocumentId) && string.IsNullOrWhiteSpace(p.FileName)))
    {
        Console.Error.WriteLine($"Case {index + 1} needs a query and relevant passages identified by documentId or fileName.");
        return 2;
    }

    SearchResponse response;
    try
    {
        using var httpResponse = await client.PostAsJsonAsync(
            endpoint,
            new SearchRequest(testCase.Query, options.K),
            EvalJson.Options);
        if (!httpResponse.IsSuccessStatusCode)
        {
            var detail = await httpResponse.Content.ReadAsStringAsync();
            Console.Error.WriteLine($"Search failed for case {index + 1}: {(int)httpResponse.StatusCode} {detail}");
            return 2;
        }

        response = await httpResponse.Content.ReadFromJsonAsync<SearchResponse>(EvalJson.Options)
            ?? throw new JsonException("Search API returned an empty response.");
    }
    catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
    {
        Console.Error.WriteLine($"Search failed for case {index + 1} ({testCase.Query}): {ex.Message}");
        return 2;
    }

    var results = response.Results.Take(options.K).ToList();
    var found = testCase.Relevant.Count(expected => results.Any(result => Matches(result, expected)));
    var relevantResults = results.Count(result => testCase.Relevant.Any(expected => Matches(result, expected)));
    var firstRank = results.FindIndex(result => testCase.Relevant.Any(expected => Matches(result, expected))) + 1;
    var score = new CaseScore(
        testCase.Query,
        (double)found / testCase.Relevant.Count,
        (double)relevantResults / options.K,
        firstRank > 0 ? 1.0 / firstRank : 0,
        found > 0,
        firstRank > 0 ? firstRank : null,
        response.ResultCount);
    caseReports.Add(score);

    Console.WriteLine(string.Format(
        CultureInfo.InvariantCulture,
        "{0,2}. Recall@{1}={2:F2}  MRR@{1}={3:F2}  Hit={4}  {5}",
        index + 1, options.K, score.RecallAtK, score.ReciprocalRankAtK, score.Hit.ToString().ToLowerInvariant(), testCase.Query));
}

var count = caseReports.Count;
var report = new EvaluationReport(
    suite.Name,
    options.Label,
    options.BaseUrl.TrimEnd('/'),
    options.K,
    DateTimeOffset.UtcNow,
    count,
    caseReports.Average(c => c.RecallAtK),
    caseReports.Average(c => c.PrecisionAtK),
    caseReports.Average(c => c.ReciprocalRankAtK),
    (double)caseReports.Count(c => c.Hit) / count,
    caseReports);

Console.WriteLine(string.Format(
    CultureInfo.InvariantCulture,
    "\n{0} ({1}): Recall@{2} {3:F3} | MRR@{2} {4:F3} | Hit rate {5:F3}",
    report.Suite, options.Label.Length == 0 ? "unnamed" : options.Label, options.K,
    report.MeanRecallAtK, report.MeanReciprocalRankAtK, report.HitRateAtK));

if (options.OutputPath is not null)
{
    var fullPath = Path.GetFullPath(options.OutputPath);
    Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
    await File.WriteAllTextAsync(fullPath, JsonSerializer.Serialize(report, EvalJson.Options));
    Console.WriteLine($"Report saved to {fullPath}");
}

return 0;
}
finally
{
    if (demoDocumentIds.Count > 0)
        await DemoCorpus.CleanupAsync(client, options.BaseUrl, demoDocumentIds);
}

static bool Matches(SearchHit result, ExpectedPassage expected) =>
    (expected.DocumentId is null || result.DocumentId == expected.DocumentId) &&
    (expected.FileName is null || result.FileName == expected.FileName) &&
    (expected.PageNumber is null || result.PageNumber == expected.PageNumber) &&
    (expected.ChunkIndex is null || result.ChunkIndex == expected.ChunkIndex);

static CliOptions ParseArgs(string[] args)
{
    var options = new CliOptions();
    for (var i = 0; i < args.Length; i++)
    {
        var value = args[i];
        if (value is "--help" or "-h") { options.ShowHelp = true; continue; }
        if (value == "--seed-demo") { options.SeedDemo = true; continue; }
        if (i + 1 >= args.Length) throw new ArgumentException($"Missing value for {value}.");
        var next = args[++i];
        switch (value)
        {
            case "--cases": options.CasesPath = next; break;
            case "--base-url": options.BaseUrl = next; break;
            case "-k": options.K = ParseIntegerOption(value, next); break;
            case "--timeout": options.TimeoutSeconds = ParseIntegerOption(value, next); break;
            case "--label": options.Label = next; break;
            case "--out": options.OutputPath = next; break;
            default: throw new ArgumentException($"Unknown argument: {value}");
        }
    }
    return options;
}

static int ParseIntegerOption(string option, string value)
{
    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        return parsed;
    throw new ArgumentException($"{option} must be a whole number; received '{value}'.");
}

static void PrintHelp() => Console.WriteLine(
    "Usage: dotnet run --project tools/RetrievalEvaluation -- --cases <file> [--seed-demo] [--base-url <url>] [-k <count>] [--timeout <seconds>] [--label <name>] [--out <file>]");

sealed class CliOptions
{
    public bool ShowHelp { get; set; }
    public string? CasesPath { get; set; }
    public string BaseUrl { get; set; } = "http://localhost:5085";
    public int K { get; set; } = 5;
    public int TimeoutSeconds { get; set; } = 120;
    public string Label { get; set; } = "";
    public string? OutputPath { get; set; }
    public bool SeedDemo { get; set; }
}

sealed record EvaluationSuite(string Name, List<EvaluationCase> Cases);
sealed record EvaluationCase(string Query, List<ExpectedPassage> Relevant);
sealed record ExpectedPassage(string? DocumentId = null, string? FileName = null, int? PageNumber = null, int? ChunkIndex = null);
sealed record SearchRequest(string Query, int Limit, bool IncludeText = false);
sealed record SearchResponse(int ResultCount, List<SearchHit> Results);
sealed record SearchHit(string? DocumentId, string? FileName, int? PageNumber, int? ChunkIndex);
sealed record CaseScore(string Query, double RecallAtK, double PrecisionAtK, double ReciprocalRankAtK, bool Hit, int? FirstRelevantRank, int ResultCount);
sealed record EvaluationReport(string Suite, string Label, string BaseUrl, int K, DateTimeOffset EvaluatedAtUtc, int CaseCount, double MeanRecallAtK, double MeanPrecisionAtK, double MeanReciprocalRankAtK, double HitRateAtK, List<CaseScore> Cases);

static class EvalJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };
}
