using System.Text.Json;
using System.Text.Json.Serialization;

namespace BcDockyard.Mcp.Jobs;

/// <summary>Allowed values of <see cref="JobInfo.Status"/>.</summary>
public static class JobStatus
{
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string TimedOut = "timedOut";
    public const string Cancelled = "cancelled";

    /// <summary>A step was killed while running; the container work may have continued (D62).</summary>
    public const string Interrupted = "interrupted";
}

/// <summary>Allowed values of <see cref="JobStep.Status"/>.</summary>
public static class StepStatus
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Interrupted = "interrupted";

    /// <summary>Never started because the job timed out or was cancelled first.</summary>
    public const string NotRun = "notRun";
}

/// <summary>One container's outcome inside a job.</summary>
public sealed class JobStep
{
    public required string Container { get; init; }

    public string Status { get; set; } = StepStatus.Pending;

    public DateTimeOffset? StartedUtc { get; set; }

    public DateTimeOffset? FinishedUtc { get; set; }

    public JsonElement? Result { get; set; }

    public string? Error { get; set; }

    public string? Hint { get; set; }

    /// <summary>For an apply result that reported progress: how many items were done before a failure.</summary>
    [JsonIgnore]
    public int DoneItems { get; set; }
}

/// <summary>Immutable snapshot of a job, as returned to the agent.</summary>
public sealed record JobInfo(
    string JobId,
    string Operation,
    IReadOnlyList<string> Containers,
    string Status,
    DateTimeOffset StartedUtc,
    DateTimeOffset? FinishedUtc,
    double ElapsedSeconds,
    bool PartiallySucceeded,
    IReadOnlyList<JobStepInfo> Steps,
    JsonElement? Result,
    string? Error,
    string? Hint,
    IReadOnlyList<string> LogTail);

/// <summary>Immutable snapshot of a <see cref="JobStep"/>.</summary>
public sealed record JobStepInfo(
    string Container,
    string Status,
    DateTimeOffset? StartedUtc,
    DateTimeOffset? FinishedUtc,
    JsonElement? Result,
    string? Error,
    string? Hint);
