using System.Text.Json;
using BcDockyard.Mcp.Tests.Support;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BcDockyard.Mcp.Tests;

/// <summary>Phase 4: the read-only container tools over stdio, with the mandatory container selection (docs/requirements.md section 4).</summary>
public class ReadOnlyToolsSmokeTests
{
    // The details (JSON) are the last text block; a readable summary comes first.
    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content.Last()).Text;

    private static string Summary(CallToolResult result) => ((TextContentBlock)result.Content[0]).Text;

    private static async Task<string> NewSelectionAsync(ServerHarness server)
    {
        var list = await server.Client.CallToolAsync("list_containers");
        return JsonDocument.Parse(Text(list)).RootElement.GetProperty("selectionId").GetString()!;
    }

    private static Dictionary<string, object?> Args(string selectionId, string[]? containers = null, bool? all = null, string? container = null)
    {
        var args = new Dictionary<string, object?> { ["selectionId"] = selectionId };
        if (containers is not null)
        {
            args["containers"] = containers;
        }

        if (all is not null)
        {
            args["all"] = all;
        }

        if (container is not null)
        {
            args["container"] = container;
        }

        return args;
    }

    [PowerShellFact]
    public async Task Status_for_two_containers_returns_one_result_per_container_in_the_order_given()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("get_container_status", Args(id, new[] { "bc-b", "bc-a" }));

        Assert.NotEqual(true, result.IsError);
        using var doc = JsonDocument.Parse(Text(result));
        var results = doc.RootElement.GetProperty("results");
        Assert.Equal(new[] { "bc-b", "bc-a" }, results.EnumerateArray().Select(r => r.GetProperty("container").GetString()));
        Assert.All(results.EnumerateArray(), r => Assert.True(r.GetProperty("ok").GetBoolean()));
        Assert.Equal("get_container_status", results[0].GetProperty("data").GetProperty("operation").GetString());
        Assert.False(doc.RootElement.GetProperty("resolvedFromAll").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("untrustedContent").GetBoolean());
    }

    [PowerShellFact]
    public async Task All_resolves_to_the_snapshot_and_is_reported()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("list_apps", Args(id, all: true));

        using var doc = JsonDocument.Parse(Text(result));
        Assert.True(doc.RootElement.GetProperty("resolvedFromAll").GetBoolean());
        Assert.Equal(2, doc.RootElement.GetProperty("results").GetArrayLength());
        var parameters = doc.RootElement.GetProperty("results")[0].GetProperty("data").GetProperty("parameters");
        Assert.Equal("default", parameters.GetProperty("Tenant").GetString());
        Assert.True(parameters.GetProperty("ExcludeMicrosoft").GetBoolean());
    }

    [PowerShellFact]
    public async Task Tool_parameters_reach_the_runner()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var logs = await server.Client.CallToolAsync("get_container_logs", Args(id, new[] { "bc-a" }).With("lines", 250));
        var events = await server.Client.CallToolAsync("get_event_log_errors", Args(id, new[] { "bc-a" }).With("count", 25));
        var apps = await server.Client.CallToolAsync("list_apps", Args(id, new[] { "bc-b" }).With("tenant", "t1").With("excludeMicrosoft", false));

        Assert.Equal(250, Param(logs, "Lines").GetInt32());
        Assert.Equal(25, Param(events, "Count").GetInt32());
        Assert.Equal("t1", Param(apps, "Tenant").GetString());
        Assert.False(Param(apps, "ExcludeMicrosoft").GetBoolean());
    }

    private static JsonElement Param(CallToolResult result, string name)
    {
        using var doc = JsonDocument.Parse(Text(result));
        return doc.RootElement.GetProperty("results")[0].GetProperty("data").GetProperty("parameters").GetProperty(name).Clone();
    }

    [PowerShellFact]
    public async Task Api_info_is_a_single_container_tool()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var ok = await server.Client.CallToolAsync("get_api_access_info", Args(id, container: "bc-a").With("tenant", "t1"));
        var two = await server.Client.CallToolAsync("get_api_access_info", Args(id, containers: new[] { "bc-a", "bc-b" }));
        var all = await server.Client.CallToolAsync("get_api_access_info", Args(id, all: true));

        Assert.NotEqual(true, ok.IsError);
        Assert.Equal("t1", Param(ok, "Tenant").GetString());
        Assert.True(two.IsError);
        Assert.True(all.IsError);
        Assert.Contains("'container' is required", Text(two)); // the tool does not even declare containers/all
    }

    [PowerShellFact]
    public async Task Read_only_tools_run_a_named_container_without_a_selection_but_never_a_bad_selectionId()
    {
        // D53: the user named the container, so no list round trip; a selectionId that is passed must still be valid.
        await using var server = await ServerHarness.StartAsync("list");

        foreach (var tool in new[] { "get_container_status", "get_container_logs", "get_event_log_errors", "list_apps" })
        {
            var named = await server.Client.CallToolAsync(tool, new Dictionary<string, object?> { ["containers"] = new[] { "bc-a" } });
            var nothing = await server.Client.CallToolAsync(tool, new Dictionary<string, object?>());
            var badId = await server.Client.CallToolAsync(tool, Args("0123456789abcdef0123456789abcdef", new[] { "bc-a" }));

            Assert.NotEqual(true, named.IsError);
            Assert.Contains("bc-a", Text(named));
            Assert.True(nothing.IsError, tool);
            Assert.Contains("list_containers", Text(nothing));
            Assert.True(badId.IsError, tool);
            Assert.Contains("unknown", Text(badId));
        }

        var single = await server.Client.CallToolAsync("get_api_access_info", new Dictionary<string, object?> { ["container"] = "bc-a" });
        Assert.NotEqual(true, single.IsError);
    }

    [PowerShellFact]
    public async Task A_name_outside_the_list_is_rejected()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var outside = await server.Client.CallToolAsync("get_container_status", Args(id, new[] { "bc-zzz" }));

        Assert.True(outside.IsError);
        Assert.Contains("not in the list", Text(outside));
    }

    [PowerShellFact]
    public async Task Invalid_parameters_are_error_results()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var lines = await server.Client.CallToolAsync("get_container_logs", Args(id, new[] { "bc-a" }).With("lines", 5000));
        var count = await server.Client.CallToolAsync("get_event_log_errors", Args(id, new[] { "bc-a" }).With("count", 0));
        var tenant = await server.Client.CallToolAsync("list_apps", Args(id, new[] { "bc-a" }).With("tenant", "bad tenant!"));
        var both = await server.Client.CallToolAsync("get_container_status", Args(id, new[] { "bc-a" }, all: true));
        var bad = await server.Client.CallToolAsync("get_container_status", Args(id, new[] { "bad name;rm" }));
        var wrongType = await server.Client.CallToolAsync("get_container_logs", Args(id, new[] { "bc-a" }).With("lines", "many"));

        Assert.Contains("'lines' must be between 1 and 2000", Text(lines));
        Assert.Contains("'count' must be between 1 and 200", Text(count));
        Assert.Contains("'tenant'", Text(tenant));
        Assert.Contains("exactly one of", Text(both));
        Assert.Contains("'containers' must match", Text(bad));
        Assert.True(wrongType.IsError);
        Assert.All(new[] { lines, count, tenant, both, bad, wrongType }, r => Assert.True(r.IsError));
    }

    [PowerShellFact]
    public async Task One_failing_container_does_not_hide_the_others()
    {
        await using var server = await ServerHarness.StartAsync("mixed");
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("get_container_status", Args(id, all: true));

        Assert.NotEqual(true, result.IsError);
        using var doc = JsonDocument.Parse(Text(result));
        var summary = Summary(result).Split('\n');
        Assert.Equal("1 of 2 containers succeeded; failed: bc-b", summary[0]);
        Assert.StartsWith("bc-a: ", summary[1]);
        Assert.Equal("bc-b: FAILED - Operation failed for bc-b.", summary[2]);
        Assert.Equal(2, result.Content.Count); // summary + details
        Assert.True(doc.RootElement.GetProperty("partialFailure").GetBoolean());
        Assert.Equal(new[] { "bc-b" }, doc.RootElement.GetProperty("failedContainers").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.False(doc.RootElement.TryGetProperty("summary", out _)); // the summary is its own text block
        var byName = doc.RootElement.GetProperty("results").EnumerateArray().ToDictionary(r => r.GetProperty("container").GetString()!);
        Assert.True(byName["bc-a"].GetProperty("ok").GetBoolean());
        Assert.False(byName["bc-b"].GetProperty("ok").GetBoolean());
        Assert.Contains("failed for bc-b", byName["bc-b"].GetProperty("error").GetString());
        Assert.Equal("Check the container.", byName["bc-b"].GetProperty("hint").GetString());
    }

    [PowerShellFact]
    public async Task When_every_container_fails_the_call_is_an_error_result_that_still_lists_each_container()
    {
        await using var server = await ServerHarness.StartAsync("allfail");
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("get_container_status", Args(id, all: true));

        Assert.True(result.IsError);
        using var doc = JsonDocument.Parse(Text(result));
        Assert.Equal(2, doc.RootElement.GetProperty("results").GetArrayLength());
        Assert.StartsWith("0 of 2 containers succeeded; failed: bc-a, bc-b", Summary(result));
        Assert.False(doc.RootElement.TryGetProperty("partialFailure", out _));
    }

    [PowerShellFact]
    public async Task A_fully_successful_multi_call_has_a_summary_and_no_partialFailure()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("get_container_status", Args(id, all: true));

        using var doc = JsonDocument.Parse(Text(result));
        Assert.StartsWith("All 2 containers succeeded.", Summary(result));
        Assert.False(doc.RootElement.TryGetProperty("partialFailure", out _));
        Assert.False(doc.RootElement.TryGetProperty("failedContainers", out _));
    }

    [PowerShellFact]
    public async Task Multi_container_tool_descriptions_tell_the_agent_to_report_per_container_errors()
    {
        await using var server = await ServerHarness.StartAsync("list");

        var tools = await server.Client.ListToolsAsync();

        foreach (var name in new[] { "get_container_status", "get_container_logs", "get_event_log_errors", "list_apps" })
        {
            var description = tools.Single(t => t.Name == name).Description;
            Assert.Contains("partialFailure", description);
            Assert.Contains("tell the user which containers failed", description);
        }
    }

    [PowerShellFact]
    public async Task Secrets_in_tool_output_are_redacted()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("get_container_logs", Args(id, new[] { "bc-a" }).With("lines", 10));

        Assert.DoesNotContain("hunter2", Text(result));
    }

    [PowerShellFact]
    public async Task Elicitation_asks_the_user_and_the_answer_overrides_the_agents_names()
    {
        ElicitRequestParams? asked = null;
        var options = new McpClientOptions
        {
            Handlers = new McpClientHandlers
            {
                ElicitationHandler = (request, _) =>
                {
                    asked = request;
                    var answer = JsonSerializer.SerializeToElement(new[] { "bc-b" });
                    return ValueTask.FromResult(new ElicitResult { Action = "accept", Content = new Dictionary<string, JsonElement> { ["containers"] = answer } });
                },
            },
        };
        await using var server = await ServerHarness.StartAsync("list", clientOptions: options);
        var id = await NewSelectionAsync(server);

        // The user is asked directly. The agent passed bc-a, the user chose bc-b.
        var result = await server.Client.CallToolAsync("get_container_status", Args(id, new[] { "bc-a" }));

        Assert.NotEqual(true, result.IsError);
        Assert.NotNull(asked);
        // Plain names: the client numbers the options itself.
        Assert.Equal("bc-a,bc-b", asked!.RequestedSchema!.Properties["containers"] switch
        {
            ElicitRequestParams.TitledMultiSelectEnumSchema m => string.Join(",", m.Items.AnyOf.Select(o => o.Title)),
            _ => "unexpected schema",
        });
        using var doc = JsonDocument.Parse(Text(result));
        var only = Assert.Single(doc.RootElement.GetProperty("results").EnumerateArray());
        Assert.Equal("bc-b", only.GetProperty("container").GetString());
    }

    [PowerShellFact]
    public async Task Declining_the_elicitation_cancels_and_runs_nothing()
    {
        var options = new McpClientOptions
        {
            Handlers = new McpClientHandlers { ElicitationHandler = (_, _) => ValueTask.FromResult(new ElicitResult { Action = "decline" }) },
        };
        await using var server = await ServerHarness.StartAsync("list", clientOptions: options);
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("get_container_status", Args(id, new[] { "bc-a" }));

        Assert.NotEqual(true, result.IsError);
        using var doc = JsonDocument.Parse(Text(result));
        Assert.True(doc.RootElement.GetProperty("cancelled").GetBoolean());
        Assert.False(doc.RootElement.TryGetProperty("results", out _));
    }

    [PowerShellFact]
    public async Task A_single_container_tool_uses_a_single_select()
    {
        ElicitRequestParams? asked = null;
        var options = new McpClientOptions
        {
            Handlers = new McpClientHandlers
            {
                ElicitationHandler = (request, _) =>
                {
                    asked = request;
                    return ValueTask.FromResult(new ElicitResult { Action = "accept", Content = new Dictionary<string, JsonElement> { ["containers"] = JsonSerializer.SerializeToElement("bc-b") } });
                },
            },
        };
        await using var server = await ServerHarness.StartAsync("list", clientOptions: options);
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("get_api_access_info", Args(id, container: "bc-a"));

        Assert.NotEqual(true, result.IsError);
        Assert.IsType<ElicitRequestParams.TitledSingleSelectEnumSchema>(asked!.RequestedSchema!.Properties["containers"]);
        Assert.Equal("bc-b", JsonDocument.Parse(Text(result)).RootElement.GetProperty("results")[0].GetProperty("container").GetString());
    }
}

internal static class DictionaryExtensions
{
    public static Dictionary<string, object?> With(this Dictionary<string, object?> dictionary, string key, object? value)
    {
        dictionary[key] = value;
        return dictionary;
    }
}
