using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RAG.Knowledge.AI.Options;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Infrastructure.OpenCode;

/// <summary>
/// Chat via local `opencode.exe` CLI. Spawns `opencode run --format json ...`,
/// writes prompt to stdin, reads JSONL stdout, extracts {"type":"text","part":{"type":"text","text":...}},
/// kills on timeout / output cap, maps errors.
/// </summary>
public sealed class OpenCodeChatClient : IOpenCodeChatClient
{
    private const int MaxOutputChars = 200_000;
    private static readonly Regex AnsiRegex = new(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.Compiled);

    private readonly OpenCodeOptions _options;

    public OpenCodeChatClient(IOptions<OpenCodeOptions> options) => _options = options.Value;

    public async Task<ChatResult> ChatAsync(
        string model,
        IReadOnlyList<ChatMessage> messages,
        ChatOptions? options,
        bool think,
        CancellationToken cancellationToken)
    {
        var prompt = BuildPrompt(messages);
        var exe = ResolveOpenCodeCliPath(_options.CliPath);
        var directory = !string.IsNullOrWhiteSpace(_options.WorkingDirectory)
            ? _options.WorkingDirectory
            : Path.Combine(Path.GetTempPath(), "opencode-" + Guid.NewGuid().ToString("N"));
        var ownsTemp = string.IsNullOrWhiteSpace(_options.WorkingDirectory);
        Directory.CreateDirectory(directory);

        try
        {
            var (stdout, stderr, exitCode) = await RunProcessAsync(
                exe, directory, prompt, model, _options, think, cancellationToken);

            if (exitCode != 0)
            {
                var detected = DetectOpenCodeCliError(stderr);
                throw new OpenCodeCliException(detected?.Message ?? $"opencode.exe failed: {Summarize(stderr)}", detected?.Status ?? 502);
            }

            var answer = ParseOpenCodeJsonOutput(stdout);
            if (string.IsNullOrWhiteSpace(answer))
                throw new OpenCodeCliException("opencode.exe returned no usable text.", 502);

            answer = ReasoningStripper.Strip(answer);

            return new ChatResult(
                RawContent: stdout,
                Thinking: null,
                Answer: answer,
                Truncated: false,
                DoneReason: "stop",
                PromptTokens: 0,
                GeneratedTokens: 0,
                LoadDurationNs: 0,
                PromptEvalDurationNs: 0,
                EvalDurationNs: 0);
        }
        finally
        {
            if (ownsTemp) { try { Directory.Delete(directory, recursive: true); } catch { /* ignore */ } }
        }
    }

    private static string BuildPrompt(IReadOnlyList<ChatMessage> messages)
    {
        var sb = new StringBuilder();
        foreach (var m in messages)
        {
            sb.Append(m.Role == "system" ? "System: " : m.Role == "user" ? "User: " : "Assistant: ");
            sb.AppendLine(m.Content);
            sb.AppendLine();
        }

        return sb.ToString().Trim();
    }

