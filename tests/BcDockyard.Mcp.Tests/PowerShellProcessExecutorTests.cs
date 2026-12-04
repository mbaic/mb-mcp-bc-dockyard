using System.Diagnostics;
using System.Text.Json;
using BcDockyard.Mcp.PowerShell;
using BcDockyard.Mcp.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace BcDockyard.Mcp.Tests;

/// <summary>Runs the real child-process path against the fake runner (Fixtures/fake-module). Needs PowerShell 7.</summary>
public class PowerShellProcessExecutorTests
{
    private static PowerShellHost Host => new(PowerShellHost.PwshKind, TestPaths.Pwsh!, "7.6.0");

    private static (PowerShellProcessExecutor Executor, string TempDir) Create(int maxParallel = 2)
    {
        var temp = TestPaths.NewTempDirectory();
        var options = TestPaths.Options(v => v["BCDOCKYARD_MAX_PARALLEL"] = maxParallel.ToString());
        return (new PowerShellProcessExecutor(options, NullLogger<PowerShellProcessExecutor>.Instance, temp), temp);
    }

    private static Task<PowerShellResult> Run(PowerShellProcessExecutor executor, string scenario, TimeSpan? timeout = null, CancellationToken ct = default, Dictionary<string, object?>? extra = null)
    {
        var parameters = new Dictionary<string, object?> { ["Scenario"] = scenario };
        if (extra is not null)
        {
            foreach (var pair in extra)
            {
                parameters[pair.Key] = pair.Value;
            }
        }

        return executor.ExecuteAsync(Host, "list_containers", parameters, timeout ?? TimeSpan.FromSeconds(60), ct);
    }

    [PwshFact]
    public async Task The_request_reaches_the_runner_on_stdin_and_the_result_is_parsed()
    {
        var (executor, temp) = Create();

        var result = await Run(executor, "echo", extra: new() { ["Name"] = "bc-ä€", ["Count"] = 3, ["Flag"] = true });

        Assert.True(result.Ok, result.ErrorMessage);
        var data = result.Data!.Value;
        Assert.Equal("list_containers", data.GetProperty("operation").GetString());
        Assert.Equal("bc-ä€", data.GetProperty("parameters").GetProperty("Name").GetString());
        Assert.Equal(3, data.GetProperty("parameters").GetProperty("Count").GetInt32());
        Assert.Contains("fake warning", result.Warnings);
        Assert.Empty(Directory.GetFiles(temp)); // temp result file deleted
    }

    [PwshFact]
    public async Task Arrays_with_zero_one_and_many_elements_stay_arrays()
    {
        var (executor, _) = Create();

        var empty = await Run(executor, "empty");
        var one = await Run(executor, "noise");
        var many = await Run(executor, "list");

        Assert.Equal(0, empty.Data!.Value.GetArrayLength());
        Assert.Equal(1, one.Data!.Value.GetArrayLength());
        Assert.Equal(2, many.Data!.Value.GetArrayLength());
    }

    [PwshFact]
    public async Task Noise_on_stdout_and_stderr_is_bounded_and_does_not_disturb_the_result()
    {
        var (executor, _) = Create();

        var result = await Run(executor, "noise");

        Assert.True(result.Ok, result.ErrorMessage);
        Assert.True(result.LogTail.Count <= PowerShellProcessExecutor.TailLinesInResult);
        Assert.NotEmpty(result.LogTail);
        Assert.All(result.LogTail, line => Assert.True(line.Length <= PowerShellProcessExecutor.MaxLogLineLength));
    }

    [PwshFact]
    public async Task A_handled_failure_carries_message_type_and_hint_redacted()
    {
        var (executor, _) = Create();

        var result = await Run(executor, "fail");

        Assert.False(result.Ok);
        Assert.Equal("InvalidOperationException", result.ErrorType);
        Assert.Equal("Try again later.", result.Hint);
        Assert.DoesNotContain("hunter2", result.ErrorMessage);
        Assert.Contains("boom", result.ErrorMessage);
    }

    [PwshFact]
    public async Task Secrets_in_data_are_redacted()
    {
        var (executor, _) = Create();

        var result = await Run(executor, "secret");

        Assert.True(result.Ok);
        Assert.DoesNotContain("hunter2", result.Data!.Value.GetRawText());
    }

    [PwshFact]
    public async Task A_missing_result_file_is_a_runner_failure_with_the_redacted_log_tail()
    {
        var (executor, _) = Create();

        var result = await Run(executor, "nofile");

        Assert.False(result.Ok);
        Assert.Contains("exit code 7", result.ErrorMessage);
        Assert.Contains(result.LogTail, l => l.Contains("about to crash", StringComparison.Ordinal));
        Assert.DoesNotContain(result.LogTail, l => l.Contains("hunter2", StringComparison.Ordinal));
    }

    [PwshFact]
    public async Task An_invalid_result_file_is_a_runner_failure()
    {
        var (executor, _) = Create();

        var result = await Run(executor, "badjson");

        Assert.False(result.Ok);
        Assert.Contains("not valid JSON", result.ErrorMessage);
    }

    [PwshFact]
    public async Task Timeout_kills_the_process_tree_and_reports_it()
    {
        var (executor, temp) = Create();
        var watch = Stopwatch.StartNew();

        var result = await Run(executor, "sleep", TimeSpan.FromSeconds(3));

        watch.Stop();
        Assert.False(result.Ok);
        Assert.True(result.TimedOut);
        Assert.Contains("timed out after 3 s", result.ErrorMessage);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), "the sleeping child must have been killed");
        Assert.Empty(Directory.GetFiles(temp));
    }

    [PwshFact]
    public async Task Cancellation_stops_the_run()
    {
        var (executor, _) = Create();
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromSeconds(2));

        var result = await Run(executor, "sleep", TimeSpan.FromSeconds(60), cts.Token);

        Assert.True(result.Cancelled);
        Assert.False(result.TimedOut);
        Assert.Equal("cancelled", result.ErrorMessage);
    }

    [PwshFact]
    public async Task The_timeout_also_covers_waiting_for_a_free_slot()
    {
        var (executor, _) = Create(maxParallel: 1);
        var blocker = Run(executor, "sleep", TimeSpan.FromSeconds(6));
        await Task.Delay(500);

        var waiting = await Run(executor, "list", TimeSpan.FromSeconds(1));

        Assert.True(waiting.TimedOut);
        await blocker;
    }

    [Fact]
    public async Task A_missing_executable_is_a_failed_result()
    {
        var temp = TestPaths.NewTempDirectory();
        using var executor = new PowerShellProcessExecutor(TestPaths.Options(), NullLogger<PowerShellProcessExecutor>.Instance, temp);
        var host = new PowerShellHost(PowerShellHost.PwshKind, Path.Combine(temp, "no-such-pwsh"), "7.6.0");

        var result = await executor.ExecuteAsync(host, "list_containers", new Dictionary<string, object?>(), TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("Cannot start PowerShell", result.ErrorMessage);
    }

    [Fact]
    public void Log_ring_keeps_the_last_lines_and_cuts_long_ones()
    {
        var ring = new LogRing(200, 500);
        for (var i = 0; i < 1000; i++)
        {
            ring.Add($"line {i} " + new string('x', 800));
        }

        var tail = ring.Snapshot(5);

        Assert.Equal(200, ring.Count);
        Assert.Equal(5, tail.Count);
        Assert.StartsWith("line 999 ", tail[^1]);
        Assert.All(tail, l => Assert.Equal(500, l.Length));
    }
}
