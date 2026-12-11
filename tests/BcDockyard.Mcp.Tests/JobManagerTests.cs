using System.Text.Json;
using BcDockyard.Mcp.Concurrency;
using BcDockyard.Mcp.Jobs;
using BcDockyard.Mcp.PowerShell;
using BcDockyard.Mcp.Security;
using BcDockyard.Mcp.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace BcDockyard.Mcp.Tests;

public class JobManagerTests
{
    private sealed class FakeRunner : IPowerShellRunner
    {
        public List<(string Operation, string Name)> Calls { get; } = new();

        public Func<string, CancellationToken, Task<PowerShellResult>> Behavior { get; set; } = (_, _) => Task.FromResult(new PowerShellResult { Ok = true });

        public int Running;
        public int MaxRunning;

        public async Task<PowerShellResult> RunAsync(string operation, IReadOnlyDictionary<string, object?> parameters, TimeSpan timeout, CancellationToken cancellationToken)
        {
            var name = (string)parameters["Name"]!;
            lock (Calls)
            {
                Calls.Add((operation, name));
            }

            var now = Interlocked.Increment(ref Running);
            InterlockedMax(ref MaxRunning, now);
            try
            {
                return await Behavior(name, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref Running);
            }
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int current;
            while (value > (current = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, current) != current)
            {
            }
        }
    }

    private static (JobManager Jobs, FakeRunner Runner, ContainerLocks Locks, string AuditDir) Create(Action<Dictionary<string, string?>>? configure = null, AuditLog? audit = null)
    {
        var dir = TestPaths.NewTempDirectory();
        var options = TestPaths.Options(configure, dir);
        var runner = new FakeRunner();
        var locks = new ContainerLocks();
        var jobs = new JobManager(options, runner, locks, audit ?? new AuditLog(options.AuditPath), NullLogger<JobManager>.Instance);
        return (jobs, runner, locks, options.AuditPath);
    }

    private static JobRequest Request(string operation, params string[] containers) =>
        new(operation, containers, new Dictionary<string, object?>(), null, "Snapshot");

    private static async Task<JobInfo> Finish(JobManager jobs, JobStartResult started)
    {
        Assert.True(started.Started, started.Error);
        await jobs.WaitAsync(started.Job!.JobId, new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token);
        return jobs.Get(started.Job.JobId)!;
    }

    [Fact]
    public void A_container_held_by_another_server_process_cannot_start_a_job()
    {
        var dir = TestPaths.NewTempDirectory();
        var lockFolder = Path.Combine(dir, "locks");
        var options = TestPaths.Options(null, dir);
        var otherProcess = new ContainerLocks(lockFolder);
        using var held = otherProcess.TryAcquireAll(new[] { "bc-a" }, "job-elsewhere").Lease;
        var jobs = new JobManager(options, new FakeRunner(), new ContainerLocks(lockFolder), new AuditLog(options.AuditPath), NullLogger<JobManager>.Instance);

        var started = jobs.StartJob(Request("restart_container", "bc-a"));

        Assert.False(started.Started);
        Assert.Contains("another bc-dockyard session", started.Error, StringComparison.Ordinal);
        Assert.Equal("bc-a", started.BusyContainer);
        Assert.Null(started.BusyJobId);
        Assert.False(Directory.Exists(options.AuditPath)); // nothing was audited, nothing ran
    }

    [Fact]
    public async Task Containers_run_one_after_another_and_the_job_succeeds()
    {
        var (jobs, runner, _, _) = Create();
        runner.Behavior = async (_, _) =>
        {
            await Task.Delay(30);
            return new PowerShellResult { Ok = true };
        };

        var job = await Finish(jobs, jobs.StartJob(Request("stop_container", "b", "a", "c")));

        Assert.Equal(JobStatus.Succeeded, job.Status);
        Assert.Equal(new[] { "b", "a", "c" }, runner.Calls.Select(c => c.Name));
        Assert.Equal(1, runner.MaxRunning); // never in parallel
        Assert.All(job.Steps, s => Assert.Equal(StepStatus.Succeeded, s.Status));
        Assert.False(job.PartiallySucceeded);
        Assert.NotNull(job.FinishedUtc);
    }

