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
            await proc.WaitForExitAsync(cts.Token);
            var output = await proc.StandardOutput.ReadToEndAsync(cts.Token);

            return proc.ExitCode == 0
                ? HealthCheckResult.Healthy($"opencode.exe reachable ({output.Trim()}).")
                : HealthCheckResult.Unhealthy($"opencode.exe --version exit {proc.ExitCode}.");
        }
        catch (Exception ex) { return HealthCheckResult.Unhealthy("opencode.exe unreachable.", ex); }
    }
}
