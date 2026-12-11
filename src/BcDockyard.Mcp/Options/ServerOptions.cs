using BcDockyard.Mcp.Tools;
using BcDockyard.Mcp.Validation;
using Microsoft.Extensions.Logging;

namespace BcDockyard.Mcp.Options;

/// <summary>Raised at startup when the configuration is invalid. The message is written to stderr.</summary>
public sealed class ServerOptionsException : Exception
{
    public ServerOptionsException(string message) : base(message)
    {
    }
}

/// <summary>Server configuration, read once from environment variables. Immutable.</summary>
public sealed class ServerOptions
{
    public const string FolderName = "bc-dockyard";

    /// <summary>True only in a test build (BcDockyardTestHooks): the test-only (TESTONLY) variables exist there and nowhere else (D60).</summary>
    public static bool TestHooksCompiledIn
    {
        get
        {
#if TEST_HOOKS
            return true;
#else
            return false;
#endif
        }
    }

    /// <summary>
    /// Replaces the system Windows PowerShell 5.1. Only a test build reads BCDOCKYARD_TESTONLY_POWERSHELL_PATH
    /// (tests run on machines without 5.1); null means the system copy (D59, D60).
    /// </summary>
    public string? PowerShellPath { get; init; }

    /// <summary>Folder that contains BcDockyard.psd1 and Invoke-BcDockyardOperation.ps1: ps\ next to the server (a test build may swap it).</summary>
    public string ModulePath { get; init; } = string.Empty;

    public const string DefaultTenant = "default";

