using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BcDockyard.Mcp.Jobs;
using BcDockyard.Mcp.Validation;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BcDockyard.Mcp.Tools;

/// <summary>
/// State-changing container tools and the job tools (plan sections 5.1 and 5.2). Restart and stop need the same mandatory
/// container selection as every container tool, then run as one background job: containers one after another, all locks taken
/// up front, per-step results. Every start and finish is written to the audit log by the job manager.
/// </summary>
[McpServerToolType]
public sealed class JobTools
{
    private const string Rule = "Requires a selectionId from list_containers and the user's own choice of container(s); never choose for the user. ";
    private const string Async = "Runs as a background job and returns at once with a jobId: poll get_job_status until it is no longer running. ";

    private static readonly Regex JobIdPattern = new("^[0-9a-f]{32}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly ToolContext _context;
    private readonly JobManager _jobs;

    public JobTools(ToolContext context, JobManager jobs)
    {
        _context = context;
        _jobs = jobs;
    }

    [McpServerTool(Name = "restart_container", Title = "Restart containers", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Restarts one or several containers one after another; a stopped container is started. This interrupts running Business Central sessions. " + Async + Rule +
                 "Pass 'containers' (1-20 names) or all=true, plus userChoice (the user's verbatim answer). Only call after the user has chosen the container(s).")]
    public Task<CallToolResult> RestartContainer(
        McpServer server,
        [Description("selectionId returned by list_containers (valid 10 minutes).")] string? selectionId = null,
        [Description("Container names from that list. Use this or all, not both.")] string[]? containers = null,
        [Description("True to use every container of the list. Use this or containers, not both.")] bool all = false,
        [Description("The user's verbatim answer to which container(s) to use.")] string? userChoice = null,
        CancellationToken cancellationToken = default) =>
        StartAsync(server, "restart_container", selectionId, containers, all, userChoice, cancellationToken);

    [McpServerTool(Name = "stop_container", Title = "Stop containers", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Stops one or several running containers one after another; a container that is not running is reported with action 'none'. This interrupts running Business Central sessions. " + Async + Rule +
                 "Pass 'containers' (1-20 names) or all=true, plus userChoice (the user's verbatim answer). Only call after the user has chosen the container(s).")]
    public Task<CallToolResult> StopContainer(
        McpServer server,
        [Description("selectionId returned by list_containers (valid 10 minutes).")] string? selectionId = null,
        [Description("Container names from that list. Use this or all, not both.")] string[]? containers = null,
        [Description("True to use every container of the list. Use this or containers, not both.")] bool all = false,
        [Description("The user's verbatim answer to which container(s) to use.")] string? userChoice = null,
        CancellationToken cancellationToken = default) =>
        StartAsync(server, "stop_container", selectionId, containers, all, userChoice, cancellationToken);

    [McpServerTool(Name = "get_job_status", Title = "Job status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Status of a background job started by restart_container or stop_container: status (running, succeeded, failed, timedOut, cancelled), " +
                 "partiallySucceeded, per-container steps with results and errors. Jobs are kept in memory (lost when the server restarts).")]
    public CallToolResult GetJobStatus(
        [Description("jobId returned when the job was started.")] string? jobId = null)
    {
        if (string.IsNullOrWhiteSpace(jobId) || !JobIdPattern.IsMatch(jobId))
        {
            return ToolResults.Error("Parameter 'jobId' must be the 32-character id returned by the tool that started the job.", "Use list_jobs to see the known jobs.");
        }

        var job = _jobs.Get(jobId);
        return job is null
            ? ToolResults.Error($"Unknown jobId '{jobId}'. Jobs are lost when the server restarts and old finished jobs are removed.", "Use list_jobs to see the known jobs.")
            : ToolResults.Ok(Describe(job, includeResults: true));
    }

    [McpServerTool(Name = "list_jobs", Title = "List jobs", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("All background jobs known to this server, newest first (summary without per-container results; use get_job_status for details).")]
    public CallToolResult ListJobs()
    {
        var jobs = new JsonArray();
        foreach (var job in _jobs.List())
        {
            jobs.Add(Describe(job, includeResults: false));
        }

        return ToolResults.Ok(new JsonObject { ["jobs"] = jobs });
    }

    private async Task<CallToolResult> StartAsync(
        McpServer server,
        string operation,
        string? selectionId,
        string[]? containers,
        bool all,
        string? userChoice,
        CancellationToken cancellationToken)
    {
        var resolution = await _context.ResolveMultiAsync(server, selectionId, containers, all, userChoice, cancellationToken).ConfigureAwait(false);
        if (resolution.Failure is not null)
        {
            return resolution.Failure;
        }

        var selection = resolution.Selection!;
        var started = _jobs.StartJob(new JobRequest(operation, selection.Containers, new Dictionary<string, object?>(), null, selection.Method.ToString()));
        if (!started.Started)
        {
            return ToolResults.Error(started.Error ?? "The job could not be started.", started.Hint);
        }

        var job = started.Job!;
        return ToolResults.Ok(new JsonObject
        {
            ["jobId"] = job.JobId,
            ["status"] = job.Status,
            ["containers"] = new JsonArray(job.Containers.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
            ["operation"] = job.Operation,
            ["resolvedFromAll"] = selection.ResolvedFromAll,
            ["pollWith"] = "get_job_status",
        });
    }

    private static JsonObject Describe(JobInfo job, bool includeResults)
    {
        var info = includeResults ? job : job with { Steps = job.Steps.Select(s => s with { Result = null }).ToList(), Result = null };
        var node = JsonSerializer.SerializeToNode(info, Json)!.AsObject();
        node["untrustedContent"] = true;
        return node;
    }
}
