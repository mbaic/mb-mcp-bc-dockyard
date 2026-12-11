using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BcDockyard.Mcp.Tests.Support;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BcDockyard.Mcp.Tests;

/// <summary>Phase 5: restart_container, stop_container, get_job_status and list_jobs over stdio.</summary>
public class JobToolsSmokeTests
{
    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content.Last()).Text;

    private static async Task<string> NewSelectionAsync(ServerHarness server) =>
        JsonDocument.Parse(Text(await server.Client.CallToolAsync("list_containers"))).RootElement.GetProperty("selectionId").GetString()!;

    private static Dictionary<string, object?> Args(string selectionId, string? container = null)
    {
        var args = new Dictionary<string, object?> { ["selectionId"] = selectionId };
        if (container is not null)
        {
            args["container"] = container;
        }

        return args;
    }

    private static async Task<JsonElement> WaitForJobAsync(ServerHarness server, string jobId, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(60));
        while (true)
        {
            var result = await server.Client.CallToolAsync("get_job_status", new Dictionary<string, object?> { ["jobId"] = jobId });
            Assert.NotEqual(true, result.IsError);
            var job = JsonDocument.Parse(Text(result)).RootElement.Clone();
            if (job.GetProperty("status").GetString() != "running")
            {
                return job;
            }

            Assert.True(DateTime.UtcNow < deadline, "the job did not finish in time");
            await Task.Delay(200);
        }
    }

    [PowerShellFact]
    public async Task State_changing_tools_still_need_the_list_and_the_users_choice()
    {
        // D53: only read-only tools may skip list_containers. A container the user named is not enough here.
        await using var server = await ServerHarness.StartAsync("list");

        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
        {
            ("restart_container", new() { ["container"] = "bc-a" }),
            ("stop_container", new() { ["container"] = "bc-a" }),
            ("preview_uninstall_apps", new() { ["container"] = "bc-a", ["appIds"] = new[] { "11111111-2222-3333-4444-555555555555" } }),
            ("preview_install_apps", new() { ["container"] = "bc-a", ["folderPath"] = "C:\\Apps" }),
        })
        {
            var result = await server.Client.CallToolAsync(tool, args);

            Assert.True(result.IsError, tool);
            Assert.Contains("selectionId", Text(result));
        }
    }

    [PowerShellFact]
    public async Task Stopping_a_container_starts_a_job_that_is_audited()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var started = await server.Client.CallToolAsync("stop_container", Args(id, "bc-b"));

        Assert.NotEqual(true, started.IsError);
        var start = JsonDocument.Parse(Text(started)).RootElement;
        Assert.Equal("running", start.GetProperty("status").GetString());
        Assert.Equal("stop_container", start.GetProperty("operation").GetString());
        Assert.Equal("get_job_status", start.GetProperty("pollWith").GetString());
        Assert.Equal(new[] { "bc-b" }, start.GetProperty("containers").EnumerateArray().Select(c => c.GetString()));
        var jobId = start.GetProperty("jobId").GetString()!;

        var job = await WaitForJobAsync(server, jobId);

        Assert.Equal("succeeded", job.GetProperty("status").GetString());
        Assert.False(job.GetProperty("partiallySucceeded").GetBoolean());
        var steps = job.GetProperty("steps").EnumerateArray().ToList();
        Assert.Equal(new[] { "bc-b" }, steps.Select(s => s.GetProperty("container").GetString()));
        Assert.All(steps, s => Assert.Equal("succeeded", s.GetProperty("status").GetString()));
        Assert.Equal("stop_container", steps[0].GetProperty("result").GetProperty("operation").GetString());
        Assert.False(steps[0].TryGetProperty("psHost", out _));

        // One "started" and one "succeeded" audit entry, with the selection method.
        var audit = TestPaths.ReadAllLinesShared(Directory.GetFiles(Path.Combine(server.DataPath, "audit"), "audit-*.jsonl").Single());
        Assert.Equal(2, audit.Length);
        Assert.Contains("\"outcome\":\"started\"", audit[0]);
        Assert.Contains("\"outcome\":\"succeeded\"", audit[1]);
        Assert.Contains("\"tool\":\"stop_container\"", audit[0]);
        Assert.Contains("\"selectionMethod\":\"Snapshot\"", audit[0]);
        Assert.Contains(jobId, audit[1]);
    }

    [PowerShellFact]
    public async Task Restart_runs_as_a_job_with_the_restart_operation()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var started = await server.Client.CallToolAsync("restart_container", Args(id, "bc-a"));

        var start = JsonDocument.Parse(Text(started)).RootElement;
        var job = await WaitForJobAsync(server, start.GetProperty("jobId").GetString()!);
        Assert.Equal("succeeded", job.GetProperty("status").GetString());
        Assert.Equal("restart_container", job.GetProperty("operation").GetString());
        Assert.Equal(1, job.GetProperty("steps").GetArrayLength());
    }

    [PowerShellFact]
    public async Task A_failed_container_makes_the_job_failed()
    {
        await using var server = await ServerHarness.StartAsync("mixed");
        var id = await NewSelectionAsync(server);

        var started = await server.Client.CallToolAsync("restart_container", Args(id, "bc-b"));
        var job = await WaitForJobAsync(server, JsonDocument.Parse(Text(started)).RootElement.GetProperty("jobId").GetString()!);

        Assert.Equal("failed", job.GetProperty("status").GetString());
        Assert.False(job.GetProperty("partiallySucceeded").GetBoolean());
        var steps = job.GetProperty("steps").EnumerateArray().ToList();
        Assert.Equal("failed", steps.Single().GetProperty("status").GetString());
        Assert.Contains("failed for bc-b", steps[0].GetProperty("error").GetString());
    }

    [PowerShellFact]
    public async Task Selection_is_enforced_on_both_tools_and_nothing_runs()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        foreach (var tool in new[] { "restart_container", "stop_container" })
        {
            var noSelection = await server.Client.CallToolAsync(tool, new Dictionary<string, object?> { ["container"] = "bc-a" });
            var unknownId = await server.Client.CallToolAsync(tool, Args("0123456789abcdef0123456789abcdef", "bc-a"));
            var outside = await server.Client.CallToolAsync(tool, Args(id, "bc-zzz"));
            var neither = await server.Client.CallToolAsync(tool, Args(id));

            Assert.All(new[] { noSelection, unknownId, outside, neither }, r => Assert.True(r.IsError, tool));
            Assert.Contains("list_containers", Text(noSelection));
            Assert.Contains("not in the list", Text(outside));
        }

        var jobs = JsonDocument.Parse(Text(await server.Client.CallToolAsync("list_jobs"))).RootElement;
        Assert.Equal(0, jobs.GetProperty("jobs").GetArrayLength()); // nothing was started
        Assert.False(Directory.Exists(Path.Combine(server.DataPath, "audit"))); // and nothing was audited
    }

    [PowerShellFact]
    public async Task Elicitation_decline_cancels_and_starts_no_job()
    {
        var options = new McpClientOptions
        {
            Handlers = new McpClientHandlers { ElicitationHandler = (_, _) => ValueTask.FromResult(new ElicitResult { Action = "cancel" }) },
        };
        await using var server = await ServerHarness.StartAsync("list", clientOptions: options);
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("stop_container", new Dictionary<string, object?> { ["selectionId"] = id, ["container"] = "bc-a" });

        Assert.NotEqual(true, result.IsError);
        Assert.True(JsonDocument.Parse(Text(result)).RootElement.GetProperty("cancelled").GetBoolean());
        var jobs = JsonDocument.Parse(Text(await server.Client.CallToolAsync("list_jobs"))).RootElement;
        Assert.Equal(0, jobs.GetProperty("jobs").GetArrayLength());
    }

    [PowerShellFact]
    public async Task Elicitation_is_recorded_as_the_selection_method()
    {
        var options = new McpClientOptions
        {
            Handlers = new McpClientHandlers
            {
                ElicitationHandler = (_, _) => ValueTask.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement> { ["containers"] = JsonSerializer.SerializeToElement(new[] { "bc-a" }) },
                }),
            },
        };
        await using var server = await ServerHarness.StartAsync("list", clientOptions: options);
        var id = await NewSelectionAsync(server);

        var started = await server.Client.CallToolAsync("stop_container", new Dictionary<string, object?> { ["selectionId"] = id, ["container"] = "bc-b" });
        var job = await WaitForJobAsync(server, JsonDocument.Parse(Text(started)).RootElement.GetProperty("jobId").GetString()!);

        Assert.Equal(new[] { "bc-a" }, job.GetProperty("containers").EnumerateArray().Select(c => c.GetString())); // the user's answer wins
        var audit = TestPaths.ReadAllTextShared(Directory.GetFiles(Path.Combine(server.DataPath, "audit")).Single());
        Assert.Contains("\"selectionMethod\":\"Elicitation\"", audit);
    }

    [PowerShellFact]
    public async Task A_busy_container_rejects_a_second_job_with_the_first_job_id_and_nothing_else_runs()
    {
        var pidFile = Path.Combine(TestPaths.NewTempDirectory(), "pids.txt");
        await using var server = await ServerHarness.StartAsync("jobsleep", v => v["BCD_PIDFILE"] = pidFile);
        var id = await NewSelectionAsync(server);

        var first = await server.Client.CallToolAsync("restart_container", Args(id, "bc-a"));
        var firstJob = JsonDocument.Parse(Text(first)).RootElement.GetProperty("jobId").GetString()!;

        var second = await server.Client.CallToolAsync("stop_container", Args(await NewSelectionAsync(server), "bc-a"));

        Assert.True(second.IsError);
        Assert.Contains("'bc-a' is busy", Text(second));
        Assert.Contains(firstJob, Text(second));
        var jobs = JsonDocument.Parse(Text(await server.Client.CallToolAsync("list_jobs"))).RootElement.GetProperty("jobs");
        Assert.Equal(1, jobs.GetArrayLength()); // the second call started nothing
        Assert.Equal("running", jobs[0].GetProperty("status").GetString());
    }

    [PowerShellFact]
    public async Task A_selectionId_works_once_for_a_state_changing_tool_and_stays_valid_for_a_read_only_one()
    {
        // N3: one list, one choice, one state change.
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var first = await server.Client.CallToolAsync("stop_container", Args(id, "bc-a"));
        var second = await server.Client.CallToolAsync("stop_container", Args(id, "bc-b"));
        var readOnlyId = await NewSelectionAsync(server);
        var statusOne = await server.Client.CallToolAsync("get_container_status", new Dictionary<string, object?> { ["selectionId"] = readOnlyId, ["containers"] = new[] { "bc-a" } });
        var statusTwo = await server.Client.CallToolAsync("get_container_status", new Dictionary<string, object?> { ["selectionId"] = readOnlyId, ["containers"] = new[] { "bc-b" } });

        Assert.NotEqual(true, first.IsError);
        Assert.True(second.IsError);
        Assert.Contains("selectionId is unknown", Text(second));
        Assert.NotEqual(true, statusOne.IsError);
        Assert.NotEqual(true, statusTwo.IsError);
    }

    [PowerShellFact]
    public async Task The_job_timeout_kills_the_child_process()
    {
        var pidFile = Path.Combine(TestPaths.NewTempDirectory(), "pids.txt");
        await using var server = await ServerHarness.StartAsync("jobsleep", v =>
        {
            v["BCD_PIDFILE"] = pidFile;
            v["BCDOCKYARD_JOB_TIMEOUT_SECONDS"] = "3";
        });
        var id = await NewSelectionAsync(server);

        var started = await server.Client.CallToolAsync("restart_container", Args(id, "bc-a"));
        var job = await WaitForJobAsync(server, JsonDocument.Parse(Text(started)).RootElement.GetProperty("jobId").GetString()!);

        Assert.Equal("interrupted", job.GetProperty("status").GetString()); // D62: killed while running, outcome unknown
        Assert.Contains("timed out", job.GetProperty("error").GetString());
        Assert.Contains("outcome unknown", job.GetProperty("error").GetString());
        var steps = job.GetProperty("steps").EnumerateArray().ToList();
        Assert.Equal("interrupted", steps.Single().GetProperty("status").GetString());
        await AssertProcessesGoneAsync(pidFile, expected: 1);
    }

    [PowerShellFact]
    public async Task Closing_stdin_cancels_running_jobs_kills_their_child_processes_and_the_server_exits()
    {
        var pidFile = Path.Combine(TestPaths.NewTempDirectory(), "pids.txt");
        var info = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        info.ArgumentList.Add(ServerHarness.ServerDll);
        foreach (var pair in ServerHarness.Environment("jobsleep", v => v["BCD_PIDFILE"] = pidFile))
        {
            info.Environment[pair.Key] = pair.Value;
        }

        using var process = Process.Start(info)!;
        _ = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        async Task<JsonElement> CallAsync(int id, string method, string @params)
        {
            await process.StandardInput.WriteLineAsync($$"""{"jsonrpc":"2.0","id":{{id}},"method":"{{method}}","params":{{@params}}}""");
            await process.StandardInput.FlushAsync(timeout.Token);
            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync(timeout.Token);
                Assert.NotNull(line);
                var doc = JsonDocument.Parse(line!).RootElement.Clone();
                if (doc.TryGetProperty("id", out var got) && got.GetInt32() == id)
                {
                    return doc;
                }
            }
        }

        await CallAsync(1, "initialize", """{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"raw","version":"1"}}""");
        await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        var list = await CallAsync(2, "tools/call", """{"name":"list_containers","arguments":{}}""");
        var selectionId = JsonDocument.Parse(list.GetProperty("result").GetProperty("content").EnumerateArray().Last().GetProperty("text").GetString()!).RootElement.GetProperty("selectionId").GetString();
        var restart = await CallAsync(3, "tools/call", "{\"name\":\"restart_container\",\"arguments\":{\"selectionId\":\"" + selectionId + "\",\"container\":\"bc-a\"}}");
        Assert.False(restart.GetProperty("result").TryGetProperty("isError", out var e) && e.GetBoolean());

        // Wait until the child is really running, then close stdin.
        for (var i = 0; i < 100 && !(File.Exists(pidFile) && File.ReadAllLines(pidFile).Length > 0); i++)
        {
            await Task.Delay(200);
        }

        Assert.True(File.Exists(pidFile), "the job's child process never started");
        process.StandardInput.Close();
        var exited = process.WaitForExit(TimeSpan.FromSeconds(60));
        if (!exited)
        {
            process.Kill(entireProcessTree: true);
        }

        Assert.True(exited, "the server must exit when stdin closes, even with a job running");
        await AssertProcessesGoneAsync(pidFile, expected: 1);
    }

    private static async Task AssertProcessesGoneAsync(string pidFile, int expected)
    {
        var pids = File.ReadAllLines(pidFile).Where(l => int.TryParse(l, out _)).Select(int.Parse).ToList();
        Assert.Equal(expected, pids.Count);
        foreach (var pid in pids)
        {
            var gone = false;
            for (var i = 0; i < 50 && !gone; i++)
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    gone = p.HasExited;
                }
                catch (ArgumentException)
                {
                    gone = true;
                }

                if (!gone)
                {
                    await Task.Delay(200);
                }
            }

            Assert.True(gone, $"child process {pid} is still running");
        }
    }

    [PowerShellFact]
    public async Task Job_tools_report_unknown_and_malformed_ids_as_error_results()
    {
        await using var server = await ServerHarness.StartAsync("list");

        var unknown = await server.Client.CallToolAsync("get_job_status", new Dictionary<string, object?> { ["jobId"] = new string('a', 32) });
        var malformed = await server.Client.CallToolAsync("get_job_status", new Dictionary<string, object?> { ["jobId"] = "../etc" });
        var missing = await server.Client.CallToolAsync("get_job_status");

        Assert.True(unknown.IsError);
        Assert.Contains("Unknown jobId", Text(unknown));
        Assert.True(malformed.IsError);
        Assert.True(missing.IsError);
        Assert.Contains("list_jobs", Text(missing));
    }

    [PowerShellFact]
    public async Task List_jobs_returns_newest_first_without_step_results()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var first = JsonDocument.Parse(Text(await server.Client.CallToolAsync("stop_container", Args(await NewSelectionAsync(server), "bc-a")))).RootElement.GetProperty("jobId").GetString()!;
        await WaitForJobAsync(server, first);
        var second = JsonDocument.Parse(Text(await server.Client.CallToolAsync("stop_container", Args(await NewSelectionAsync(server), "bc-b")))).RootElement.GetProperty("jobId").GetString()!;
        await WaitForJobAsync(server, second);

        var jobs = JsonDocument.Parse(Text(await server.Client.CallToolAsync("list_jobs"))).RootElement.GetProperty("jobs");

        Assert.Equal(new[] { second, first }, jobs.EnumerateArray().Select(j => j.GetProperty("jobId").GetString()));
        Assert.All(jobs.EnumerateArray(), j => Assert.All(j.GetProperty("steps").EnumerateArray(), s => Assert.False(s.TryGetProperty("result", out var r) && r.ValueKind != JsonValueKind.Null)));
    }
}
