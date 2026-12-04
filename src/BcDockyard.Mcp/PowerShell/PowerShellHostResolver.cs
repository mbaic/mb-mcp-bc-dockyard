using System.Diagnostics;
using System.Text;
using BcDockyard.Mcp.Options;
using Microsoft.Extensions.Logging;

namespace BcDockyard.Mcp.PowerShell;

/// <summary>Output of a short helper process (version and module checks).</summary>
public sealed record ProcessOutput(int ExitCode, string StdOut, string StdErr, bool TimedOut);

/// <summary>Starts a helper process and captures its output. Faked in tests.</summary>
public interface IProcessLauncher
{
    Task<ProcessOutput> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>Real <see cref="IProcessLauncher"/>: ArgumentList only, no shell, whole tree killed on timeout.</summary>
public sealed class SystemProcessLauncher : IProcessLauncher
{
    public async Task<ProcessOutput> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new ProcessOutput(-1, string.Empty, ex.Message, false);
        }

        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            cancellationToken.ThrowIfCancellationRequested();
            return new ProcessOutput(-1, string.Empty, $"timed out after {timeout.TotalSeconds:0} s", true);
        }

        return new ProcessOutput(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false), false);
    }

    internal static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Already gone.
        }
    }
}

/// <summary>The PowerShell hosts found at startup.</summary>
public sealed record HostResolution(PowerShellHost? Primary, PowerShellHost? Fallback, IReadOnlyList<string> Diagnostics)
{
    /// <summary>All hosts in use, primary first.</summary>
    public IEnumerable<PowerShellHost> All => new[] { Primary, Fallback }.Where(h => h is not null).Select(h => h!);
}

/// <summary>No usable PowerShell host (plan section 7.6, step 4). The message lists what was tried.</summary>
public sealed class PowerShellHostException : Exception
{
    public PowerShellHostException(string message) : base(message)
    {
    }
}

/// <summary>
/// Finds the PowerShell hosts (plan section 7.6): newest stable PowerShell 7 at least 7.6 that loads BcContainerHelper, and
/// Windows PowerShell 5.1 as the fallback. Previews are never used.
/// </summary>
public sealed class PowerShellHostResolver
{
    public static readonly Version MinimumPwsh = new(7, 6);
    public const string BchOkMarker = "BCDOCKYARD-BCH-OK";

    private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ModuleTimeout = TimeSpan.FromSeconds(90);

    private readonly IProcessLauncher _launcher;
    private readonly ILogger? _logger;

    public PowerShellHostResolver(IProcessLauncher launcher, ILogger? logger = null)
    {
        _launcher = launcher;
        _logger = logger;
    }

    /// <summary>Parses "7.6.1" or "7.7.0-preview.3". Returns false for anything else.</summary>
    public static bool TryParseVersion(string? text, out Version version, out bool isPreRelease)
    {
        version = new Version(0, 0);
        isPreRelease = false;
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        var dash = trimmed.IndexOf('-', StringComparison.Ordinal);
        var core = dash >= 0 ? trimmed[..dash] : trimmed;
        isPreRelease = dash >= 0;
        return Version.TryParse(core, out var parsed) && parsed is not null && (version = parsed) is not null;
    }

