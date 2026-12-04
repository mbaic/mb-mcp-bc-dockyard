using BcDockyard.Mcp.Validation;
using Microsoft.Extensions.Logging;

namespace BcDockyard.Mcp.Options;

/// <summary>Which PowerShell host(s) the server may use (BCDOCKYARD_POWERSHELL, plan section 7.4).</summary>
public enum PowerShellMode
{
    /// <summary>Newest PowerShell 7 (7.6 or later), else Windows PowerShell 5.1, with the per-call fallback rules.</summary>
    Auto,

    /// <summary>PowerShell 7 only, never falls back.</summary>
    Pwsh,

    /// <summary>Windows PowerShell 5.1 only.</summary>
    Powershell,
}

/// <summary>Raised at startup when the configuration is invalid. The message is written to stderr.</summary>
public sealed class ServerOptionsException : Exception
{
    public ServerOptionsException(string message) : base(message)
    {
    }
}

/// <summary>Server configuration, read once from environment variables (plan section 7.4). Immutable.</summary>
public sealed class ServerOptions
{
    public const string FolderName = "bc-dockyard";

    public PowerShellMode Mode { get; init; } = PowerShellMode.Auto;

    public string? PwshPath { get; init; }

    /// <summary>Folder that contains BcDockyard.psd1 and Invoke-BcDockyardOperation.ps1.</summary>
    public string ModulePath { get; init; } = string.Empty;

    public string DefaultTenant { get; init; } = "default";

    /// <summary>Docker executable for the early container-existence check (default "docker" from PATH).</summary>
    public string DockerPath { get; init; } = "docker";

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);

    public TimeSpan JobTimeout { get; init; } = TimeSpan.FromSeconds(1800);

    public int MaxParallel { get; init; } = 2;

    public LogLevel LogLevel { get; init; } = LogLevel.Information;

    /// <summary>Tool calls allowed per minute for the whole server instance (plan section 13.5).</summary>
    public int RateLimitPerMinute { get; init; } = 30;

    /// <summary>Per-user data folder (audit log). Default %LOCALAPPDATA%\bc-dockyard.</summary>
    public string DataPath { get; init; } = string.Empty;

    public string AuditPath => Path.Combine(DataPath, "audit");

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

        var mode = PowerShellMode.Auto;
        switch ((Get("BCDOCKYARD_POWERSHELL") ?? "auto").ToLowerInvariant())
        {
            case "auto": mode = PowerShellMode.Auto; break;
            case "pwsh": mode = PowerShellMode.Pwsh; break;
            case "powershell": mode = PowerShellMode.Powershell; break;
            default:
                errors.Add("BCDOCKYARD_POWERSHELL must be 'auto', 'pwsh' or 'powershell'.");
                break;
        }

        var tenant = Get("BCDOCKYARD_DEFAULT_TENANT") ?? "default";
        if (!InputValidator.IsValidTenant(tenant))
        {
            errors.Add("BCDOCKYARD_DEFAULT_TENANT must match " + InputValidator.TenantPattern + ".");
        }

        var timeout = ReadInt("BCDOCKYARD_TIMEOUT_SECONDS", 120, 1, 3600);
        var jobTimeout = ReadInt("BCDOCKYARD_JOB_TIMEOUT_SECONDS", 1800, 1, 86400);
        var maxParallel = ReadInt("BCDOCKYARD_MAX_PARALLEL", 2, 1, 16);
        var rateLimit = ReadInt("BCDOCKYARD_RATE_LIMIT_PER_MINUTE", 30, 1, 600);

        var logLevel = LogLevel.Information;
        var logText = Get("BCDOCKYARD_LOG_LEVEL");
        if (logText is not null && (!Enum.TryParse(logText, ignoreCase: true, out logLevel) || !Enum.IsDefined(logLevel)))
        {
            errors.Add("BCDOCKYARD_LOG_LEVEL must be Trace, Debug, Information, Warning, Error, Critical or None.");
        }

        var modulePath = Get("BCDOCKYARD_MODULE_PATH") ?? Path.Combine(baseDirectory, "ps");
        if (!Path.IsPathRooted(modulePath))
        {
            errors.Add("BCDOCKYARD_MODULE_PATH must be an absolute path.");
        }
        else
        {
            modulePath = Path.GetFullPath(modulePath);
            if (!File.Exists(Path.Combine(modulePath, "BcDockyard.psd1")) ||
                !File.Exists(Path.Combine(modulePath, "Invoke-BcDockyardOperation.ps1")))
            {
                errors.Add($"The PowerShell module folder '{modulePath}' must contain BcDockyard.psd1 and Invoke-BcDockyardOperation.ps1 (set BCDOCKYARD_MODULE_PATH).");
            }
        }

        var pwshPath = Get("BCDOCKYARD_PWSH_PATH");
        if (pwshPath is not null && (!Path.IsPathRooted(pwshPath) || !File.Exists(pwshPath)))
        {
            errors.Add($"BCDOCKYARD_PWSH_PATH '{pwshPath}' must be the absolute path of an existing pwsh executable.");
        }

        var dockerPath = Get("BCDOCKYARD_DOCKER_PATH") ?? "docker";
        if (dockerPath != "docker" && !Path.IsPathRooted(dockerPath))
        {
            errors.Add("BCDOCKYARD_DOCKER_PATH must be an absolute path (or unset to use docker from PATH).");
        }

        var dataPath = Get("BCDOCKYARD_DATA_PATH") ?? Path.Combine(localAppData, FolderName);
        if (!Path.IsPathRooted(dataPath))
        {
            errors.Add("BCDOCKYARD_DATA_PATH must be an absolute path.");
        }

        if (errors.Count > 0)
        {
            throw new ServerOptionsException("Invalid bc-dockyard configuration:" + Environment.NewLine + " - " + string.Join(Environment.NewLine + " - ", errors));
        }

        return new ServerOptions
        {
            Mode = mode,
            PwshPath = pwshPath,
            ModulePath = modulePath,
            DefaultTenant = tenant,
            DockerPath = dockerPath,
            Timeout = TimeSpan.FromSeconds(timeout),
            JobTimeout = TimeSpan.FromSeconds(jobTimeout),
            MaxParallel = maxParallel,
            LogLevel = logLevel,
            RateLimitPerMinute = rateLimit,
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
