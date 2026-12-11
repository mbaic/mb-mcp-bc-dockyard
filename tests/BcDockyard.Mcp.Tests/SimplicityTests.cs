using System.Text.Json;
using BcDockyard.Mcp.Jobs;
using BcDockyard.Mcp.Tests.Support;
using BcDockyard.Mcp.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BcDockyard.Mcp.Tests;

/// <summary>The simplicity pass: no userChoice, short descriptions, a readable summary first, jobs that wait for fast results.</summary>
public class SimplicityTests
{
    private static string Details(CallToolResult result) => ((TextContentBlock)result.Content.Last()).Text;

    private static string Summary(CallToolResult result) => ((TextContentBlock)result.Content[0]).Text;

    private static async Task<string> NewSelectionAsync(ServerHarness server) =>
        JsonDocument.Parse(Details(await server.Client.CallToolAsync("list_containers"))).RootElement.GetProperty("selectionId").GetString()!;

    [PowerShellFact]
    public async Task No_tool_has_a_userChoice_parameter_and_descriptions_stay_short()
    {
        await using var server = await ServerHarness.StartAsync("list");

        var tools = await server.Client.ListToolsAsync();

        Assert.Equal(14, tools.Count);
        foreach (var tool in tools)
        {
            var properties = tool.JsonSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();
            Assert.DoesNotContain("userChoice", properties);
            Assert.DoesNotContain("userChoice", tool.Description);
            Assert.True(tool.Description.Length <= 420, $"{tool.Name}: description has {tool.Description.Length} characters");
        }

        Assert.DoesNotContain("userChoice", server.Client.ServerInstructions!);
    }

    [PowerShellFact]
    public async Task List_containers_starts_with_the_numbered_list_for_the_user()
    {
        await using var server = await ServerHarness.StartAsync("list");

        var result = await server.Client.CallToolAsync("list_containers");

        var lines = Summary(result).Split('\n');
        Assert.StartsWith("1. bc-a - running, BC 27.1 (w1)", lines[0]);
        Assert.StartsWith("2. bc-b - running", lines[1]);
        Assert.StartsWith("{", Details(result));
        Assert.Equal("chat", JsonDocument.Parse(Details(result)).RootElement.GetProperty("selectBy").GetString());
        Assert.Contains("Ask the user", Summary(result));
    }

    [PowerShellFact]
    public async Task List_containers_says_form_when_the_client_can_show_forms_so_the_agent_does_not_ask_too()
    {
        var options = new McpClientOptions
        {
            Handlers = new McpClientHandlers { ElicitationHandler = (_, _) => ValueTask.FromResult(new ElicitResult { Action = "cancel" }) },
        };
        await using var server = await ServerHarness.StartAsync("list", clientOptions: options);

        var result = await server.Client.CallToolAsync("list_containers");

        Assert.Equal("form", JsonDocument.Parse(Details(result)).RootElement.GetProperty("selectBy").GetString());
        Assert.Contains("do not ask in chat", Summary(result));
    }

    [PowerShellFact]
    public async Task A_fast_job_returns_its_result_in_the_same_call()
    {
        await using var server = await ServerHarness.StartAsync("list", v => v["BCDOCKYARD_TESTONLY_JOB_WAIT_SECONDS"] = "30");
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("stop_container", new Dictionary<string, object?> { ["selectionId"] = id, ["container"] = "bc-a" });

        Assert.NotEqual(true, result.IsError);
        var summary = Summary(result).Split('\n');
        Assert.StartsWith("Stop: succeeded after ", summary[0]);
        Assert.Equal("bc-a: done", summary[1]);
        var job = JsonDocument.Parse(Details(result)).RootElement;
        Assert.Equal("succeeded", job.GetProperty("status").GetString());
        Assert.False(job.TryGetProperty("pollWith", out _)); // nothing to poll
    }

    [PowerShellFact]
    public async Task A_slow_job_returns_a_jobId_after_the_wait()
    {
        await using var server = await ServerHarness.StartAsync("jobsleep", v => v["BCDOCKYARD_TESTONLY_JOB_WAIT_SECONDS"] = "1");
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("restart_container", new Dictionary<string, object?> { ["selectionId"] = id, ["container"] = "bc-a" });

        var job = JsonDocument.Parse(Details(result)).RootElement;
        Assert.Equal("running", job.GetProperty("status").GetString());
        Assert.Equal("get_job_status", job.GetProperty("pollWith").GetString());
        Assert.Contains("still running", Summary(result));
        Assert.Contains(job.GetProperty("jobId").GetString()!, Summary(result));
    }