    /// <summary>pwsh candidates: BCDOCKYARD_PWSH_PATH if set, else <c>pwsh</c> on PATH and %ProgramFiles%\PowerShell\7.</summary>
    public static IReadOnlyList<string> DiscoverPwshCandidates(string? explicitPath, string? pathVariable, string? programFiles)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return new[] { explicitPath };
        }

        var exeName = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        var list = new List<string>();
        foreach (var directory in (pathVariable ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim().Trim('"'), exeName);
                if (File.Exists(candidate))
                {
                    list.Add(candidate);
                }
            }
            catch (ArgumentException)
            {
                // Malformed PATH entry.
            }
        }

        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            var candidate = Path.Combine(programFiles, "PowerShell", "7", exeName);
            if (File.Exists(candidate))
            {
                list.Add(candidate);
            }
        }

        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string? WindowsPowerShellPath()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return string.IsNullOrEmpty(windows) ? null : Path.Combine(windows, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
    }

    public async Task<HostResolution> ResolveAsync(
        PowerShellMode mode,
        IReadOnlyList<string> pwshCandidates,
        string? windowsPowerShellPath,
        CancellationToken cancellationToken)
    {
        var diagnostics = new List<string>();
        var needPwsh = mode != PowerShellMode.Powershell;
        var needWindows = mode != PowerShellMode.Pwsh;

        var pwshTask = needPwsh ? FindPwshAsync(pwshCandidates, diagnostics, cancellationToken) : Task.FromResult<PowerShellHost?>(null);
        var windowsTask = needWindows ? FindWindowsAsync(windowsPowerShellPath, diagnostics, cancellationToken) : Task.FromResult<PowerShellHost?>(null);
        var pwsh = await pwshTask.ConfigureAwait(false);
        var windows = await windowsTask.ConfigureAwait(false);

        PowerShellHost? primary;
        PowerShellHost? fallback = null;
        switch (mode)
        {
            case PowerShellMode.Pwsh:
                primary = pwsh;
                break;
            case PowerShellMode.Powershell:
                primary = windows;
                break;
            default:
                primary = pwsh ?? windows;
                if (pwsh is not null)
                {
                    fallback = windows;
                }

                break;
        }

        if (primary is null)
        {
            throw new PowerShellHostException(
                $"No usable PowerShell host (mode '{mode.ToString().ToLowerInvariant()}'): " + string.Join(" ", diagnostics) +
                " Install PowerShell 7.6 or later and BcContainerHelper (Install-Module BcContainerHelper), or use Windows PowerShell 5.1 with BcContainerHelper.");
        }

        return new HostResolution(primary, fallback, diagnostics);
    }

    private async Task<PowerShellHost?> FindPwshAsync(IReadOnlyList<string> candidates, List<string> diagnostics, CancellationToken ct)
    {
        if (candidates.Count == 0)
        {
            AddDiagnostic(diagnostics, "pwsh was not found on PATH or in %ProgramFiles%\\PowerShell\\7.");
            return null;
        }

        var found = new List<PowerShellHost>();
        foreach (var path in candidates)
        {
            var version = await ReadVersionAsync(path, ct).ConfigureAwait(false);
            if (version is null)
            {
                AddDiagnostic(diagnostics, $"'{path}' did not report a PowerShell version.");
                continue;
            }

            if (!TryParseVersion(version, out var parsed, out var preRelease))
            {
                AddDiagnostic(diagnostics, $"'{path}' reported an unreadable version '{version}'.");
                continue;
            }

            if (preRelease)
            {
                AddDiagnostic(diagnostics, $"'{path}' is a preview ({version}), previews are never used.");
                continue;
            }

            if (parsed < MinimumPwsh)
            {
                AddDiagnostic(diagnostics, $"'{path}' is PowerShell {version}; 7.6 or later is required.");
                continue;
            }

            found.Add(new PowerShellHost(PowerShellHost.PwshKind, path, parsed.ToString(3)));
        }

        foreach (var host in found.OrderByDescending(h => Version.Parse(h.Version)))
        {
            if (await CanLoadBcContainerHelperAsync(host, ct).ConfigureAwait(false))
            {
                return host;
            }

            AddDiagnostic(diagnostics, $"BcContainerHelper does not load in {host.Display} ('{host.Path}').");
        }

        return null;
    }

    private async Task<PowerShellHost?> FindWindowsAsync(string? path, List<string> diagnostics, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(path))
        {
            AddDiagnostic(diagnostics, "Windows PowerShell 5.1 is not available on this operating system.");
            return null;
        }

        var version = await ReadVersionAsync(path, ct).ConfigureAwait(false);
        if (version is null || !version.Trim().StartsWith("5.1", StringComparison.Ordinal))
        {
            AddDiagnostic(diagnostics, $"Windows PowerShell 5.1 was not found at '{path}'.");
            return null;
        }

        var host = new PowerShellHost(PowerShellHost.WindowsKind, path, "5.1");
        if (!await CanLoadBcContainerHelperAsync(host, ct).ConfigureAwait(false))
        {
            AddDiagnostic(diagnostics, "BcContainerHelper does not load in Windows PowerShell 5.1.");
            return null;
        }

        return host;
    }

    private async Task<string?> ReadVersionAsync(string path, CancellationToken ct)
    {
        var output = await _launcher.RunAsync(
            path,
            new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "$PSVersionTable.PSVersion.ToString()" },
            VersionTimeout,
            ct).ConfigureAwait(false);
        if (output.ExitCode != 0 || output.TimedOut)
        {
            return null;
        }

        return output.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
    }

    private async Task<bool> CanLoadBcContainerHelperAsync(PowerShellHost host, CancellationToken ct)
    {
        var output = await _launcher.RunAsync(
            host.Path,
            new[]
            {
                "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                "$ErrorActionPreference = 'Stop'; Import-Module BcContainerHelper -DisableNameChecking; Write-Output '" + BchOkMarker + "'",
            },
            ModuleTimeout,
            ct).ConfigureAwait(false);
        return output.ExitCode == 0 && !output.TimedOut &&
               output.StdOut.Split('\n').Any(line => line.Trim() == BchOkMarker);
    }

    private void AddDiagnostic(List<string> diagnostics, string message)
    {
        lock (diagnostics)
        {
            diagnostics.Add(message);
        }

        _logger?.LogWarning("{Message}", message);
    }
}
