using System.Text.Json;
using BcDockyard.Mcp.Concurrency;
using BcDockyard.Mcp.Options;
using BcDockyard.Mcp.PowerShell;
using BcDockyard.Mcp.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BcDockyard.Mcp.Jobs;

/// <summary>What a caller must say about a job for the audit log.</summary>
public sealed record JobRequest(
    string Operation,
    IReadOnlyList<string> Containers,
    IReadOnlyDictionary<string, object?> Parameters,
    string? PlanId = null,
    string? SelectionMethod = null);

/// <summary>Outcome of <see cref="JobManager.StartJob"/>.</summary>
public sealed record JobStartResult(JobInfo? Job, string? Error, string? Hint, string? BusyContainer, string? BusyJobId)
{
    public bool Started => Job is not null;
}

/// <summary>
/// In-memory asynchronous jobs for state-changing operations (plan section 7.8). A job owns the locks of all its containers,
/// runs them one after another (continuing after a failed container), has its own cancellation independent of the MCP request,
/// and is cancelled on server shutdown. Jobs are lost when the server restarts.
/// </summary>
public sealed class JobManager : IDisposable
{
    public const int MaxJobs = 50;
    public static readonly TimeSpan FinishedRetention = TimeSpan.FromHours(24);

    private sealed class Job
    {
        public required string JobId { get; init; }

        public required JobRequest Request { get; init; }

        public required DateTimeOffset StartedUtc { get; init; }

        public required List<JobStep> Steps { get; init; }

        public required CancellationTokenSource Cancellation { get; init; }

        public string Status { get; set; } = JobStatus.Running;

        public DateTimeOffset? FinishedUtc { get; set; }

        public string? Error { get; set; }

        public string? Hint { get; set; }

        public JsonElement? Result { get; set; }

        public bool PartiallySucceeded { get; set; }

        public IReadOnlyList<string> LogTail { get; set; } = Array.Empty<string>();

        public Task? Task { get; set; }
    }

    private readonly ServerOptions _options;
    private readonly IPowerShellRunner _runner;
    private readonly ContainerLocks _locks;
    private readonly AuditLog _audit;
    private readonly TimeProvider _time;
    private readonly ILogger<JobManager> _logger;
    private readonly object _gate = new();
    private readonly List<Job> _jobs = new();
    private readonly IDisposable? _stopping;

    public JobManager(
        ServerOptions options,
        IPowerShellRunner runner,
        ContainerLocks locks,
        AuditLog audit,
        ILogger<JobManager> logger,
        TimeProvider? time = null,
        IHostApplicationLifetime? lifetime = null)
    {
        _options = options;
        _runner = runner;
        _locks = locks;
        _audit = audit;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _stopping = lifetime?.ApplicationStopping.Register(CancelAll);
    }

    /// <summary>
    /// Validates capacity, takes the locks of all containers (all-or-nothing), writes the audit record and starts the job.
    /// Nothing is started when a container is busy or the audit log cannot be written.
    /// </summary>
    public JobStartResult StartJob(JobRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Containers.Count == 0)
        {
            return new JobStartResult(null, "A job needs at least one container.", null, null, null);
        }

        var jobId = Guid.NewGuid().ToString("N");
        var now = _time.GetUtcNow();

        lock (_gate)
        {
            Evict(now);
            if (_jobs.Count(j => j.Status == JobStatus.Running) >= MaxJobs)
            {
                return new JobStartResult(null, $"Too many running jobs ({MaxJobs}).", "Wait for a job to finish (get_job_status).", null, null);
            }
        }

        var acquired = _locks.TryAcquireAll(request.Containers, jobId);
        if (acquired.Lease is null)
        {
            return new JobStartResult(
                null,
                $"Container '{acquired.BusyContainer}' is busy with job {acquired.BusyOwner}.",
                $"Poll get_job_status with jobId {acquired.BusyOwner}, then retry.",
                acquired.BusyContainer,
                acquired.BusyOwner);
        }

        try
        {
            _audit.Write(new AuditEntry(request.Operation, request.Containers, "started", jobId, request.PlanId, request.SelectionMethod));
        }
        catch (AuditException ex)
        {
            acquired.Lease.Dispose();
            return new JobStartResult(null, ex.Message, "Fix the audit folder permissions (%LOCALAPPDATA%\\bc-dockyard\\audit) and retry.", null, null);
        }

        var job = new Job
        {
            JobId = jobId,
            Request = request,
            StartedUtc = now,
            Steps = request.Containers.Select(c => new JobStep { Container = c }).ToList(),
            Cancellation = new CancellationTokenSource(),
        };

        lock (_gate)
        {
            _jobs.Add(job);
        }

