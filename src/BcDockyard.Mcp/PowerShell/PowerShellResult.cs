using System.Text.Json;

namespace BcDockyard.Mcp.PowerShell;

/// <summary>A PowerShell host: PowerShell 7 ("pwsh") or Windows PowerShell 5.1 ("powershell").</summary>
public sealed record PowerShellHost(string Kind, string Path, string Version)
{
    public const string PwshKind = "pwsh";
    public const string WindowsKind = "powershell";

    public bool IsPwsh => Kind == PwshKind;

    /// <summary>Value of the <c>psHost</c> metadata field, e.g. "pwsh 7.6.1" or "powershell 5.1".</summary>
    public string Display => IsPwsh ? $"pwsh {Version}" : "powershell 5.1";
}

/// <summary>
/// Outcome of one operation in the PowerShell runner (plan section 7.6). All text fields are already redacted.
/// </summary>
public sealed record PowerShellResult
{
    public bool Ok { get; init; }

    /// <summary>The <c>data</c> of the runner envelope (a detached clone), when <see cref="Ok"/>.</summary>
    public JsonElement? Data { get; init; }

    public string? ErrorMessage { get; init; }

    public string? ErrorType { get; init; }

    public string? Hint { get; init; }

    public IReadOnlyList<string> LogTail { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    /// <summary>Which host ran the call, e.g. "pwsh 7.6.1".</summary>
    public string PsHost { get; init; } = string.Empty;

    /// <summary>True when the result is the retry on Windows PowerShell 5.1 after a PowerShell 7 failure.</summary>
    public bool FellBack { get; init; }

    public bool TimedOut { get; init; }

    public bool Cancelled { get; init; }

    public int? ExitCode { get; init; }

    public static PowerShellResult Failure(string message, string? hint = null, string psHost = "", string? type = null) =>
        new() { Ok = false, ErrorMessage = message, Hint = hint, PsHost = psHost, ErrorType = type };
}