    [Fact]
    public async Task A_failed_container_does_not_stop_the_others_and_the_job_is_partially_succeeded()
    {
        var (jobs, runner, _, _) = Create();
        runner.Behavior = (name, _) => Task.FromResult(name == "b"
            ? PowerShellResult.Failure("restart failed for b", "check docker")
            : new PowerShellResult { Ok = true });

        var job = await Finish(jobs, jobs.StartJob(Request("restart_container", "a", "b", "c")));

        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.True(job.PartiallySucceeded);
        Assert.Equal(new[] { "a", "b", "c" }, runner.Calls.Select(c => c.Name));
        Assert.Equal(new[] { StepStatus.Succeeded, StepStatus.Failed, StepStatus.Succeeded }, job.Steps.Select(s => s.Status));
        Assert.Contains("1 of 3", job.Error);
        Assert.Equal("restart failed for b", job.Steps[1].Error);
        Assert.Equal("check docker", job.Hint);
    }

    [Fact]
    public async Task A_single_failing_container_is_a_plain_failure_not_partial()
    {
        var (jobs, runner, _, _) = Create();
        runner.Behavior = (_, _) => Task.FromResult(PowerShellResult.Failure("nope"));

        var job = await Finish(jobs, jobs.StartJob(Request("stop_container", "a")));

        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.False(job.PartiallySucceeded);
        Assert.Equal("nope", job.Error);
    }

    [Fact]
    public async Task An_apply_result_with_ok_false_is_a_failed_job_with_partial_progress()
    {
        var (jobs, runner, _, _) = Create();
        using var doc = JsonDocument.Parse("""
            { "ok": false, "done": 1, "failed": 1, "notRun": 1,
              "perApp": [ { "name": "One", "outcome": "done", "error": null },
                          { "name": "Two", "outcome": "failed", "error": "sync failed password=hunter2" },
                          { "name": "Three", "outcome": "notRun", "error": null } ] }
            """);
        var data = doc.RootElement.Clone();
        runner.Behavior = (_, _) => Task.FromResult(new PowerShellResult { Ok = true, Data = data });

        var job = await Finish(jobs, jobs.StartJob(Request("uninstall_apps", "bcdev")));

        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.True(job.PartiallySucceeded);
        Assert.Contains("Two: sync failed", job.Error);
        Assert.DoesNotContain("hunter2", job.Error);
        Assert.Equal(JsonValueKind.Object, job.Result!.Value.ValueKind); // perApp stays visible
        Assert.Equal(3, job.Result.Value.GetProperty("perApp").GetArrayLength());
        Assert.NotNull(job.Hint);
    }

    [Fact]
    public async Task An_apply_result_that_failed_before_doing_anything_is_failed_but_not_partial()
    {
        var (jobs, runner, _, _) = Create();
        using var doc = JsonDocument.Parse("""{ "ok": false, "done": 0, "perApp": [ { "name": "One", "outcome": "failed", "error": "boom" } ] }""");
        var data = doc.RootElement.Clone();
        runner.Behavior = (_, _) => Task.FromResult(new PowerShellResult { Ok = true, Data = data });

        var job = await Finish(jobs, jobs.StartJob(Request("install_apps", "bcdev")));

        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.False(job.PartiallySucceeded);
    }

    [Fact]
    public async Task An_apply_result_with_ok_true_succeeds()
    {
        var (jobs, runner, _, _) = Create();
        using var doc = JsonDocument.Parse("""{ "ok": true, "done": 2, "perApp": [] }""");
        var data = doc.RootElement.Clone();
        runner.Behavior = (_, _) => Task.FromResult(new PowerShellResult { Ok = true, Data = data });

        var job = await Finish(jobs, jobs.StartJob(Request("install_apps", "bcdev")));

        Assert.Equal(JobStatus.Succeeded, job.Status);
        Assert.Equal(2, job.Result!.Value.GetProperty("done").GetInt32());
    }