        // Independent of the MCP request: its own token and the job timeout.
        job.Task = Task.Run(() => RunJobAsync(job, acquired.Lease));
        return new JobStartResult(Snapshot(job), null, null, null, null);
    }

    public JobInfo? Get(string jobId)
    {
        lock (_gate)
        {
            var job = _jobs.FirstOrDefault(j => string.Equals(j.JobId, jobId, StringComparison.Ordinal));
            return job is null ? null : Snapshot(job);
        }
    }

    /// <summary>All jobs, newest first, without per-step results.</summary>
    public IReadOnlyList<JobInfo> List()
    {
        lock (_gate)
        {
            return _jobs.OrderByDescending(j => j.StartedUtc).Select(Snapshot).ToList();
        }
    }

    /// <summary>Waits for a job to end (tests and shutdown).</summary>
    public async Task WaitAsync(string jobId, CancellationToken cancellationToken)
    {
        Task? task;
        lock (_gate)
        {
            task = _jobs.FirstOrDefault(j => j.JobId == jobId)?.Task;
        }

        if (task is not null)
        {
            await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Cancels every running job; their child processes are killed by the runner.</summary>
    public void CancelAll()
    {
        List<Job> running;
        lock (_gate)
        {
            running = _jobs.Where(j => j.Status == JobStatus.Running).ToList();
        }

        foreach (var job in running)
        {
            try
            {
                job.Cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>Cancels every running job and waits (bounded) until the runner has killed their child processes.</summary>
    public async Task CancelAllAndWaitAsync(TimeSpan grace)
    {
        CancelAll();
        List<Task> tasks;
        lock (_gate)
        {
            tasks = _jobs.Where(j => j.Task is not null).Select(j => j.Task!).ToList();
        }

        try
        {
            await Task.WhenAll(tasks).WaitAsync(grace).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            _logger.LogWarning("Running jobs did not finish within {Grace} of shutdown.", grace);
        }
    }

    public void Dispose()
    {
        _stopping?.Dispose();
        CancelAll();
    }

    private async Task RunJobAsync(Job job, IDisposable lease)
    {
        using (lease)
        {
            var timedOut = false;
            try
            {
                // job.Cancellation = shutdown / explicit cancel; the linked token adds the job timeout.
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(job.Cancellation.Token);
                deadline.CancelAfter(_options.JobTimeout);
                foreach (var step in job.Steps)
                {
                    if (deadline.IsCancellationRequested)
                    {
                        break;
                    }

                    await RunStepAsync(job, step, deadline.Token).ConfigureAwait(false);
                }

                timedOut = deadline.IsCancellationRequested && !job.Cancellation.IsCancellationRequested;
            }
            catch (Exception ex)
            {
                // Never let a job crash the server: record the failure.
                _logger.LogError(ex, "Job {JobId} crashed", job.JobId);
                job.Error = "Internal error while running the job: " + Redactor.RedactText(ex.GetType().Name);
            }

            Finish(job, timedOut);
        }
    }

    private async Task RunStepAsync(Job job, JobStep step, CancellationToken token)
    {
        step.Status = StepStatus.Running;
        step.StartedUtc = _time.GetUtcNow();

        var parameters = new Dictionary<string, object?>(job.Request.Parameters) { ["Name"] = step.Container };
        PowerShellResult result;
        try
        {
            result = await _runner.RunAsync(job.Request.Operation, parameters, isReadOnly: false, _options.JobTimeout, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            result = new PowerShellResult { Ok = false, Cancelled = true, ErrorMessage = "cancelled" };
        }

        step.FinishedUtc = _time.GetUtcNow();
        step.PsHost = string.IsNullOrEmpty(result.PsHost) ? null : result.PsHost;
        step.FellBack = result.FellBack;
        step.Result = result.Data;

        if (result.Cancelled || result.TimedOut)
        {
            step.Status = StepStatus.Failed;
            step.Error = result.ErrorMessage;
            step.Hint = result.Hint;
            job.LogTail = result.LogTail;
            return;
        }

        if (!result.Ok)
        {
            step.Status = StepStatus.Failed;
            step.Error = result.ErrorMessage;
            step.Hint = result.Hint;
            job.LogTail = result.LogTail;
            return;
        }

        // An apply result with ok = false is a normal success envelope from the runner, but it is a failed step here
        // (isError semantics), with partial progress kept (plan section 6.4, D21).
        var apply = ApplyResult.Interpret(result.Data);
        step.DoneItems = apply.Done;
        if (apply.Failed)
        {
            step.Status = StepStatus.Failed;
            step.Error = apply.Error;
            step.Hint = "See result.perApp for what ran and what did not. App data is never deleted; run the preview again before retrying.";
            job.LogTail = result.LogTail;
        }
        else
        {
            step.Status = StepStatus.Succeeded;
        }
    }

    private void Finish(Job job, bool timedOut)
    {
        string status;
        var succeeded = job.Steps.Count(s => s.Status == StepStatus.Succeeded);
        var failed = job.Steps.Count(s => s.Status == StepStatus.Failed);

        foreach (var step in job.Steps.Where(s => s.Status is StepStatus.Pending or StepStatus.Running))
        {
            step.Status = StepStatus.NotRun;
        }

        if (job.Error is not null)
        {
            status = JobStatus.Failed;
        }
        else if (timedOut)
        {
            status = JobStatus.TimedOut;
            job.Error = $"The job timed out after {_options.JobTimeout.TotalSeconds:0} s.";
            job.Hint = "Raise BCDOCKYARD_JOB_TIMEOUT_SECONDS if the operation legitimately needs longer.";
        }
        else if (job.Cancellation.IsCancellationRequested)
        {
            status = JobStatus.Cancelled;
            job.Error = "The job was cancelled (server shutting down).";
        }
        else if (failed > 0)
        {
            status = JobStatus.Failed;
            var first = job.Steps.First(s => s.Status == StepStatus.Failed);
            job.Error = job.Steps.Count == 1
                ? first.Error
                : $"{failed} of {job.Steps.Count} container(s) failed; first: {first.Container}: {first.Error}";
            job.Hint = first.Hint;
        }
        else
        {
            status = JobStatus.Succeeded;
        }

        // Some work succeeded: another container finished, or an apply result made progress before it failed.
        job.PartiallySucceeded = status != JobStatus.Succeeded && (succeeded > 0 || job.Steps.Any(s => s.DoneItems > 0));
        job.Result = job.Steps.Count == 1 ? job.Steps[0].Result : null;

        lock (_gate)
        {
            job.Status = status;
            job.FinishedUtc = _time.GetUtcNow();
        }

        try
        {
            _audit.Write(new AuditEntry(
                job.Request.Operation,
                job.Request.Containers,
                status,
                job.JobId,
                job.Request.PlanId,
                job.Request.SelectionMethod,
                job.Error));
        }
        catch (AuditException ex)
        {
            _logger.LogError("{Message}", ex.Message);
        }

        _logger.LogInformation("Job {JobId} ({Operation}) finished: {Status}", job.JobId, job.Request.Operation, status);
    }

    private JobInfo Snapshot(Job job)
    {
        var now = _time.GetUtcNow();
        var end = job.FinishedUtc ?? now;
        return new JobInfo(
            job.JobId,
            job.Request.Operation,
            job.Request.Containers,
            job.Status,
            job.StartedUtc,
            job.FinishedUtc,
            Math.Round((end - job.StartedUtc).TotalSeconds, 1),
            job.PartiallySucceeded,
            job.Steps.Select(s => new JobStepInfo(s.Container, s.Status, s.StartedUtc, s.FinishedUtc, s.Result, s.Error, s.Hint, s.PsHost, s.FellBack)).ToList(),
            job.Result,
            job.Error,
            job.Hint,
            job.LogTail.TakeLast(20).ToList());
    }

    // Keeps at most MaxJobs: drops finished jobs older than 24 h, then the oldest finished jobs.
    private void Evict(DateTimeOffset now)
    {
        _jobs.RemoveAll(j => j.Status != JobStatus.Running && j.FinishedUtc is { } f && now - f > FinishedRetention);
        while (_jobs.Count >= MaxJobs)
        {
            var victim = _jobs.Where(j => j.Status != JobStatus.Running).OrderBy(j => j.FinishedUtc).FirstOrDefault();
            if (victim is null)
            {
                break;
            }

            _jobs.Remove(victim);
        }
    }
}

/// <summary>Reads the apply result shape of the PowerShell module (plan section 5.4: ok, done, failed, perApp[].error).</summary>
public static class ApplyResult
{
    public sealed record Interpretation(bool Failed, int Done, string? Error);

    public static Interpretation Interpret(JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } obj ||
            !obj.TryGetProperty("ok", out var ok) ||
            ok.ValueKind != JsonValueKind.False)
        {
            return new Interpretation(false, 0, null);
        }

        var done = obj.TryGetProperty("done", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetInt32(out var n) ? n : 0;
        var failedApps = new List<string>();
        if (obj.TryGetProperty("perApp", out var perApp) && perApp.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in perApp.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty("outcome", out var outcome) && outcome.GetString() == "failed")
                {
                    var name = item.TryGetProperty("name", out var nm) ? nm.GetString() : "app";
                    var error = item.TryGetProperty("error", out var er) ? er.GetString() : null;
                    failedApps.Add(string.IsNullOrWhiteSpace(error) ? $"{name} failed" : $"{name}: {error}");
                }
            }
        }

        var message = failedApps.Count > 0
            ? $"{failedApps.Count} app step(s) failed; first: {failedApps[0]}"
            : "The operation reported ok = false (for example superseded versions could not be unpublished).";
        return new Interpretation(true, done, Redactor.RedactText(message));
    }
}
