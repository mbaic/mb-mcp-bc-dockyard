using BcDockyard.Mcp.PowerShell;

namespace BcDockyard.Mcp.Tools;

/// <summary>
/// Cheap "do these containers still exist" check (docs/requirements.md section 4) that does not start PowerShell. Returns null when the
/// answer is unknown (docker missing, daemon down); the caller then skips the early check, because the module's
/// Assert-BcDockyardContainer inside the runner call is the authoritative check.
/// </summary>
public interface IContainerLister
{
    Task<IReadOnlyList<string>?> ListNamesAsync(CancellationToken cancellationToken);
}

/// <summary>Finds docker on PATH as a full path (start-up only).</summary>
public static class DockerLocator
{
    public static string? FindOnPath(string? pathVariable)
    {
        var exeName = OperatingSystem.IsWindows() ? "docker.exe" : "docker";
        foreach (var directory in (pathVariable ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var trimmed = directory.Trim().Trim('"');
                if (!Path.IsPathFullyQualified(trimmed))
                {
                    continue;
                }

                var candidate = Path.GetFullPath(Path.Combine(trimmed, exeName));
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Malformed PATH entry.
            }
        }

        return null;
    }
}

/// <summary>
/// <c>docker ps -a --filter label=nav --format {{.Names}}</c> (the same label BcContainerHelper's Get-BcContainers uses),
/// started with ArgumentList and no shell. One short process, no PowerShell.
/// </summary>
public sealed class DockerContainerLister : IContainerLister
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly IProcessLauncher _launcher;
    private readonly string? _docker;

    public DockerContainerLister(IProcessLauncher launcher, BcDockyard.Mcp.Options.ServerOptions options)
    {
        _launcher = launcher;
        _docker = options.DockerPath;
    }

    public async Task<IReadOnlyList<string>?> ListNamesAsync(CancellationToken cancellationToken)
    {
        if (_docker is null)
        {
            return null;
        }

        var output = await _launcher.RunAsync(
            _docker,
            new[] { "ps", "-a", "--filter", "label=nav", "--format", "{{.Names}}" },
            Timeout,
            cancellationToken).ConfigureAwait(false);
        if (output.ExitCode != 0 || output.TimedOut)
        {
            return null;
        }

        return output.StdOut
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToList();
    }
}
