using System.Text.Json;

namespace BcDockyard.Mcp.PowerShell;

/// <summary>The PowerShell executable the runner starts (Windows PowerShell 5.1, D59).</summary>
public sealed record PowerShellHost(string Path);

/// <summary>
/// Outcome of one operation in the PowerShell runner. All text fields are already redacted.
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

    public bool TimedOut { get; init; }

    public bool Cancelled { get; init; }

    /// <summary>A state-changing operation was killed while running: the container work may have continued (D62).</summary>
    public bool OutcomeUnknown { get; init; }

    public int? ExitCode { get; init; }

    public static PowerShellResult Failure(string message, string? hint = null, string? type = null) =>
        new() { Ok = false, ErrorMessage = message, Hint = hint, ErrorType = type };
}
