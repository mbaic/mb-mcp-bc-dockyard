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
            // Never the inherited working directory: MCP clients often start the server in the open (untrusted) workspace.
            WorkingDirectory = AppContext.BaseDirectory,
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

        ChildEnvironment.RemovePowerShell7Modules(info);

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
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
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

/// <summary>The PowerShell host that passed the startup probe, and the BcContainerHelper version it loaded.</summary>
public sealed record HostResolution(PowerShellHost Host, string BcContainerHelperVersion);

/// <summary>No usable PowerShell host (docs/requirements.md section 1). The message says what is wrong.</summary>
public sealed class PowerShellHostException : Exception
{
    public PowerShellHostException(string message) : base(message)
    {
    }
}

/// <summary>
/// Checks the one PowerShell host the server uses: Windows PowerShell 5.1 (D59), always the system copy, never found by PATH.
/// One probe, started with the same arguments as the runner, checks that scripts run in FullLanguage mode and that
/// BcContainerHelper loads, and reports the loaded BcContainerHelper version.
/// </summary>
public sealed class PowerShellHostResolver
{
    public const string BchOkMarker = "BCDOCKYARD-BCH-OK";
    public const string ConstrainedMarker = "BCDOCKYARD-CLM";

    /// <summary>
    /// Same arguments as the runner (-ExecutionPolicy Bypass included): on Windows 11 the default policy of Windows
    /// PowerShell is Restricted, so a probe without it would report a failure that the runner never has.
    /// </summary>
    internal const string ProbeScript =
        "$ErrorActionPreference = 'Stop'; " +
        "if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage') { Write-Output '" + ConstrainedMarker + "'; exit 4 }; " +
        "Import-Module BcContainerHelper -DisableNameChecking; " +
        "Write-Output ('" + BchOkMarker + " ' + (Get-Module BcContainerHelper | Select-Object -First 1).Version)";

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(90);

    private readonly IProcessLauncher _launcher;

    public PowerShellHostResolver(IProcessLauncher launcher)
    {
        _launcher = launcher;
    }

    /// <summary>%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe, or null off Windows.</summary>
    public static string? WindowsPowerShellPath()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return string.IsNullOrEmpty(windows) ? null : Path.Combine(windows, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
    }

    /// <param name="path">The PowerShell executable: the system Windows PowerShell, or the test-only override.</param>
    public async Task<HostResolution> ResolveAsync(string? path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            throw new PowerShellHostException(
                "Windows PowerShell 5.1 was not found" + (path is null ? " (bc-dockyard runs on Windows only)." : $" at '{path}'."));
        }

        var output = await _launcher.RunAsync(
            path,
            new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", ProbeScript },
            ProbeTimeout,
            cancellationToken).ConfigureAwait(false);

        var lines = output.StdOut.Split('\n').Select(l => l.Trim()).ToList();
        if (lines.Contains(ConstrainedMarker))
        {
            throw new PowerShellHostException(
                "PowerShell runs in Constrained Language Mode (App Control for Business or Smart App Control). " +
                "bc-dockyard's scripts are not signed yet, so it cannot run on this machine.");
        }

        var ok = lines.FirstOrDefault(l => l.StartsWith(BchOkMarker, StringComparison.Ordinal));
        if (output.ExitCode != 0 || output.TimedOut || ok is null)
        {
            throw new PowerShellHostException(
                "BcContainerHelper does not load in Windows PowerShell 5.1. The user must install or repair it " +
                "(see the bc-dockyard README, 'Before you start'); do not install modules yourself.");
        }

        return new HostResolution(new PowerShellHost(path), ok[BchOkMarker.Length..].Trim());
    }
}