    private static async Task<(string Stdout, string Stderr, int ExitCode)> RunProcessAsync(
        string exe, string directory, string prompt, string model, OpenCodeOptions options, bool think, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,                       // windowsHide
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        psi.ArgumentList.Add("run");
        psi.ArgumentList.Add("--model"); psi.ArgumentList.Add(model);
        psi.ArgumentList.Add("--format"); psi.ArgumentList.Add(string.IsNullOrWhiteSpace(options.Format) ? "json" : options.Format);
        // `opencode run` reads the message from stdin and uses WorkingDirectory as the project dir.
        // It has no `--pure`/`--dir`; `--pure` and `--dir` make @opencode/cli reject the invocation.
        if (!string.IsNullOrWhiteSpace(options.LogLevel))
        {
            psi.ArgumentList.Add("--log-level"); psi.ArgumentList.Add(options.LogLevel.ToLowerInvariant());
        }

        // Thinking is not disabled; `opencode run --thinking` exposes thinking blocks. JSON parsing still returns final text.
        if (think) psi.ArgumentList.Add("--thinking");

        if (options.NoColor)
        {
            psi.Environment["NO_COLOR"] = "1";
            psi.Environment["CLICOLOR"] = "0";
        }

        using var proc = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var stdoutCapReached = false;

        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            if (stdout.Length < MaxOutputChars) stdout.AppendLine(e.Data);
            else if (!stdoutCapReached) { stdoutCapReached = true; try { proc.Kill(entireProcessTree: true); } catch { } }
        };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null && stderr.Length < MaxOutputChars) stderr.AppendLine(e.Data); };
        proc.Exited += (_, _) => tcs.TrySetResult(proc.ExitCode);
        proc.EnableRaisingEvents = true;

        try { proc.Start(); }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new OpenCodeCliException("opencode.exe not found. Install OpenCode or set OpenCode:CliPath / OPENCODE_CLI_PATH.", 503);
        }

        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        try { await proc.StandardInput.WriteLineAsync(prompt); proc.StandardInput.Close(); }
        catch (IOException) { /* process exited before stdin written */ }

        var timeoutMs = (int)Math.Max(1000, options.Timeout.TotalMilliseconds);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            if (cancellationToken.IsCancellationRequested) throw;
            throw new OpenCodeCliException("opencode.exe timed out.", 504);
        }

        if (stdoutCapReached) throw new OpenCodeCliException("opencode.exe returned too much output.", 502);

        var stderrText = stderr.ToString();
        var detected = DetectOpenCodeCliError(stderrText);
        if (detected != null) throw new OpenCodeCliException(detected.Value.Message, detected.Value.Status);

        return (stdout.ToString(), stderrText, proc.ExitCode);
    }

    /// <summary>Extract concatenated text parts from `opencode run --format json` JSONL events.</summary>
    public static string ParseOpenCodeJsonOutput(string stdout)
    {
        var parts = new List<string>();
        foreach (var raw in stdout.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch { continue; }
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                if (!root.TryGetProperty("type", out var type) || type.GetString() != "text") continue;
                if (!root.TryGetProperty("part", out var part) || part.ValueKind != JsonValueKind.Object) continue;
                if (part.TryGetProperty("type", out var pt) && pt.GetString() != "text") continue;
                if (part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    var s = text.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) parts.Add(s.Trim());
                }
            }
        }
        return string.Join("\n", parts).Trim();
    }

    public static (string Message, int Status)? DetectOpenCodeCliError(string stderr)
    {
        if (Regex.IsMatch(stderr, "free usage limit reached", RegexOptions.IgnoreCase))
            return ("OpenCode free usage limit reached. Wait for reset, subscribe, or configure another provider.", 429);

        var m = Regex.Match(stderr, @"AI_APICallError:\s*([^""\r\n]+)", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var detail = Regex.Replace(m.Groups[1].Value, @"\s+", " ").Trim();
            if (detail.Length > 240) detail = detail[..240];
            return ($"opencode.exe could not call the model: {detail}", 502);
        }

        if (Regex.IsMatch(stderr, "AI_APIAuthError|Unauthorized|\\b401\\b", RegexOptions.IgnoreCase))
            return ("opencode.exe not authenticated. Run `opencode auth login`.", 503);

        return null;
    }

    public static string ResolveOpenCodeCliPath(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath)) return overridePath!;
        var env = Environment.GetEnvironmentVariable("OPENCODE_CLI_PATH");
        if (!string.IsNullOrWhiteSpace(env)) return env;

        // npm global on Windows. The package is `@opencode/cli` (real exe at node_modules\@opencode\cli\bin\opencode.exe);
        // `opencode.exe` itself is not on PATH (npm ships opencode.cmd/opencode.ps1 shims, not a global opencode.exe).
        var appData = Environment.GetEnvironmentVariable("APPDATA");
        if (OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(appData))
        {
            var npmModules = Path.Combine(appData!, "npm", "node_modules");
            string[] candidates =
            {
                Path.Combine(npmModules, "@opencode", "cli", "bin", "opencode.exe"),
                Path.Combine(npmModules, "opencode-ai", "bin", "opencode.exe"),
                Path.Combine(appData!, "npm", "opencode.exe"),
            };
            foreach (var candidate in candidates)
                if (File.Exists(candidate)) return candidate;
        }

        return OperatingSystem.IsWindows() ? "opencode.exe" : "opencode";
    }

    private static string Summarize(string stderr)
        => AnsiRegex.Replace(stderr, "").Replace("\r", " ").Replace("\n", " ").Trim() is { Length: > 300 } s ? s[..300] : AnsiRegex.Replace(stderr, "").Trim();
}
