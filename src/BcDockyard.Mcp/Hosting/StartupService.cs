using BcDockyard.Mcp.PowerShell;
using BcDockyard.Mcp.Security;
using Microsoft.Extensions.Hosting;

namespace BcDockyard.Mcp.Hosting;

/// <summary>
/// Startup self-check (plan section 13.5). The PowerShell host check imports BcContainerHelper, which can take many seconds,
/// so it runs in the background: the server answers <c>initialize</c> at once (MCP clients have start-up timeouts) and the
/// first tool call waits for the result. Diagnostics go to stderr; an unusable setup becomes an actionable tool error.
/// </summary>
public sealed class StartupService : IHostedService
{
    private readonly PowerShellHostSource _hosts;
    private readonly AuditLog _audit;
    private readonly Jobs.JobManager _jobs;

    public StartupService(PowerShellHostSource hosts, AuditLog audit, Jobs.JobManager jobs)
    {
        _hosts = hosts;
        _audit = audit;
        _jobs = jobs;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _hosts.Start();
        try
        {
            _audit.Cleanup();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Retention is best effort; writing an entry reports real audit problems.
        }

        return Task.CompletedTask;
    }

    /// <summary>Running jobs are cancelled and their child processes killed before the host exits (plan section 13).</summary>
    public Task StopAsync(CancellationToken cancellationToken) => _jobs.CancelAllAndWaitAsync(TimeSpan.FromSeconds(10));
}