    [Fact]
    public async Task A_second_job_on_a_busy_container_is_rejected_with_the_first_job_id_and_nothing_runs()
    {
        var (jobs, runner, _, _) = Create();
        var release = new TaskCompletionSource();
        runner.Behavior = async (_, _) =>
        {
            await release.Task;
            return new PowerShellResult { Ok = true };
        };

        var first = jobs.StartJob(Request("restart_container", "a"));
        var second = jobs.StartJob(Request("stop_container", "b", "a"));

        Assert.True(first.Started);
        Assert.False(second.Started);
        Assert.Equal("a", second.BusyContainer);
        Assert.Equal(first.Job!.JobId, second.BusyJobId);
        Assert.Contains(first.Job.JobId, second.Hint);
        Assert.Equal(JobStatus.Running, jobs.Get(first.Job.JobId)!.Status);

        release.SetResult();
        await Finish(jobs, first);
        Assert.DoesNotContain(runner.Calls, c => c.Name == "b");

        var third = jobs.StartJob(Request("stop_container", "a")); // lock released
        Assert.True(third.Started);
        await Finish(jobs, third);
    }

    [Fact]
    public async Task Job_timeout_marks_the_job_timedOut_and_unstarted_containers_notRun()
    {
        var (jobs, runner, _, _) = Create(v => v["BCDOCKYARD_JOB_TIMEOUT_SECONDS"] = "1");
        runner.Behavior = async (_, ct) =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                return new PowerShellResult { Ok = true };
            }
            catch (OperationCanceledException)
            {
                return new PowerShellResult { Ok = false, Cancelled = true, ErrorMessage = "cancelled" };
            }
        };

        var job = await Finish(jobs, jobs.StartJob(Request("stop_container", "a", "b")));

        Assert.Equal(JobStatus.TimedOut, job.Status);
        Assert.Equal(StepStatus.Failed, job.Steps[0].Status);
        Assert.Equal(StepStatus.NotRun, job.Steps[1].Status);
        Assert.Contains("timed out", job.Error);
        Assert.Single(runner.Calls);
    }

    [Fact]
    public async Task A_step_killed_while_running_is_interrupted_not_cancelled_and_audited_that_way()
    {
        // D62: the container work may continue after the host side is killed, so the outcome is unknown.
        var (jobs, runner, _, auditDir) = Create();
        runner.Behavior = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => { }, TaskScheduler.Default); // the kill arrives while the step runs
            return new PowerShellResult
            {
                Ok = false,
                Cancelled = true,
                OutcomeUnknown = true,
                ErrorMessage = "interrupted: the operation may still be running inside the container; outcome unknown.",
                Hint = "Do not retry",
            };
        };
        var started = jobs.StartJob(Request("install_apps", "a", "b"));
        await Task.Delay(200);

        jobs.CancelAll();
        var job = await Finish(jobs, started);

        Assert.Equal(JobStatus.Interrupted, job.Status);
        Assert.Equal(StepStatus.Interrupted, job.Steps[0].Status);
        Assert.Equal(StepStatus.NotRun, job.Steps[1].Status);
        Assert.Contains("outcome unknown", job.Error);
        Assert.Equal("Do not retry", job.Hint);
        var lines = TestPaths.ReadAllLinesShared(Directory.GetFiles(auditDir).Single());
        Assert.Contains("\"outcome\":\"interrupted\"", lines[^1]);
    }

    [Fact]
    public async Task Cancelling_all_jobs_marks_them_cancelled()
    {
        var (jobs, runner, _, _) = Create();
        runner.Behavior = async (_, ct) =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                return new PowerShellResult { Ok = true };
            }
            catch (OperationCanceledException)
            {
                return new PowerShellResult { Ok = false, Cancelled = true, ErrorMessage = "cancelled" };
            }
        };
        var started = jobs.StartJob(Request("stop_container", "a", "b"));
        await Task.Delay(200);

        jobs.CancelAll();
        var job = await Finish(jobs, started);

        Assert.Equal(JobStatus.Cancelled, job.Status);
        Assert.Equal(StepStatus.NotRun, job.Steps[1].Status);
    }

    [Fact]
    public async Task The_job_is_independent_of_the_request_token_and_listing_is_newest_first()
    {
        var (jobs, runner, _, _) = Create();
        runner.Behavior = async (_, _) =>
        {
            await Task.Delay(50);
            return new PowerShellResult { Ok = true };
        };

        var first = await Finish(jobs, jobs.StartJob(Request("stop_container", "a")));
        await Task.Delay(20);
        var second = await Finish(jobs, jobs.StartJob(Request("stop_container", "b")));

        var listed = jobs.List();
        Assert.Equal(new[] { second.JobId, first.JobId }, listed.Select(j => j.JobId));
        Assert.Null(jobs.Get("missing"));
    }

    [Fact]
    public async Task Audit_records_start_and_outcome_and_a_broken_audit_log_refuses_the_job()
    {
        var (jobs, runner, _, auditDir) = Create();
        runner.Behavior = (_, _) => Task.FromResult(PowerShellResult.Failure("denied"));
        var request = new JobRequest("uninstall_apps", new[] { "bcdev" }, new Dictionary<string, object?>(), "plan123", "Elicitation");

        var job = await Finish(jobs, jobs.StartJob(request));

        var lines = TestPaths.ReadAllLinesShared(Directory.GetFiles(auditDir).Single());
        Assert.Equal(2, lines.Length);
        Assert.Contains("\"outcome\":\"started\"", lines[0]);
        Assert.Contains("\"planId\":\"plan123\"", lines[0]);
        Assert.Contains("\"selectionMethod\":\"Elicitation\"", lines[0]);
        Assert.Contains("\"outcome\":\"failed\"", lines[1]);
        Assert.Contains(job.JobId, lines[1]);

        var blocker = Path.Combine(TestPaths.NewTempDirectory(), "file");
        File.WriteAllText(blocker, "x");
        var (broken, brokenRunner, locks, _) = Create(audit: new AuditLog(Path.Combine(blocker, "audit")));
        var refused = broken.StartJob(Request("stop_container", "a"));

        Assert.False(refused.Started);
        Assert.Contains("audit log", refused.Error);
        Assert.Empty(brokenRunner.Calls);
        Assert.False(locks.IsLocked("a"));
    }

    [Fact]
    public async Task At_most_50_jobs_are_kept_oldest_finished_first()
    {
        var (jobs, _, _, _) = Create();
        var ids = new List<string>();
        for (var i = 0; i < JobManager.MaxJobs + 5; i++)
        {
            var finished = await Finish(jobs, jobs.StartJob(Request("stop_container", "c" + i)));
            ids.Add(finished.JobId);
        }

        Assert.Equal(JobManager.MaxJobs, jobs.List().Count);
        Assert.Null(jobs.Get(ids[0]));
        Assert.NotNull(jobs.Get(ids[^1]));
    }

    [Fact]
    public void A_job_without_containers_is_rejected()
    {
        var (jobs, _, _, _) = Create();

        var result = jobs.StartJob(Request("stop_container"));

        Assert.False(result.Started);
    }

    [Fact]
    public async Task A_crashing_runner_never_crashes_the_manager()
    {
        var (jobs, runner, locks, _) = Create();
        runner.Behavior = (_, _) => throw new InvalidOperationException("boom password=hunter2");

        var job = await Finish(jobs, jobs.StartJob(Request("stop_container", "a")));

        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.DoesNotContain("hunter2", job.Error);
        Assert.False(locks.IsLocked("a"));
    }
}