    [PowerShellFact]
    public async Task Get_job_status_waits_for_a_running_job_instead_of_returning_at_once()
    {
        await using var server = await ServerHarness.StartAsync("jobsleep", v => v["BCDOCKYARD_TESTONLY_JOB_WAIT_SECONDS"] = "2");
        var id = await NewSelectionAsync(server);
        var started = JsonDocument.Parse(Details(await server.Client.CallToolAsync("restart_container", new Dictionary<string, object?> { ["selectionId"] = id, ["container"] = "bc-a" }))).RootElement;
        var jobId = started.GetProperty("jobId").GetString()!;

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var status = await server.Client.CallToolAsync("get_job_status", new Dictionary<string, object?> { ["jobId"] = jobId });
        watch.Stop();

        Assert.Equal("running", JsonDocument.Parse(Details(status)).RootElement.GetProperty("status").GetString());
        Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(1.5), $"get_job_status returned after {watch.Elapsed.TotalSeconds:0.0} s; it should wait for the job.");
    }

    [PowerShellFact]
    public async Task A_preview_starts_with_the_plan_summary_and_the_confirmation_reminder()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("preview_uninstall_apps", new Dictionary<string, object?>
        {
            ["selectionId"] = id,
            ["container"] = "bc-a",
            ["appIds"] = new[] { "aaaaaaaa-0000-0000-0000-000000000001" },
        });

        Assert.StartsWith("Container 'bc-a', tenant 'default': uninstall 1 app(s).", Summary(result));
        Assert.Contains("Nothing has been changed yet", Summary(result));
        Assert.Contains("uninstall_apps", Summary(result));
    }

    [Fact]
    public void Job_summaries_describe_restart_stop_and_app_steps_in_plain_words()
    {
        JobInfo Job(string operation, string status, params JobStepInfo[] steps) =>
            new("0123456789abcdef0123456789abcdef", operation, steps.Select(s => s.Container).ToList(), status, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 12.4, false, steps, null, null, null, Array.Empty<string>());
        JobStepInfo Step(string container, string status, string? result = null, string? error = null) =>
            new(container, status, null, null, result is null ? null : JsonDocument.Parse(result).RootElement.Clone(), error, null);

        var stop = Summaries.ForJob(Job("stop_container", "succeeded", Step("a", "succeeded", "{\"action\":\"stopped\"}"), Step("b", "succeeded", "{\"action\":\"none\"}")));
        var restart = Summaries.ForJob(Job("restart_container", "succeeded", Step("a", "succeeded", "{\"action\":\"started\",\"previousState\":\"exited\"}")));
        var failed = Summaries.ForJob(Job("restart_container", "failed", Step("a", "failed", error: "boom"), Step("b", "notRun")));
        var apps = Summaries.ForJob(Job("uninstall_apps", "succeeded", Step("a", "succeeded", "{\"perApp\":[{\"outcome\":\"done\"},{\"outcome\":\"done\"},{\"outcome\":\"skipped\"}]}")));

        Assert.Contains("a: stopped", stop);
        Assert.Contains("b: already stopped, nothing to do", stop);
        Assert.Contains("a: started (was exited)", restart);
        Assert.Contains("a: FAILED - boom", failed);
        Assert.Contains("b: not run", failed);
        Assert.Contains("a: 2 of 3 uninstall/unpublish steps done, 1 skipped", apps);
        Assert.StartsWith("App uninstall: succeeded after 12 s.", apps);
    }

    [Fact]
    public void Container_lines_describe_the_data_of_each_tool()
    {
        JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

        Assert.Equal("running, BC 27.1 (w1), CPU 2.5%, memory 1.2GiB / 8GiB", Summaries.Describe("get_container_status", J("{\"state\":\"running\",\"bcVersion\":\"27.1\",\"country\":\"w1\",\"cpuPercent\":2.5,\"memoryUsage\":\"1.2GiB / 8GiB\"}")));
        Assert.Equal("exited, BC 27.1 (w1)", Summaries.Describe("get_container_status", J("{\"state\":\"exited\",\"bcVersion\":\"27.1\",\"country\":\"w1\",\"cpuPercent\":null}")));
        Assert.Equal("100 log line(s)", Summaries.Describe("get_container_logs", J("{\"lines\":100,\"truncated\":false}")));
        Assert.Equal("no error events", Summaries.Describe("get_event_log_errors", J("[]")));
        Assert.Equal("3 error event(s), newest first", Summaries.Describe("get_event_log_errors", J("[{},{},{}]")));
        Assert.Equal("2 app(s), 1 installed", Summaries.Describe("list_apps", J("[{\"isInstalled\":true},{\"isInstalled\":false}]")));
        Assert.Equal("https://bcdev:443, API services on", Summaries.Describe("get_api_access_info", J("{\"protocol\":\"https\",\"hostName\":\"bcdev\",\"port\":443,\"apiServicesEnabled\":true}")));
        Assert.Equal(string.Empty, Summaries.CountLine(1, Array.Empty<string>()));
    }
}
