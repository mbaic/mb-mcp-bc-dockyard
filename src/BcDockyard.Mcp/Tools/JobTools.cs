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
/// State-changing container tools and the job tools (docs/requirements.md section 3). Restart and stop take ONE container, chosen through
/// the mandatory selection (a selectionId works once, D60), and run as a background job with per-step results. Every start and finish is written to the audit log by the job manager.
/// </summary>
[McpServerToolType]
public sealed class JobTools
{
    private const string Rule = "Needs a selectionId from list_containers; never choose for the user. ";
    private const string Wait = "Runs as a job: waits up to 20 s for the result, otherwise returns a jobId to poll with get_job_status. ";

    private static readonly Regex JobIdPattern = new("^[0-9a-f]{32}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly ToolContext _context;
    private readonly JobManager _jobs;
    private readonly Options.ServerOptions _options;

    public JobTools(ToolContext context, JobManager jobs, Options.ServerOptions options)
    {
        _context = context;
        _jobs = jobs;
        _options = options;
    }

    [McpServerTool(Name = "restart_container", Title = "Restart a container", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Restarts one container; a stopped container is started. Interrupts BC sessions. For several containers call it once per container. " + Wait + Rule)]
    public Task<CallToolResult> RestartContainer(
        McpServer server,
        [Description("From list_containers.")] string? selectionId = null,
        [Description("One container name from that list.")] string? container = null,
        CancellationToken cancellationToken = default) =>
        StartAsync(server, "restart_container", selectionId, container, cancellationToken);

    [McpServerTool(Name = "stop_container", Title = "Stop a container", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Stops one container; one that is not running is reported as already stopped. Interrupts BC sessions. For several containers call it once per container. " + Wait + Rule)]
    public Task<CallToolResult> StopContainer(
        McpServer server,
        [Description("From list_containers.")] string? selectionId = null,
        [Description("One container name from that list.")] string? container = null,
        CancellationToken cancellationToken = default) =>
        StartAsync(server, "stop_container", selectionId, container, cancellationToken);

    [McpServerTool(Name = "get_job_status", Title = "Job status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Status and per-container results of a job started by restart_container, stop_container, uninstall_apps or install_apps. " +
                 "Waits up to 20 s for a running job to finish, so do not add pauses between calls.")]
    public async Task<CallToolResult> GetJobStatus(
        [Description("jobId from the tool that started the job.")] string? jobId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(jobId) || !JobIdPattern.IsMatch(jobId))
        {
            return ToolResults.Error("Parameter 'jobId' must be the 32-character id returned by the tool that started the job.", "Use list_jobs to see the known jobs.");
        }

        // Long poll: a running job gets the same bounded wait as the tool that started it, so agents do not spin on this tool
        // (each spin costs a tool call against the 30-per-minute limit and a model turn).
        var job = _jobs.Get(jobId);
        if (job is { Status: JobStatus.Running })
        {
            job = await _jobs.WaitForFinishAsync(jobId, _options.JobWait, cancellationToken).ConfigureAwait(false) ?? job;
        }

        return job is null
            ? ToolResults.Error($"Unknown jobId '{jobId}'. Jobs are lost when the server restarts and old finished jobs are removed.", "Use list_jobs to see the known jobs.")
            : Result(job);
    }

    [McpServerTool(Name = "list_jobs", Title = "List jobs", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("All jobs known to this server, newest first (use get_job_status for details).")]
    public CallToolResult ListJobs()
    {
        var jobs = new JsonArray();
        var lines = new List<string>();
        foreach (var job in _jobs.List())
        {
            jobs.Add(Describe(job, includeResults: false));
            lines.Add($"{Summaries.Title(job.Operation)} on {string.Join(", ", job.Containers)}: {job.Status} (job {job.JobId})");
        }

        return ToolResults.Ok(new JsonObject { ["jobs"] = jobs }, lines.Count == 0 ? "No jobs." : string.Join('\n', lines));
    }

    /// <summary>Waits up to the configured time for a freshly started job, then returns what is known (also used by the app apply tools).</summary>
    internal static async Task<CallToolResult> WaitAndDescribeAsync(JobManager jobs, Options.ServerOptions options, JobInfo started, JsonObject? extras, CancellationToken cancellationToken)
    {
        var job = await jobs.WaitForFinishAsync(started.JobId, options.JobWait, cancellationToken).ConfigureAwait(false) ?? started;
        return Result(job, extras);
    }

    private async Task<CallToolResult> StartAsync(
        McpServer server,
        string operation,
        string? selectionId,
        string? container,
        CancellationToken cancellationToken)
    {
        var resolution = await _context.ResolveSingleAsync(server, selectionId, container, cancellationToken).ConfigureAwait(false);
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

        return await WaitAndDescribeAsync(_jobs, _options, started.Job!, null, cancellationToken).ConfigureAwait(false);
    }

    internal static CallToolResult Result(JobInfo job, JsonObject? extras = null)
    {
        var payload = Describe(job, includeResults: true);
        if (job.Status == JobStatus.Running)
        {
            payload["pollWith"] = "get_job_status";
        }

        if (extras is not null)
        {
            foreach (var property in extras.ToList())
            {
                extras.Remove(property.Key);
                payload[property.Key] = property.Value;
            }
        }

        return ToolResults.Ok(payload, Summaries.ForJob(job));
    }

    private static JsonObject Describe(JobInfo job, bool includeResults)
    {
        var info = includeResults ? job : job with { Steps = job.Steps.Select(s => s with { Result = null }).ToList(), Result = null };
        var node = JsonSerializer.SerializeToNode(info, Json)!.AsObject();
        node["untrustedContent"] = true;
        return node;
    }
}