    /// <summary>
    /// Absolute path of docker.exe, resolved once at start-up (BCDOCKYARD_DOCKER_PATH, else the first docker on PATH) and the
    /// only path ever started. Null when docker was not found: the early container check is then skipped.
    /// </summary>
    public string? DockerPath { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>Previews run inline (not as jobs) and import BcContainerHelper and call into the container several times, so they get a longer fixed limit (D61).</summary>
    public TimeSpan PreviewTimeout { get; init; } = TimeSpan.FromSeconds(600);

    public TimeSpan JobTimeout { get; init; } = TimeSpan.FromSeconds(1800);

    public int MaxParallel { get; init; } = 2;

    public LogLevel LogLevel { get; init; } = LogLevel.Information;

    /// <summary>Calls per minute across all tools (docs/requirements.md section 5.5). Fixed.</summary>
    public int RateLimitPerMinute => 30;

    /// <summary>
    /// How long restart, stop and the apply tools wait for their job before returning the jobId. 20 s for users; only a test
    /// build reads BCDOCKYARD_TESTONLY_JOB_WAIT_SECONDS (tests need slow jobs without waiting).
    /// </summary>
    public TimeSpan JobWait { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Per-user data folder (audit log and container locks): %LOCALAPPDATA%\bc-dockyard, never configurable (a test build may swap it).</summary>
    public string DataPath { get; init; } = string.Empty;

    public string AuditPath => Path.Combine(DataPath, "audit");

    /// <summary>Locks must be shared by every instance of the server, so this folder never follows a setting (N5).</summary>
    public string LockPath => Path.Combine(DataPath, "locks");

    public string RunnerScriptPath => Path.Combine(ModulePath, "Invoke-BcDockyardOperation.ps1");

    /// <summary>
    /// Reads the configuration. <paramref name="getVariable"/> abstracts the environment so tests do not touch it.
    /// Throws <see cref="ServerOptionsException"/> listing every problem found.
    /// </summary>
    public static ServerOptions Load(Func<string, string?> getVariable, string baseDirectory, string localAppData)
    {
        ArgumentNullException.ThrowIfNull(getVariable);
        var errors = new List<string>();

        string? Get(string name)
        {
            var value = getVariable(name);
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        // The former timeout, parallelism, data-path and module-path settings are gone (D60): old registrations that still set
        // them keep starting, the values are not read.
        var jobTimeout = ReadInt("BCDOCKYARD_JOB_TIMEOUT_SECONDS", 1800, 1, 86400);
        var jobWait = 20;
        var timeout = 120;
        var previewTimeout = 600;
        var modulePath = Path.Combine(baseDirectory, "ps");
        var dataPath = Path.Combine(localAppData, FolderName);
        string? powerShellPath = null;
#if TEST_HOOKS
        // Compiled into test builds only. Release builds contain none of these names (checked by Test-ToolPackage.ps1).
        jobWait = ReadInt("BCDOCKYARD_TESTONLY_JOB_WAIT_SECONDS", 20, 0, 55);
        // One test-only value shortens both limits so timeout tests stay fast.
        timeout = ReadInt("BCDOCKYARD_TESTONLY_TIMEOUT_SECONDS", 120, 1, 3600);
        if (timeout != 120) { previewTimeout = timeout; }
        modulePath = Get("BCDOCKYARD_TESTONLY_MODULE_PATH") ?? modulePath;
        dataPath = Get("BCDOCKYARD_TESTONLY_DATA_PATH") ?? dataPath;
        powerShellPath = Get("BCDOCKYARD_TESTONLY_POWERSHELL_PATH");
        if (powerShellPath is not null && (!Path.IsPathFullyQualified(powerShellPath) || !File.Exists(powerShellPath)))
        {
            errors.Add($"BCDOCKYARD_TESTONLY_POWERSHELL_PATH '{powerShellPath}' must be the absolute path of an existing PowerShell executable.");
        }
#endif

        var logLevel = LogLevel.Information;
        var logText = Get("BCDOCKYARD_LOG_LEVEL");
        if (logText is not null && (!Enum.TryParse(logText, ignoreCase: true, out logLevel) || !Enum.IsDefined(logLevel)))
        {
            errors.Add("BCDOCKYARD_LOG_LEVEL must be Trace, Debug, Information, Warning, Error, Critical or None.");
        }

        if (!File.Exists(Path.Combine(modulePath, "BcDockyard.psd1")) ||
            !File.Exists(Path.Combine(modulePath, "Invoke-BcDockyardOperation.ps1")))
        {
            errors.Add($"The PowerShell module folder '{modulePath}' must contain BcDockyard.psd1 and Invoke-BcDockyardOperation.ps1 (reinstall bc-dockyard).");
        }

        // Resolved once, to a full path; nothing is ever started by bare name afterwards.
        var dockerPath = Get("BCDOCKYARD_DOCKER_PATH");
        if (dockerPath is not null)
        {
            if (!Path.IsPathFullyQualified(dockerPath) || !File.Exists(dockerPath))
            {
                errors.Add($"BCDOCKYARD_DOCKER_PATH '{dockerPath}' must be the absolute path of an existing docker executable.");
            }
            else
            {
                dockerPath = Path.GetFullPath(dockerPath);
            }
        }
        else
        {
            dockerPath = DockerLocator.FindOnPath(getVariable("PATH"));
        }

        if (errors.Count > 0)
        {
            throw new ServerOptionsException("Invalid bc-dockyard configuration:" + Environment.NewLine + " - " + string.Join(Environment.NewLine + " - ", errors));
        }

        return new ServerOptions
        {
            PowerShellPath = powerShellPath,
            ModulePath = Path.GetFullPath(modulePath),
            DockerPath = dockerPath,
            Timeout = TimeSpan.FromSeconds(timeout),
            PreviewTimeout = TimeSpan.FromSeconds(previewTimeout),
            JobTimeout = TimeSpan.FromSeconds(jobTimeout),
            LogLevel = logLevel,
            JobWait = TimeSpan.FromSeconds(jobWait),
            DataPath = Path.GetFullPath(dataPath),
        };

        int ReadInt(string name, int fallback, int min, int max)
        {
            var text = Get(name);
            if (text is null)
            {
                return fallback;
            }

            if (!int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) || value < min || value > max)
            {
                errors.Add($"{name} must be an integer from {min} to {max}.");
                return fallback;
            }

            return value;
        }
    }
}
