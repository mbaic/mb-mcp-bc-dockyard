using BcDockyard.Mcp.PowerShell;
using BcDockyard.Mcp.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BcDockyard.Mcp.Hosting;

/// <summary>
/// Startup self-check (docs/requirements.md section 5.5). The PowerShell host check imports BcContainerHelper, which can take many seconds,
/// so it runs in the background: the server answers <c>initialize</c> at once (MCP clients have start-up timeouts) and the
/// first tool call waits for the result. Diagnostics go to stderr; an unusable setup becomes an actionable tool error.
/// </summary>
public sealed class StartupService : IHostedService
{
    private readonly PowerShellHostSource _hosts;
    private readonly AuditLog _audit;
    private readonly Jobs.JobManager _jobs;
    private readonly Options.ServerOptions _options;
    private readonly Microsoft.Extensions.Logging.ILogger<StartupService> _logger;

    public StartupService(PowerShellHostSource hosts, AuditLog audit, Jobs.JobManager jobs, Options.ServerOptions options, Microsoft.Extensions.Logging.ILogger<StartupService> logger)
    {
        _hosts = hosts;
        _audit = audit;
        _jobs = jobs;
        _options = options;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Diagnostics go to stderr (stdout belongs to the MCP SDK).
        if (_options.DockerPath is null)
        {
            _logger.LogWarning("docker was not found on PATH: the early container check is disabled (set BCDOCKYARD_DOCKER_PATH to docker.exe). The module still verifies every container.");
        }
        else
        {
            _logger.LogInformation("docker resolved to {DockerPath}", _options.DockerPath);
        }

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

    /// <summary>Running jobs are cancelled and their child processes killed before the host exits (docs/requirements.md section 5).</summary>
    public Task StopAsync(CancellationToken cancellationToken) => _jobs.CancelAllAndWaitAsync(TimeSpan.FromSeconds(10));
}
