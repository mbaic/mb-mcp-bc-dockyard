using System.Text.Json;
using BcDockyard.Mcp.Tests.Support;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BcDockyard.Mcp.Tests;

/// <summary>Phase 4: the read-only container tools over stdio, with the mandatory container selection (plan section 5.6).</summary>
public class ReadOnlyToolsSmokeTests
{
    private static string Text(CallToolResult result) => ((TextContentBlock)Assert.Single(result.Content)).Text;

    private static async Task<string> NewSelectionAsync(ServerHarness server)
    {
        var list = await server.Client.CallToolAsync("list_containers");
        return JsonDocument.Parse(Text(list)).RootElement.GetProperty("selectionId").GetString()!;
    }

    private static Dictionary<string, object?> Args(string selectionId, string? choice, string[]? containers = null, bool? all = null, string? container = null)
    {
        var args = new Dictionary<string, object?> { ["selectionId"] = selectionId };
        if (choice is not null)
        {
            args["userChoice"] = choice;
        }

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

    [PwshFact]
    public async Task Status_for_two_containers_returns_one_result_per_container_in_the_order_given()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("get_container_status", Args(id, "1 and 2", new[] { "bc-b", "bc-a" }));

        Assert.NotEqual(true, result.IsError);
        using var doc = JsonDocument.Parse(Text(result));
        var results = doc.RootElement.GetProperty("results");
        Assert.Equal(new[] { "bc-b", "bc-a" }, results.EnumerateArray().Select(r => r.GetProperty("container").GetString()));
        Assert.All(results.EnumerateArray(), r => Assert.True(r.GetProperty("ok").GetBoolean()));
        Assert.Equal("get_container_status", results[0].GetProperty("data").GetProperty("operation").GetString());
        Assert.False(doc.RootElement.GetProperty("resolvedFromAll").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("untrustedContent").GetBoolean());
        Assert.StartsWith("pwsh ", results[0].GetProperty("psHost").GetString());
    }

    [PwshFact]
    public async Task All_resolves_to_the_snapshot_and_is_reported()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("list_apps", Args(id, "all", all: true));

