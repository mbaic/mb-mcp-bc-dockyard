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

    public StartupService(PowerShellHostSource hosts, AuditLog audit)
    {
        _hosts = hosts;
        _audit = audit;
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

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
