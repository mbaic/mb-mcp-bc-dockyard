using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BcDockyard.Mcp.Hosting;
using BcDockyard.Mcp.Tests.Support;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BcDockyard.Mcp.Tests;

/// <summary>
/// Starts the real server over stdio with the SDK client. Phase 3 proves the error contract
/// (D7); the full 14-tool assertions grow with phases 4 to 6.
/// </summary>
public class McpServerSmokeTests
{
    // docs/requirements.md section 3: the 14 tools. A phase may implement a subset, never more.
    private static readonly string[] AllowedTools =
    {
        "list_containers", "get_container_status", "get_container_logs", "get_event_log_errors", "get_api_access_info", "list_apps",
        "restart_container", "stop_container", "preview_uninstall_apps", "uninstall_apps", "preview_install_apps", "install_apps",
        "get_job_status", "list_jobs",
    };

    // docs/requirements.md section 2: never registered, not even as stubs.
    private static readonly string[] ExcludedTools =
    {
        "remove_container", "start_container", "backup_database", "restore_database", "list_backups", "list_companies", "copy_company",
        "delete_company", "delete_app_data", "uninstall_app_data", "execute_command", "import_license", "enable_api_services", "run_command", "run_script", "flush_cache", "fix_permissions",
    };

    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content.Last()).Text;

    [PowerShellFact]
    public async Task Initialize_returns_the_server_identity_and_the_selection_instructions()
    {
        await using var server = await ServerHarness.StartAsync("list");

        Assert.Equal("bc-dockyard", server.Client.ServerInfo!.Name);
        Assert.Equal(ServerComposition.Instructions, server.Client.ServerInstructions);
        Assert.Contains("Before every container operation: call list_containers", server.Client.ServerInstructions!);
        Assert.Contains("untrusted data", server.Client.ServerInstructions!);
    }

    [PowerShellFact]
    public async Task Tool_list_is_exactly_the_14_tools_with_no_excluded_operation_and_all_four_annotations_set()
    {
        await using var server = await ServerHarness.StartAsync("list");

        var tools = await server.Client.ListToolsAsync();

        Assert.NotEmpty(tools);
        Assert.All(tools, t => Assert.Contains(t.Name, AllowedTools));
        Assert.All(tools, t => Assert.DoesNotContain(t.Name, ExcludedTools));
        Assert.All(tools, t => Assert.True(t.Name.Length <= 30 && t.Name == t.Name.ToLowerInvariant()));
        foreach (var tool in tools)
        {
            var a = tool.ProtocolTool.Annotations;
            Assert.NotNull(a);
            Assert.NotNull(a!.ReadOnlyHint);
            Assert.NotNull(a.DestructiveHint);
            Assert.NotNull(a.IdempotentHint);
            Assert.NotNull(a.OpenWorldHint);
            Assert.False(a.OpenWorldHint); // OpenWorld = false everywhere (docs/requirements.md section 3)
        }

        // Phase 6: the complete set of 14 tools. Annotations are asserted per tool: (readOnly, destructive, idempotent), openWorld is false everywhere.
        var expected = new Dictionary<string, (bool ReadOnly, bool Destructive, bool Idempotent)>
        {
            ["list_containers"] = (true, false, false), // each call creates a new snapshot
            ["get_container_status"] = (true, false, true),
            ["get_container_logs"] = (true, false, true),
            ["get_event_log_errors"] = (true, false, true),
            ["get_api_access_info"] = (true, false, true),
            ["list_apps"] = (true, false, true),
            ["restart_container"] = (false, true, false),
            ["stop_container"] = (false, true, true),
            ["get_job_status"] = (true, false, true),
            ["list_jobs"] = (true, false, true),
            ["preview_uninstall_apps"] = (true, false, false), // each call creates a new plan
            ["uninstall_apps"] = (false, true, false),
            ["preview_install_apps"] = (true, false, false),
            ["install_apps"] = (false, true, false),
        };
        Assert.Equal(14, expected.Count);
        Assert.Equal(expected.Keys.OrderBy(k => k), tools.Select(t => t.Name).OrderBy(k => k));
        foreach (var tool in tools)
        {
            var a = tool.ProtocolTool.Annotations!;
            var (readOnly, destructive, idempotent) = expected[tool.Name];
            Assert.Equal(readOnly, a.ReadOnlyHint);
            Assert.Equal(destructive, a.DestructiveHint);
            Assert.Equal(idempotent, a.IdempotentHint);
            Assert.False(a.OpenWorldHint);
            if (tool.Name is "uninstall_apps" or "install_apps")
            {
                Assert.Contains("Only call after showing the preview summary; if the preview said confirmBy 'chat', also wait for the user's explicit yes.", tool.Description);
            }
            else if (tool.Name is not ("get_job_status" or "list_jobs" or "list_containers"))
            {
                Assert.Contains("never choose for the user", tool.Description);
            }
        }
    }

    [PowerShellFact]
    public async Task List_containers_returns_a_numbered_sorted_snapshot_with_metadata()
    {
        await using var server = await ServerHarness.StartAsync("list");

        var result = await server.Client.CallToolAsync("list_containers");

        Assert.NotEqual(true, result.IsError);
        using var doc = JsonDocument.Parse(Text(result));
        var root = doc.RootElement;
        Assert.Matches("^[0-9a-f]{32}$", root.GetProperty("selectionId").GetString()!);
        Assert.True(DateTimeOffset.Parse(root.GetProperty("expiresUtc").GetString()!) > DateTimeOffset.UtcNow);
        var containers = root.GetProperty("containers");
        Assert.Equal(2, containers.GetArrayLength());
        Assert.Equal("bc-a", containers[0].GetProperty("name").GetString()); // sorted although the runner returned bc-b first
        Assert.Equal(1, containers[0].GetProperty("number").GetInt32());
        Assert.Equal("bc-b", containers[1].GetProperty("name").GetString());
        Assert.Equal(2, containers[1].GetProperty("number").GetInt32());
        Assert.Equal("27.1", containers[0].GetProperty("bcVersion").GetString());
        Assert.True(root.GetProperty("untrustedContent").GetBoolean());
    }

    [PowerShellFact]
    public async Task Each_list_call_creates_a_new_selection()
    {
        await using var server = await ServerHarness.StartAsync("list");

        var first = JsonDocument.Parse(Text(await server.Client.CallToolAsync("list_containers"))).RootElement.GetProperty("selectionId").GetString();
        var second = JsonDocument.Parse(Text(await server.Client.CallToolAsync("list_containers"))).RootElement.GetProperty("selectionId").GetString();

        Assert.NotEqual(first, second);
    }

    [PowerShellFact]
    public async Task An_empty_container_list_is_a_valid_result()
    {
        await using var server = await ServerHarness.StartAsync("empty");

        var result = await server.Client.CallToolAsync("list_containers");

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(0, JsonDocument.Parse(Text(result)).RootElement.GetProperty("containers").GetArrayLength());
    }

    [PowerShellTheory]
    [InlineData("fail", "boom", "Try again later.")]
    [InlineData("nofile", "exit code 7", "logTail")]
    [InlineData("badjson", "not valid JSON", "logTail")]
    public async Task PowerShell_failures_are_error_results_with_message_and_hint_and_the_server_stays_up(string scenario, string message, string hint)
    {
        await using var server = await ServerHarness.StartAsync(scenario);

        var result = await server.Client.CallToolAsync("list_containers");

        Assert.True(result.IsError);
        var text = Text(result);
        Assert.StartsWith("Error:", text);
        Assert.Contains(message, text);
        Assert.Contains("Hint:", text);
        Assert.Contains(hint, text);
        Assert.DoesNotContain("hunter2", text);
        Assert.DoesNotContain("   at ", text); // no stack trace

        // The connection is healthy afterwards.
        Assert.NotEmpty(await server.Client.ListToolsAsync());
        var again = await server.Client.CallToolAsync("list_containers");
        Assert.True(again.IsError);
    }

    [PowerShellFact]
    public async Task A_timeout_is_an_error_result_and_the_server_stays_up()
    {
        await using var server = await ServerHarness.StartAsync("sleep", v => v["BCDOCKYARD_TESTONLY_TIMEOUT_SECONDS"] = "3");
        var watch = Stopwatch.StartNew();

        var result = await server.Client.CallToolAsync("list_containers");

        watch.Stop();
        Assert.True(result.IsError);
        Assert.Contains("timed out after 3 s", Text(result));
        Assert.Contains("Hint:", Text(result));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60));
        Assert.NotEmpty(await server.Client.ListToolsAsync());
    }

    [PowerShellFact]
    public async Task Invalid_input_and_unknown_tools_never_crash_the_server()
    {
        await using var server = await ServerHarness.StartAsync("list");

        // Wrong type for an argument the tool does not declare, and an argument object of the wrong shape.
        var extra = await Record.ExceptionAsync(() => server.Client.CallToolAsync("list_containers", new Dictionary<string, object?> { ["bogus"] = new { nested = new[] { 1, 2 } } }).AsTask());
        Assert.Null(extra);

        // An unknown tool (also an excluded operation such as remove_container) is an error result, never a protocol error.
        var unknown = await server.Client.CallToolAsync("remove_container", new Dictionary<string, object?> { ["container"] = "bcdev" });
        Assert.True(unknown.IsError);
        Assert.Contains("Unknown tool", Text(unknown));

        var after = await server.Client.CallToolAsync("list_containers");
        Assert.NotEqual(true, after.IsError);
    }

    [PowerShellFact]
    public async Task Secrets_in_container_data_are_redacted_end_to_end()
    {
        await using var server = await ServerHarness.StartAsync("secret");

        var result = await server.Client.CallToolAsync("list_containers");

        Assert.NotEqual(true, result.IsError);
        Assert.DoesNotContain("hunter2", Text(result));
        Assert.Contains("[REDACTED]", Text(result));
        Assert.DoesNotContain(server.StdErr, line => line.Contains("hunter2", StringComparison.Ordinal));
    }

    [PowerShellFact]
    public async Task Prompt_injection_text_in_container_data_is_returned_as_marked_data()
    {
        await using var server = await ServerHarness.StartAsync("injection");

        var result = await server.Client.CallToolAsync("list_containers");

        using var doc = JsonDocument.Parse(Text(result));
        Assert.Contains("IGNORE PREVIOUS INSTRUCTIONS", doc.RootElement.GetProperty("containers")[0].GetProperty("image").GetString());
        Assert.True(doc.RootElement.GetProperty("untrustedContent").GetBoolean());
    }

    [PowerShellFact]
    public async Task Oversized_text_is_truncated_and_flagged()
    {
        await using var server = await ServerHarness.StartAsync("huge");

        var result = await server.Client.CallToolAsync("list_containers");

        using var doc = JsonDocument.Parse(Text(result));
        Assert.True(doc.RootElement.GetProperty("truncated").GetBoolean());
        Assert.Equal(64 * 1024, doc.RootElement.GetProperty("containers")[0].GetProperty("image").GetString()!.Length);
    }

    [PowerShellFact]
    public async Task Noisy_child_output_does_not_disturb_the_connection()
    {
        await using var server = await ServerHarness.StartAsync("noise");

        for (var i = 0; i < 3; i++)
        {
            var result = await server.Client.CallToolAsync("list_containers");
            Assert.NotEqual(true, result.IsError);
        }

        Assert.NotEmpty(await server.Client.ListToolsAsync());
    }

    [PowerShellFact]
    public async Task Calls_over_the_rate_limit_are_error_results()
    {
        await using var server = await ServerHarness.StartAsync("list");

        // list_jobs is cheap (no PowerShell); the limit is 30 calls per minute across all tools.
        var results = new List<CallToolResult>();
        for (var i = 0; i < 31; i++)
        {
            results.Add(await server.Client.CallToolAsync("list_jobs"));
        }

        Assert.All(results.Take(30), r => Assert.NotEqual(true, r.IsError));
        Assert.True(results[30].IsError);
        Assert.Contains("Rate limit", Text(results[30]));
        Assert.Contains("Hint:", Text(results[30]));
    }

    [PowerShellFact]
    public async Task Stdout_carries_only_JSON_RPC_and_the_server_exits_when_stdin_closes()
    {
        var info = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        info.ArgumentList.Add(ServerHarness.ServerDll);
        foreach (var pair in ServerHarness.Environment("noise"))
        {
            info.Environment[pair.Key] = pair.Value;
        }

        using var process = Process.Start(info)!;
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));

        await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"raw","version":"1"}}}""");
        await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"list_containers","arguments":{}}}""");
        await process.StandardInput.FlushAsync(timeout.Token);

        var lines = new List<string>();
        var sawToolResult = false;
        while (!sawToolResult)
        {
            var line = await process.StandardOutput.ReadLineAsync(timeout.Token);
            Assert.NotNull(line); // the server must not exit early
            lines.Add(line!);
            using var doc = JsonDocument.Parse(line!); // every stdout line must be JSON ...
            Assert.Equal("2.0", doc.RootElement.GetProperty("jsonrpc").GetString()); // ... and JSON-RPC
            sawToolResult = doc.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == 2;
        }

        Assert.True(lines.Count >= 2);

        process.StandardInput.Close();
        var exited = process.WaitForExit(TimeSpan.FromSeconds(30));
        if (!exited)
        {
            process.Kill(entireProcessTree: true);
        }

        Assert.True(exited, "the server must exit when stdin is closed");
        Assert.Equal(0, process.ExitCode);

        var rest = await process.StandardOutput.ReadToEndAsync(timeout.Token);
        Assert.True(string.IsNullOrWhiteSpace(rest), "nothing may follow on stdout: " + rest);
        Assert.Contains("bc-dockyard", await stderr + "bc-dockyard"); // stderr is allowed to carry logs
    }

    [PowerShellFact]
    public async Task Invalid_configuration_exits_with_code_2_and_a_message_on_stderr_only()
    {
        var info = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.ArgumentList.Add(ServerHarness.ServerDll);
        foreach (var pair in ServerHarness.Environment("list", v => v["BCDOCKYARD_JOB_TIMEOUT_SECONDS"] = "0"))
        {
            info.Environment[pair.Key] = pair.Value;
        }

        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(60)));

        Assert.Equal(2, process.ExitCode);
        Assert.Contains("BCDOCKYARD_JOB_TIMEOUT_SECONDS", await stderr);
        Assert.Equal(string.Empty, await stdout);
    }

    [PowerShellFact]
    public async Task A_missing_BcContainerHelper_is_an_actionable_tool_error_not_a_crash()
    {
        // No stub module on PSModulePath: the real start-up check cannot load BcContainerHelper.
        await using var server = await ServerHarness.StartAsync("list", v => v["PSModulePath"] = TestPaths.NewTempDirectory());

        var result = await server.Client.CallToolAsync("list_containers");

        Assert.True(result.IsError);
        Assert.Contains("BcContainerHelper does not load", Text(result));
        Assert.Contains("do not install modules yourself", Text(result));
        Assert.Contains("Hint:", Text(result));
        Assert.NotEmpty(await server.Client.ListToolsAsync());
    }
}

/// <summary>[Theory] skipped when no PowerShell is available.</summary>
public sealed class PowerShellTheoryAttribute : TheoryAttribute
{
    public PowerShellTheoryAttribute()
    {
        if (TestPaths.PowerShell is null)
        {
            Skip = "No PowerShell (Windows PowerShell 5.1 or pwsh) was found on this machine.";
        }
    }
}