        using var doc = JsonDocument.Parse(Text(result));
        Assert.True(doc.RootElement.GetProperty("resolvedFromAll").GetBoolean());
        Assert.Equal(2, doc.RootElement.GetProperty("results").GetArrayLength());
        var parameters = doc.RootElement.GetProperty("results")[0].GetProperty("data").GetProperty("parameters");
        Assert.Equal("default", parameters.GetProperty("Tenant").GetString());
        Assert.True(parameters.GetProperty("ExcludeMicrosoft").GetBoolean());
    }

    [PwshFact]
    public async Task Tool_parameters_reach_the_runner()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var logs = await server.Client.CallToolAsync("get_container_logs", Args(id, "1", new[] { "bc-a" }).With("lines", 250));
        var events = await server.Client.CallToolAsync("get_event_log_errors", Args(id, "1", new[] { "bc-a" }).With("count", 25));
        var apps = await server.Client.CallToolAsync("list_apps", Args(id, "2", new[] { "bc-b" }).With("tenant", "t1").With("excludeMicrosoft", false));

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

    [PwshFact]
    public async Task Api_info_is_a_single_container_tool()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var ok = await server.Client.CallToolAsync("get_api_access_info", Args(id, "bc-a", container: "bc-a").With("tenant", "t1"));
        var two = await server.Client.CallToolAsync("get_api_access_info", Args(id, "all", containers: new[] { "bc-a", "bc-b" }));
        var all = await server.Client.CallToolAsync("get_api_access_info", Args(id, "all", all: true));

        Assert.NotEqual(true, ok.IsError);
        Assert.Equal("t1", Param(ok, "Tenant").GetString());
        Assert.True(two.IsError);
        Assert.True(all.IsError);
        Assert.Contains("'container' is required", Text(two)); // the tool does not even declare containers/all
    }

    [PwshFact]
    public async Task Without_a_selection_nothing_runs_and_the_rule_is_returned()
    {
        await using var server = await ServerHarness.StartAsync("list");

        foreach (var tool in new[] { "get_container_status", "get_container_logs", "get_event_log_errors", "list_apps" })
        {
            var noId = await server.Client.CallToolAsync(tool, new Dictionary<string, object?> { ["containers"] = new[] { "bc-a" }, ["userChoice"] = "1" });
            var badId = await server.Client.CallToolAsync(tool, Args("0123456789abcdef0123456789abcdef", "1", new[] { "bc-a" }));

            Assert.True(noId.IsError, tool);
            Assert.True(badId.IsError, tool);
            Assert.Contains("list_containers", Text(noId));
            Assert.Contains("unknown", Text(badId));
        }

        var single = await server.Client.CallToolAsync("get_api_access_info", new Dictionary<string, object?> { ["container"] = "bc-a" });
        Assert.True(single.IsError);
        Assert.Contains("selectionId", Text(single));
    }

    [PwshFact]
    public async Task A_name_outside_the_list_a_missing_userChoice_and_a_wrong_userChoice_are_rejected()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var outside = await server.Client.CallToolAsync("get_container_status", Args(id, "1", new[] { "bc-zzz" }));
        var noChoice = await server.Client.CallToolAsync("get_container_status", Args(id, null, new[] { "bc-a" }));
        var wrong = await server.Client.CallToolAsync("get_container_status", Args(id, "2", new[] { "bc-a" }));

        Assert.Contains("not in the list", Text(outside));
        Assert.Contains("userChoice", Text(noChoice));
        Assert.Contains("selects bc-b", Text(wrong));
        Assert.All(new[] { outside, noChoice, wrong }, r => Assert.True(r.IsError));
    }

    [PwshFact]
    public async Task Invalid_parameters_are_error_results()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var lines = await server.Client.CallToolAsync("get_container_logs", Args(id, "1", new[] { "bc-a" }).With("lines", 5000));
        var count = await server.Client.CallToolAsync("get_event_log_errors", Args(id, "1", new[] { "bc-a" }).With("count", 0));
        var tenant = await server.Client.CallToolAsync("list_apps", Args(id, "1", new[] { "bc-a" }).With("tenant", "bad tenant!"));
        var both = await server.Client.CallToolAsync("get_container_status", Args(id, "all", new[] { "bc-a" }, all: true));
        var bad = await server.Client.CallToolAsync("get_container_status", Args(id, "1", new[] { "bad name;rm" }));
        var wrongType = await server.Client.CallToolAsync("get_container_logs", Args(id, "1", new[] { "bc-a" }).With("lines", "many"));

        Assert.Contains("'lines' must be between 1 and 2000", Text(lines));
        Assert.Contains("'count' must be between 1 and 200", Text(count));
        Assert.Contains("'tenant'", Text(tenant));
        Assert.Contains("exactly one of", Text(both));
        Assert.Contains("'containers' must match", Text(bad));
        Assert.True(wrongType.IsError);
        Assert.All(new[] { lines, count, tenant, both, bad, wrongType }, r => Assert.True(r.IsError));
    }

    [PwshFact]
    public async Task One_failing_container_does_not_hide_the_others()
    {
        await using var server = await ServerHarness.StartAsync("mixed");
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("get_container_status", Args(id, "all", all: true));

        Assert.NotEqual(true, result.IsError);
        using var doc = JsonDocument.Parse(Text(result));
        var byName = doc.RootElement.GetProperty("results").EnumerateArray().ToDictionary(r => r.GetProperty("container").GetString()!);
        Assert.True(byName["bc-a"].GetProperty("ok").GetBoolean());
        Assert.False(byName["bc-b"].GetProperty("ok").GetBoolean());
        Assert.Contains("failed for bc-b", byName["bc-b"].GetProperty("error").GetString());
        Assert.Equal("Check the container.", byName["bc-b"].GetProperty("hint").GetString());
    }

    [PwshFact]
    public async Task When_every_container_fails_the_call_is_an_error_result_that_still_lists_each_container()
    {
        await using var server = await ServerHarness.StartAsync("allfail");
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("get_container_status", Args(id, "all", all: true));

        Assert.True(result.IsError);
        using var doc = JsonDocument.Parse(Text(result));
        Assert.Equal(2, doc.RootElement.GetProperty("results").GetArrayLength());
    }

    [PwshFact]
    public async Task Secrets_in_tool_output_are_redacted()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("get_container_logs", Args(id, "1", new[] { "bc-a" }).With("lines", 10));

        Assert.DoesNotContain("hunter2", Text(result));
    }

    [PwshFact]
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

        // No userChoice needed: the user is asked directly. The agent passed bc-a, the user chose bc-b.
        var result = await server.Client.CallToolAsync("get_container_status", Args(id, null, new[] { "bc-a" }));

        Assert.NotEqual(true, result.IsError);
        Assert.NotNull(asked);
        Assert.Contains("1. bc-a", asked!.RequestedSchema!.Properties["containers"] switch
        {
            ElicitRequestParams.TitledMultiSelectEnumSchema m => string.Join(",", m.Items.AnyOf.Select(o => o.Title)),
            _ => "unexpected schema",
        });
        using var doc = JsonDocument.Parse(Text(result));
        var only = Assert.Single(doc.RootElement.GetProperty("results").EnumerateArray());
        Assert.Equal("bc-b", only.GetProperty("container").GetString());
    }

    [PwshFact]
    public async Task Declining_the_elicitation_cancels_and_runs_nothing()
    {
        var options = new McpClientOptions
        {
            Handlers = new McpClientHandlers { ElicitationHandler = (_, _) => ValueTask.FromResult(new ElicitResult { Action = "decline" }) },
        };
        await using var server = await ServerHarness.StartAsync("list", clientOptions: options);
        var id = await NewSelectionAsync(server);

        var result = await server.Client.CallToolAsync("get_container_status", Args(id, null, new[] { "bc-a" }));

        Assert.NotEqual(true, result.IsError);
        using var doc = JsonDocument.Parse(Text(result));
        Assert.True(doc.RootElement.GetProperty("cancelled").GetBoolean());
        Assert.False(doc.RootElement.TryGetProperty("results", out _));
    }

    [PwshFact]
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

        var result = await server.Client.CallToolAsync("get_api_access_info", Args(id, null, container: "bc-a"));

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
