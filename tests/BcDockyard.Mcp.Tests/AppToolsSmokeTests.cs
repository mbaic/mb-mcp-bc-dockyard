using System.Text.Json;
using BcDockyard.Mcp.Tests.Support;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BcDockyard.Mcp.Tests;

/// <summary>Phase 6: preview → apply for uninstall_apps and install_apps over stdio with the fake runner.</summary>
public class AppToolsSmokeTests
{
    private const string AppA = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string AppB = "BBBBBBBB-0000-0000-0000-000000000002";

    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content.Last()).Text;

    private static string Summary(CallToolResult result) => ((TextContentBlock)result.Content[0]).Text;

    private static JsonElement Json(CallToolResult result) => JsonDocument.Parse(Text(result)).RootElement.Clone();

    private static async Task<string> NewSelectionAsync(ServerHarness server) =>
        JsonDocument.Parse(Text(await server.Client.CallToolAsync("list_containers"))).RootElement.GetProperty("selectionId").GetString()!;

    private static Dictionary<string, object?> UninstallArgs(string? selectionId, string[]? appIds = null, bool? unpublish = null)
    {
        var args = new Dictionary<string, object?> { ["container"] = "bc-a", ["appIds"] = appIds ?? new[] { AppA, AppB } };
        if (selectionId is not null)
        {
            args["selectionId"] = selectionId;
        }

        if (unpublish is not null)
        {
            args["unpublish"] = unpublish;
        }

        return args;
    }

    private static Dictionary<string, object?> InstallArgs(string selectionId, string folder = @"C:\Apps\MyApp") =>
        new() { ["selectionId"] = selectionId, ["container"] = "bc-a", ["folderPath"] = folder };

    private static async Task<JsonElement> WaitForJobAsync(ServerHarness server, string jobId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (true)
        {
            var job = Json(await server.Client.CallToolAsync("get_job_status", new Dictionary<string, object?> { ["jobId"] = jobId }));
            if (job.GetProperty("status").GetString() != "running")
            {
                return job;
            }

            Assert.True(DateTime.UtcNow < deadline, "the job did not finish in time");
            await Task.Delay(200);
        }
    }

    private static async Task<string> PreviewUninstallAsync(ServerHarness server)
    {
        var id = await NewSelectionAsync(server);
        var preview = await server.Client.CallToolAsync("preview_uninstall_apps", UninstallArgs(id));
        Assert.NotEqual(true, preview.IsError);
        return Json(preview).GetProperty("planId").GetString()!;
    }

    [PowerShellFact]
    public async Task Preview_uninstall_stores_a_plan_and_returns_the_summary_without_the_fingerprint()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var preview = await server.Client.CallToolAsync("preview_uninstall_apps", UninstallArgs(id, appIds: new[] { AppA, AppB.ToUpperInvariant(), AppA }, unpublish: true));

        Assert.NotEqual(true, preview.IsError);
        var root = Json(preview);
        Assert.Matches("^[0-9a-f]{32}$", root.GetProperty("planId").GetString()!);
        Assert.True(root.GetProperty("canApply").GetBoolean());
        Assert.True(DateTimeOffset.Parse(root.GetProperty("expiresUtc").GetString()!) > DateTimeOffset.UtcNow);
        Assert.Equal("bc-a", root.GetProperty("container").GetString());
        Assert.Equal("uninstall", root.GetProperty("operation").GetString());
        Assert.Equal(2, root.GetProperty("actions").GetArrayLength()); // ids are de-duplicated and lower-cased
        Assert.True(root.GetProperty("unpublish").GetBoolean());
        Assert.NotEmpty(root.GetProperty("summary").EnumerateArray());
        Assert.False(root.TryGetProperty("fingerprint", out _));
        Assert.True(root.GetProperty("untrustedContent").GetBoolean());
        Assert.Contains("uninstall_apps", root.GetProperty("next").GetString());
        Assert.Equal("chat", root.GetProperty("confirmBy").GetString()); // no elicitation: the agent asks in chat
        Assert.Contains("ask for an explicit yes", Summary(preview));
        Assert.Contains("explicit yes", root.GetProperty("next").GetString());
    }

    [PowerShellFact]
    public async Task Previews_need_the_container_selection_like_every_container_tool()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var noSelection = await server.Client.CallToolAsync("preview_uninstall_apps", UninstallArgs(null));
        var outside = await server.Client.CallToolAsync("preview_uninstall_apps", new Dictionary<string, object?>(UninstallArgs(id)) { ["container"] = "bc-zzz" });
        var installNoSelection = await server.Client.CallToolAsync("preview_install_apps", new Dictionary<string, object?> { ["container"] = "bc-a", ["folderPath"] = @"C:\Apps" });

        Assert.All(new[] { noSelection, outside, installNoSelection }, r => Assert.True(r.IsError));
        Assert.Contains("list_containers", Text(noSelection));
        Assert.Contains("not in the list", Text(outside));
    }

    [PowerShellFact]
    public async Task Invalid_inputs_are_tool_errors_and_never_reach_PowerShell()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var id = await NewSelectionAsync(server);

        var none = await server.Client.CallToolAsync("preview_uninstall_apps", UninstallArgs(id, appIds: Array.Empty<string>()));
        var notGuid = await server.Client.CallToolAsync("preview_uninstall_apps", UninstallArgs(id, appIds: new[] { "Base Application" }));
        var tooMany = await server.Client.CallToolAsync("preview_uninstall_apps", UninstallArgs(id, appIds: Enumerable.Range(0, 51).Select(i => $"aaaaaaaa-0000-0000-0000-{i:D12}").ToArray()));
        var badTenant = await server.Client.CallToolAsync("preview_uninstall_apps", new Dictionary<string, object?>(UninstallArgs(id)) { ["tenant"] = "a b" });

        Assert.All(new[] { none, notGuid, tooMany, badTenant }, r => Assert.True(r.IsError));
        Assert.Contains("appIds", Text(none));
        Assert.Contains("GUID", Text(notGuid));
        Assert.Contains("at most 50", Text(tooMany));
        Assert.Contains("tenant", Text(badTenant));

        foreach (var folder in new[] { "Apps", @"\\server\share\apps", @"..\apps", @"C:\Apps\..\Secret", @"C:\Apps\a|b", "C:/", @"\\?\C:\Apps", @"C:\Apps:stream", new string('a', 1100) })
        {
            var result = await server.Client.CallToolAsync("preview_install_apps", InstallArgs(id, folder));
            Assert.True(result.IsError, $"folder '{folder}' must be rejected");
            Assert.Contains("folderPath", Text(result));
        }
    }

    [PowerShellFact]
    public async Task A_blocked_preview_returns_the_reasons_and_no_plan()
    {
        await using var server = await ServerHarness.StartAsync("previewblocked");

        var uninstall = await server.Client.CallToolAsync("preview_uninstall_apps", UninstallArgs(await NewSelectionAsync(server)));
        var install = await server.Client.CallToolAsync("preview_install_apps", InstallArgs(await NewSelectionAsync(server)));

        foreach (var result in new[] { uninstall, install })
        {
            var root = Json(result);
            Assert.False(root.GetProperty("canApply").GetBoolean());
            Assert.False(root.TryGetProperty("planId", out _));
            Assert.NotEmpty(root.GetProperty("blocked").EnumerateArray());
        }

        Assert.Contains("Dependent", Json(uninstall).GetProperty("blocked")[0].GetString());
    }

    [PowerShellFact]
    public async Task A_preview_with_nothing_to_do_returns_no_plan()
    {
        await using var server = await ServerHarness.StartAsync("previewnoop");

        var uninstall = Json(await server.Client.CallToolAsync("preview_uninstall_apps", UninstallArgs(await NewSelectionAsync(server))));
        var install = Json(await server.Client.CallToolAsync("preview_install_apps", InstallArgs(await NewSelectionAsync(server))));

        Assert.False(uninstall.GetProperty("canApply").GetBoolean());
        Assert.False(uninstall.TryGetProperty("planId", out _));
        Assert.Contains("Nothing to uninstall", uninstall.GetProperty("message").GetString());
        Assert.False(install.GetProperty("canApply").GetBoolean());
        Assert.False(install.TryGetProperty("planId", out _));
        Assert.Contains("Nothing to install", install.GetProperty("message").GetString());
    }

    [PowerShellFact]
    public async Task Apply_uninstall_runs_the_stored_plan_as_a_job_and_is_audited_with_the_planId()
    {
        var planLog = Path.Combine(TestPaths.NewTempDirectory(), "plans.txt");
        await using var server = await ServerHarness.StartAsync("list", v => v["BCD_PLANLOG"] = planLog);
        var planId = await PreviewUninstallAsync(server);

        var applied = await server.Client.CallToolAsync("uninstall_apps", new Dictionary<string, object?> { ["planId"] = planId });

        Assert.NotEqual(true, applied.IsError);
        var start = Json(applied);
        Assert.Equal("running", start.GetProperty("status").GetString());
        Assert.Equal(new[] { "bc-a" }, start.GetProperty("containers").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal("uninstall_apps", start.GetProperty("operation").GetString());
        Assert.Equal(planId, start.GetProperty("planId").GetString());
        Assert.Equal("get_job_status", start.GetProperty("pollWith").GetString());
        var jobId = start.GetProperty("jobId").GetString()!;

        var job = await WaitForJobAsync(server, jobId);

        Assert.Equal("succeeded", job.GetProperty("status").GetString());
        var result = job.GetProperty("steps")[0].GetProperty("result");
        Assert.Equal("done", result.GetProperty("perApp")[0].GetProperty("outcome").GetString());

        // PowerShell received exactly the plan the server stored (with its fingerprint), not anything from the agent.
        var plan = JsonDocument.Parse(File.ReadAllText(planLog).Trim()).RootElement;
        Assert.Equal("fp-uninstall-1", plan.GetProperty("fingerprint").GetString());
        Assert.Equal("uninstall", plan.GetProperty("operation").GetString());

        var audit = TestPaths.ReadAllLinesShared(Directory.GetFiles(Path.Combine(server.DataPath, "audit"), "audit-*.jsonl").Single());
        Assert.Equal(2, audit.Length);
        Assert.Contains("\"tool\":\"uninstall_apps\"", audit[0]);
        Assert.Contains(planId, audit[0]);
        // The start record says what the plan changes (plans are in memory only, the audit file outlives them).
        Assert.True(JsonDocument.Parse(audit[0]).RootElement.GetProperty("plan").GetArrayLength() > 0, "the start record carries the plan summary");
        Assert.Contains("\"outcome\":\"succeeded\"", audit[1]);
        Assert.Contains(planId, audit[1]);
    }

    [PowerShellFact]
    public async Task Plans_are_single_use_and_checked_for_the_operation()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var planId = await PreviewUninstallAsync(server);

        var wrongOperation = await server.Client.CallToolAsync("install_apps", new Dictionary<string, object?> { ["planId"] = planId });
        var first = await server.Client.CallToolAsync("uninstall_apps", new Dictionary<string, object?> { ["planId"] = planId });
        await WaitForJobAsync(server, Json(first).GetProperty("jobId").GetString()!);
        var second = await server.Client.CallToolAsync("uninstall_apps", new Dictionary<string, object?> { ["planId"] = planId });
        var unknown = await server.Client.CallToolAsync("uninstall_apps", new Dictionary<string, object?> { ["planId"] = new string('0', 32) });
        var malformed = await server.Client.CallToolAsync("uninstall_apps", new Dictionary<string, object?> { ["planId"] = "../../etc" });
        var missing = await server.Client.CallToolAsync("uninstall_apps");

        Assert.True(wrongOperation.IsError);
        Assert.Contains("uninstall preview", Text(wrongOperation));
        Assert.NotEqual(true, first.IsError);
        Assert.True(second.IsError);
        Assert.Contains("already used", Text(second));
        Assert.True(unknown.IsError);
        Assert.Contains("unknown planId", Text(unknown));
        Assert.True(malformed.IsError);
        Assert.True(missing.IsError);
        Assert.All(new[] { wrongOperation, second, unknown, malformed, missing }, r => Assert.Contains("preview_", Text(r)));
    }

    [PowerShellFact]
    public async Task Apply_tools_accept_no_free_form_action_list()
    {
        await using var server = await ServerHarness.StartAsync("list");

        var tools = await server.Client.ListToolsAsync();

        foreach (var name in new[] { "uninstall_apps", "install_apps" })
        {
            var schema = tools.Single(t => t.Name == name).JsonSchema;
            var properties = schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToArray();
            Assert.Equal(new[] { "planId" }, properties);
        }
    }

    [PowerShellFact]
    public async Task A_failing_apply_stops_and_the_job_reports_partial_progress_per_app()
    {
        await using var server = await ServerHarness.StartAsync("applyfail");
        var planId = await PreviewUninstallAsync(server);

        var applied = await server.Client.CallToolAsync("uninstall_apps", new Dictionary<string, object?> { ["planId"] = planId });
        var job = await WaitForJobAsync(server, Json(applied).GetProperty("jobId").GetString()!);

        Assert.Equal("failed", job.GetProperty("status").GetString());
        Assert.True(job.GetProperty("partiallySucceeded").GetBoolean());
        Assert.Contains("sync failed", job.GetProperty("error").GetString());
        var perApp = job.GetProperty("steps")[0].GetProperty("result").GetProperty("perApp").EnumerateArray().Select(a => a.GetProperty("outcome").GetString()).ToArray();
        Assert.Equal(new[] { "done", "failed", "notRun" }, perApp);
    }

    [PowerShellFact]
    public async Task Install_preview_and_apply_work_end_to_end()
    {
        var planLog = Path.Combine(TestPaths.NewTempDirectory(), "plans.txt");
        await using var server = await ServerHarness.StartAsync("list", v => v["BCD_PLANLOG"] = planLog);
        var id = await NewSelectionAsync(server);

        var preview = await server.Client.CallToolAsync("preview_install_apps", InstallArgs(id));

        Assert.NotEqual(true, preview.IsError);
        var root = Json(preview);
        Assert.Equal("install", root.GetProperty("operation").GetString());
        Assert.Equal(@"C:\Apps\MyApp", root.GetProperty("folderPath").GetString());
        Assert.True(root.GetProperty("unpublishOld").GetBoolean()); // default true, like the reference
        Assert.False(root.TryGetProperty("fingerprint", out _));
        var planId = root.GetProperty("planId").GetString()!;

        var applied = await server.Client.CallToolAsync("install_apps", new Dictionary<string, object?> { ["planId"] = planId });
        var job = await WaitForJobAsync(server, Json(applied).GetProperty("jobId").GetString()!);

        Assert.Equal("succeeded", job.GetProperty("status").GetString());
        Assert.Equal("install_apps", job.GetProperty("operation").GetString());
        Assert.Equal("fp-install-1", JsonDocument.Parse(File.ReadAllText(planLog).Trim()).RootElement.GetProperty("fingerprint").GetString());
    }

    [PowerShellFact]
    public async Task A_busy_container_rejects_the_apply_and_the_plan_stays_usable()
    {
        await using var server = await ServerHarness.StartAsync("applyslow");
        var first = await PreviewUninstallAsync(server);
        var second = await PreviewUninstallAsync(server);

        var started = await server.Client.CallToolAsync("uninstall_apps", new Dictionary<string, object?> { ["planId"] = first });
        var busy = await server.Client.CallToolAsync("uninstall_apps", new Dictionary<string, object?> { ["planId"] = second });

        Assert.NotEqual(true, started.IsError);
        var jobId = Json(started).GetProperty("jobId").GetString()!;
        Assert.True(busy.IsError);
        Assert.Contains("busy", Text(busy));
        Assert.Contains(jobId, Text(busy));

        await WaitForJobAsync(server, jobId);
        var retry = await server.Client.CallToolAsync("uninstall_apps", new Dictionary<string, object?> { ["planId"] = second });

        Assert.NotEqual(true, retry.IsError); // the rejected apply did not use up the plan
    }

    private static McpClientOptions Elicit(Func<ElicitRequestParams, ElicitResult> answer) => new()
    {
        Handlers = new McpClientHandlers { ElicitationHandler = (request, _) => ValueTask.FromResult(answer(request!)) },
    };

    [PowerShellFact]
    public async Task With_elicitation_the_user_is_asked_to_confirm_and_a_decline_changes_nothing()
    {
        var confirm = false;
        var confirmations = new List<string>();
        var options = Elicit(request =>
        {
            if (request.RequestedSchema!.Properties.ContainsKey("confirm"))
            {
                confirmations.Add(request.Message);
                return new ElicitResult { Action = "accept", Content = new Dictionary<string, JsonElement> { ["confirm"] = JsonSerializer.SerializeToElement(confirm) } };
            }

            return new ElicitResult { Action = "accept", Content = new Dictionary<string, JsonElement> { ["containers"] = JsonSerializer.SerializeToElement("bc-a") } };
        });
        await using var server = await ServerHarness.StartAsync("list", clientOptions: options);
        var id = await NewSelectionAsync(server);
        var preview = await server.Client.CallToolAsync("preview_uninstall_apps", UninstallArgs(id));
        var planId = Json(preview).GetProperty("planId").GetString()!;
        Assert.Equal("form", Json(preview).GetProperty("confirmBy").GetString());
        Assert.Contains("do not ask in chat", Summary(preview));
        Assert.Contains("Do not ask in chat", Json(preview).GetProperty("next").GetString());

        var declined = await server.Client.CallToolAsync("uninstall_apps", new Dictionary<string, object?> { ["planId"] = planId });

        Assert.NotEqual(true, declined.IsError);
        Assert.True(Json(declined).GetProperty("cancelled").GetBoolean());
        Assert.False(Json(declined).TryGetProperty("jobId", out _));
        // S9: the prompt is the only server-enforced consent, so it shows the plan's own summary lines, not just a count.
        var prompt = Assert.Single(confirmations);
        Assert.Contains("Uninstall apps in container 'bc-a'", prompt);
        Assert.Contains("uninstall", prompt.Split('\n', 2)[1]); // the plan summary line follows the question
        Assert.Empty(Json(await server.Client.CallToolAsync("list_jobs")).GetProperty("jobs").EnumerateArray());

        // A decline does not use up the plan: confirming later applies it.
        confirm = true;
        var accepted = await server.Client.CallToolAsync("uninstall_apps", new Dictionary<string, object?> { ["planId"] = planId });

        Assert.NotEqual(true, accepted.IsError);
        var job = await WaitForJobAsync(server, Json(accepted).GetProperty("jobId").GetString()!);
        Assert.Equal("succeeded", job.GetProperty("status").GetString());
    }

    /// <summary>
    /// A raw JSON-RPC client over stdio: it advertises form elicitation, answers the container picker, and answers the apply
    /// confirmation form with <see cref="ConfirmError"/> (a JSON-RPC error code) until <see cref="FormWorks"/> is set.
    /// </summary>
    private sealed class RawClient : IAsyncDisposable
    {
        private readonly System.Diagnostics.Process _process;
        private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(120));
        private int _nextId = 1;

        private RawClient(System.Diagnostics.Process process, string dataPath)
        {
            _process = process;
            DataPath = dataPath;
        }

        public string DataPath { get; }

        public int ConfirmError { get; set; } = -32601;

        public bool FormWorks { get; set; }

        public int ConfirmationsAsked { get; private set; }

        public static async Task<RawClient> StartAsync()
        {
            var environment = ServerHarness.Environment("list");
            var info = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new System.Text.UTF8Encoding(false),
            };
            info.ArgumentList.Add(ServerHarness.ServerDll);
            foreach (var pair in environment)
            {
                info.Environment[pair.Key] = pair.Value;
            }

            var client = new RawClient(System.Diagnostics.Process.Start(info)!, environment["BCDOCKYARD_TESTONLY_DATA_PATH"]!);
            _ = client._process.StandardError.ReadToEndAsync();
            await client.SendAsync("initialize", new { protocolVersion = "2025-06-18", capabilities = new { elicitation = new { form = new { } } }, clientInfo = new { name = "raw", version = "1" } });
            await client._process.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
            return client;
        }

        /// <summary>Calls a tool; returns (isError, text of the last content block).</summary>
        public async Task<(bool IsError, string Text)> CallToolAsync(string name, object arguments)
        {
            var result = (await SendAsync("tools/call", new { name, arguments })).GetProperty("result");
            var isError = result.TryGetProperty("isError", out var e) && e.GetBoolean();
            return (isError, result.GetProperty("content").EnumerateArray().Last().GetProperty("text").GetString()!);
        }

        private async Task<JsonElement> SendAsync(string method, object @params)
        {
            var id = _nextId++;
            await _process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params }));
            await _process.StandardInput.FlushAsync(_timeout.Token);
            while (true)
            {
                var line = await _process.StandardOutput.ReadLineAsync(_timeout.Token);
                Assert.NotNull(line);
                var doc = JsonDocument.Parse(line!).RootElement.Clone();
                if (doc.TryGetProperty("method", out var m) && m.GetString() == "elicitation/create")
                {
                    var requestId = doc.GetProperty("id").Clone();
                    var properties = doc.GetProperty("params").GetProperty("requestedSchema").GetProperty("properties");
                    object reply;
                    if (properties.TryGetProperty("confirm", out _))
                    {
                        ConfirmationsAsked++;
                        reply = FormWorks
                            ? new { jsonrpc = "2.0", id = requestId, result = new { action = "accept", content = new { confirm = true } } }
                            : new { jsonrpc = "2.0", id = requestId, error = new { code = ConfirmError, message = "form failed" } };
                    }
                    else
                    {
                        reply = new { jsonrpc = "2.0", id = requestId, result = new { action = "accept", content = new { containers = "bc-a" } } };
                    }

                    await _process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(reply));
                    await _process.StandardInput.FlushAsync(_timeout.Token);
                    continue;
                }

                if (doc.TryGetProperty("id", out var got) && got.ValueKind == JsonValueKind.Number && got.GetInt32() == id)
                {
                    return doc;
                }
            }
        }

        public async Task<string> PreviewUninstallAsync()
        {
            var list = await CallToolAsync("list_containers", new { });
            var selectionId = JsonDocument.Parse(list.Text).RootElement.GetProperty("selectionId").GetString();
            var preview = await CallToolAsync("preview_uninstall_apps", new { selectionId, container = "bc-a", appIds = new[] { AppA } });
            return JsonDocument.Parse(preview.Text).RootElement.GetProperty("planId").GetString()!;
        }

        public async ValueTask DisposeAsync()
        {
            _process.StandardInput.Close();
            Assert.True(_process.WaitForExit(TimeSpan.FromSeconds(60)));
            _process.Dispose();
            _timeout.Dispose();
        }
    }

    [PowerShellFact]
    public async Task When_the_client_cannot_show_the_promised_form_the_plan_switches_to_chat_and_the_switch_is_audited()
    {
        await using var client = await RawClient.StartAsync(); // answers the confirmation form with -32601 MethodNotFound
        var planId = await client.PreviewUninstallAsync();

        var refused = await client.CallToolAsync("uninstall_apps", new { planId });

        Assert.True(refused.IsError);
        Assert.Contains("The confirmation form could not be shown. Ask the user in chat; call apply again only after an explicit yes.", refused.Text);
        var audit = TestPaths.ReadAllLinesShared(Directory.GetFiles(Path.Combine(client.DataPath, "audit"), "audit-*.jsonl").Single());
        Assert.Contains("\"outcome\":\"confirmationDowngraded\"", Assert.Single(audit));

        // The plan is now confirmed by chat: the form is not asked again (it would fail again), the apply proceeds.
        var retry = await client.CallToolAsync("uninstall_apps", new { planId });

        Assert.False(retry.IsError);
        Assert.Equal(1, client.ConfirmationsAsked);
    }

    [PowerShellFact]
    public async Task Any_other_form_error_fails_closed_and_the_next_apply_asks_again()
    {
        // D54: a client that can show forms but fails (here: JSON-RPC internal error) must not turn into chat confirmation.
        await using var client = await RawClient.StartAsync();
        client.ConfirmError = -32603;
        var planId = await client.PreviewUninstallAsync();

        var failed = await client.CallToolAsync("uninstall_apps", new { planId });

        Assert.True(failed.IsError);
        Assert.Contains("The confirmation form failed, so nothing was changed.", failed.Text);
        Assert.DoesNotContain("chat", failed.Text);
        Assert.False(Directory.Exists(Path.Combine(client.DataPath, "audit")) && Directory.GetFiles(Path.Combine(client.DataPath, "audit")).Length > 0);

        client.FormWorks = true;
        var retry = await client.CallToolAsync("uninstall_apps", new { planId });

        Assert.False(retry.IsError);
        Assert.Equal(2, client.ConfirmationsAsked); // the form was shown again, not skipped
    }

    [PowerShellFact]
    public async Task A_preview_that_times_out_names_no_setting_in_its_hint()
    {
        await using var server = await ServerHarness.StartAsync("jobsleep", v => v["BCDOCKYARD_TESTONLY_TIMEOUT_SECONDS"] = "3");
        var id = await NewSelectionAsync(server);

        var preview = await server.Client.CallToolAsync("preview_uninstall_apps", UninstallArgs(id));

        Assert.True(preview.IsError);
        Assert.Contains("timed out after 3 s", Text(preview));
        Assert.DoesNotContain("BCDOCKYARD_", Text(preview));
    }
}
