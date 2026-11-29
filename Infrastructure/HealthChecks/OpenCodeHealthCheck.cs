using System.Diagnostics;
using RAG.Knowledge.AI.Infrastructure.OpenCode;
using RAG.Knowledge.AI.Options;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace RAG.Knowledge.AI.Infrastructure.HealthChecks;

public sealed class OpenCodeHealthCheck : IHealthCheck
{
    private readonly OpenCodeOptions _options;
    public OpenCodeHealthCheck(IOptions<OpenCodeOptions> options) => _options = options.Value;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var exe = OpenCodeChatClient.ResolveOpenCodeCliPath(_options.CliPath);
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--version");

            using var proc = Process.Start(psi);
            if (proc == null) return HealthCheckResult.Unhealthy("opencode.exe not started.");

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));

            // Drain both pipes while the process runs; reading only after exit can deadlock.
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);

            try
            {
                await proc.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return HealthCheckResult.Unhealthy("opencode.exe --version timed out.");
            }

            var output = await stdoutTask;
            var errors = await stderrTask;
            var detail = string.IsNullOrWhiteSpace(output) ? errors.Trim() : output.Trim();

            return proc.ExitCode == 0
                ? HealthCheckResult.Healthy($"opencode.exe reachable ({detail}).")
                : HealthCheckResult.Unhealthy($"opencode.exe --version exit {proc.ExitCode}: {detail}");
        }
        catch (Exception ex) { return HealthCheckResult.Unhealthy("opencode.exe unreachable.", ex); }
    }
}
