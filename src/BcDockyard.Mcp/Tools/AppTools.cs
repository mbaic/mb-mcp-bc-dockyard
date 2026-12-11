using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using BcDockyard.Mcp.Jobs;
using BcDockyard.Mcp.Options;
using BcDockyard.Mcp.Plans;
using BcDockyard.Mcp.PowerShell;
using BcDockyard.Mcp.Security;
using BcDockyard.Mcp.Validation;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BcDockyard.Mcp.Tools;

/// <summary>
/// App install and uninstall with the mandatory preview → apply pattern (docs/requirements.md section 3). The preview reads the current state,
/// builds the exact action list and a state fingerprint (PowerShell side) and stores the plan server-side. The apply tools accept
/// only a planId: the action list can never come from the agent. The PowerShell side recomputes the fingerprint before it
/// changes anything. Apply runs as a job with the container lock held and stops at the first failure.
/// </summary>
[McpServerToolType]
public sealed class AppTools
{
    private const string Rule = "Needs a selectionId from list_containers; never choose for the user. ";
    private const string ConfirmRule = "Only call after showing the preview summary; if the preview said confirmBy 'chat', also wait for the user's explicit yes. ";
    private const int MaxPlanJsonChars = 900_000;

    private readonly ToolContext _context;
    private readonly IPowerShellRunner _runner;
    private readonly ServerOptions _options;
    private readonly PlanStore _plans;
    private readonly JobManager _jobs;
    private readonly AuditLog _audit;

    public AppTools(ToolContext context, IPowerShellRunner runner, ServerOptions options, PlanStore plans, JobManager jobs, AuditLog audit)
    {
        _context = context;
        _runner = runner;
        _options = options;
        _plans = plans;
        _jobs = jobs;
        _audit = audit;
    }

    [McpServerTool(Name = "preview_uninstall_apps", Title = "Preview app uninstall", ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Plan to uninstall (optionally unpublish) apps of ONE chosen container; changes nothing. App data is kept; Microsoft apps and apps other apps depend on are blocked. " +
                 "Returns a planId and a summary to show the user. " + Rule + "appIds are GUIDs from list_apps.")]
    public async Task<CallToolResult> PreviewUninstallApps(
        McpServer server,
        [Description("From list_containers.")] string? selectionId = null,
        [Description("One container name from that list.")] string? container = null,
        [Description("App ids (GUIDs) from list_apps.")] string[]? appIds = null,
        [Description("Tenant (default: default).")] string? tenant = null,
        [Description("Also unpublish (default false).")] bool unpublish = false,
        CancellationToken cancellationToken = default)
    {
        var ids = InputValidator.ValidateAppIds("appIds", appIds, out var normalized);
        if (!ids.IsValid)
        {
            return ToolResults.Error(ids.Error!);
        }

        var resolvedTenant = _context.ResolveTenant(tenant, out var tenantError);
        if (tenantError is not null)
        {
            return tenantError;
        }

        return await PreviewAsync(
            server,
            "preview_uninstall_apps",
            "uninstall",
            selectionId,
            container,
            resolvedTenant!,
            name => new Dictionary<string, object?> { ["Name"] = name, ["Tenant"] = resolvedTenant, ["AppId"] = normalized.ToArray(), ["Unpublish"] = unpublish },
            plan => plan.TryGetProperty("actions", out var actions) && actions.ValueKind == JsonValueKind.Array &&
                    actions.EnumerateArray().Any(a => a.ValueKind == JsonValueKind.Object && a.TryGetProperty("action", out var kind) && kind.ValueKind == JsonValueKind.String && kind.GetString() != "none"),
            "Nothing to uninstall or unpublish for the selected apps.",
            cancellationToken).ConfigureAwait(false);
    }

    [McpServerTool(Name = "uninstall_apps", Title = "Uninstall apps (apply plan)", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Applies a preview_uninstall_apps plan (stops at the first failure; app data is never deleted). " + ConfirmRule +
                 "Takes only the planId; rejected if the plan is unknown, expired (10 min), used, or the container changed. Waits up to 20 s, else returns a jobId for get_job_status.")]
    public Task<CallToolResult> UninstallApps(
        McpServer server,
        [Description("planId returned by preview_uninstall_apps.")] string? planId = null,
        CancellationToken cancellationToken = default) =>
        ApplyAsync(server, "uninstall_apps", "uninstall", "preview_uninstall_apps", planId, cancellationToken);

    [McpServerTool(Name = "preview_install_apps", Title = "Preview app install", ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Plan to install or upgrade the .app files of a local folder in ONE chosen container; changes nothing. Returns a planId and a summary to show the user, " +
                 "or 'nothing to install'. " + Rule + "folderPath is an absolute local path such as C:\\Apps\\MyApp (1-50 .app files).")]
    public async Task<CallToolResult> PreviewInstallApps(
        McpServer server,
        [Description("From list_containers.")] string? selectionId = null,
        [Description("One container name from that list.")] string? container = null,
        [Description("Absolute local folder, e.g. C:\\Apps\\MyApp.")] string? folderPath = null,
        [Description("Tenant (default: default).")] string? tenant = null,
        [Description("Unpublish superseded versions after all installs succeeded (default true).")] bool unpublishOld = true,
        CancellationToken cancellationToken = default)
    {
        var folder = InputValidator.ValidateFolderPath("folderPath", folderPath);
        if (!folder.IsValid)
        {
            return ToolResults.Error(folder.Error!);
        }

        var resolvedTenant = _context.ResolveTenant(tenant, out var tenantError);
        if (tenantError is not null)
        {
            return tenantError;
        }

        return await PreviewAsync(
            server,
            "preview_install_apps",
            "install",
            selectionId,
            container,
            resolvedTenant!,
            name => new Dictionary<string, object?> { ["Name"] = name, ["Tenant"] = resolvedTenant, ["FolderPath"] = folderPath, ["UnpublishOld"] = unpublishOld },
            plan => plan.TryGetProperty("actions", out var actions) && actions.ValueKind == JsonValueKind.Array && actions.GetArrayLength() > 0,
            "Nothing to install: every app in the folder is already installed in the same or a newer version.",
            cancellationToken).ConfigureAwait(false);
    }

    [McpServerTool(Name = "install_apps", Title = "Install apps (apply plan)", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Applies a preview_install_apps plan (dependency order, stops at the first failure; upgrades cannot be undone). " + ConfirmRule +
                 "Takes only the planId; rejected if the plan is unknown, expired (10 min), used, or the container or .app files changed. Waits up to 20 s, else returns a jobId for get_job_status.")]
    public Task<CallToolResult> InstallApps(
        McpServer server,
        [Description("planId returned by preview_install_apps.")] string? planId = null,
        CancellationToken cancellationToken = default) =>
        ApplyAsync(server, "install_apps", "install", "preview_install_apps", planId, cancellationToken);

    private async Task<CallToolResult> PreviewAsync(
        McpServer server,
        string operation,
        string planOperation,
        string? selectionId,
        string? container,
        string tenant,
        Func<string, Dictionary<string, object?>> parametersFor,
        Func<JsonElement, bool> hasWork,
        string nothingToDo,
        CancellationToken ct)
    {
        var resolution = await _context.ResolveSingleAsync(server, selectionId, container, ct).ConfigureAwait(false);
        if (resolution.Failure is not null)
        {
            return resolution.Failure;
        }

        var name = resolution.Selection!.Containers[0];
        var result = await _runner.RunAsync(operation, parametersFor(name), _options.PreviewTimeout, ct).ConfigureAwait(false);
        if (!result.Ok)
        {
            return ToolResults.FromFailure(result);
        }

        if (result.Data is not { ValueKind: JsonValueKind.Object } plan ||
            !plan.TryGetProperty("summary", out var summaryLines) || summaryLines.ValueKind != JsonValueKind.Array ||
            !plan.TryGetProperty("fingerprint", out var fingerprint) ||
            fingerprint.ValueKind != JsonValueKind.String)
        {
            return ToolResults.Error("The PowerShell module returned a preview in an unexpected shape.", "Update bc-dockyard and its PowerShell module to matching versions.");
        }

        var view = JsonNode.Parse(plan.GetRawText())!.AsObject();
        view.Remove("fingerprint");
        view["untrustedContent"] = true;

        var blocked = plan.TryGetProperty("blocked", out var blockedList) && blockedList.ValueKind == JsonValueKind.Array && blockedList.GetArrayLength() > 0;
        if (blocked)
        {
            var reasons = string.Join('\n', blockedList.EnumerateArray().Select(b => "- " + (b.ValueKind == JsonValueKind.String ? b.GetString() : b.GetRawText())));
            return ToolResults.Ok(Reordered(new JsonObject
            {
                ["canApply"] = false,
                ["message"] = "The plan is blocked and cannot be applied; no planId was issued. Show the blocked reasons to the user.",
            }, view), "Blocked, nothing can be applied:\n" + reasons);
        }

        if (!hasWork(plan))
        {
            return ToolResults.Ok(Reordered(new JsonObject { ["canApply"] = false, ["message"] = nothingToDo }, view), nothingToDo);
        }

        var json = plan.GetRawText();
        if (json.Length > MaxPlanJsonChars)
        {
            return ToolResults.Error("The plan is too large to store.", "Select fewer apps or a folder with fewer .app files.");
        }

        var confirmBy = ApplyConfirmation.IsAvailable(server) ? "form" : "chat";
        var stored = _plans.Create(planOperation, name, tenant, json, confirmBy);
        var applyTool = planOperation == "uninstall" ? "uninstall_apps" : "install_apps";
        var planSummary = string.Join('\n', summaryLines.EnumerateArray().Where(l => l.ValueKind == JsonValueKind.String).Select(l => l.GetString()));
        return ToolResults.Ok(Reordered(new JsonObject
        {
            ["planId"] = stored.PlanId,
            ["expiresUtc"] = stored.ExpiresUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["canApply"] = true,
            ["confirmBy"] = confirmBy,
            ["next"] = confirmBy == "form"
                ? $"Show 'summary' to the user, then call {applyTool} with this planId. Do not ask in chat: the user is asked to confirm in a form. The plan is single use and valid for 10 minutes."
                : $"Show 'summary' to the user, ask for an explicit yes, then call {applyTool} with this planId. The plan is single use and valid for 10 minutes.",
        }, view), planSummary + "\nNothing has been changed yet. " + (confirmBy == "form"
            ? $"Show this to the user, then call {applyTool}; do not ask in chat, the user is asked to confirm in a form."
            : $"Show this to the user, ask for an explicit yes, then call {applyTool}."));
    }

    private async Task<CallToolResult> ApplyAsync(McpServer server, string operation, string planOperation, string previewTool, string? planId, CancellationToken ct)
    {
        if (!InputValidator.IsValidPlanId(planId))
        {
            return ToolResults.Error($"Parameter 'planId' must be the 32-character id returned by {previewTool}.", $"Call {previewTool}, show the summary to the user and ask for confirmation.");
        }

        var consumed = _plans.TryConsume(planId!, planOperation);
        if (consumed.Plan is null)
        {
            return ToolResults.Error($"The plan cannot be applied: {consumed.Rejection}.", $"Call {previewTool} again, show the summary to the user and ask for confirmation.");
        }

        var plan = consumed.Plan;
        Confirmation confirmed;
        try
        {
            confirmed = plan.ConfirmBy == "form" ? await ApplyConfirmation.AskAsync(server, ConfirmationText(plan), ct).ConfigureAwait(false) : Confirmation.Confirmed;
        }
        catch (OperationCanceledException)
        {
            // The client cancelled the call while the form was open: nothing was applied, so the plan stays usable.
            _plans.Release(plan.PlanId);
            throw;
        }

        if (confirmed == Confirmation.Unsupported)
        {
            // The client says it cannot show forms (D45, narrowed by D54): never run unconfirmed. Switch this plan to chat
            // confirmation so the agent can ask in chat and apply again (no dead end). Audited, because the user's consent now
            // reaches the server only through the agent. The plan stays reserved until the audit record is written (fail closed).
            try
            {
                _audit.Write(new AuditEntry(operation, new[] { plan.Container }, "confirmationDowngraded", PlanId: plan.PlanId, Detail: "The client cannot show forms; confirmation switched to chat."));
            }
            catch (AuditException ex)
            {
                return ToolResults.Error(ex.Message, "Fix the permissions of the audit folder (%LOCALAPPDATA%\\bc-dockyard\\audit) and run the preview again.");
            }

            _plans.SwitchToChat(plan.PlanId);
            return ToolResults.Error("The confirmation form could not be shown. Ask the user in chat; call apply again only after an explicit yes.", "The plan is still valid and is now confirmed by chat: after the user's explicit yes, call the same apply tool again with this planId.");
        }

        if (confirmed == Confirmation.Failed)
        {
            // Any other failure (client error, transport problem) fails closed: nothing runs and the plan keeps form confirmation.
            _plans.Release(plan.PlanId);
            return ToolResults.Error("The confirmation form failed, so nothing was changed.", "Call the same apply tool again with this planId to show the form again. If it keeps failing, tell the user.");
        }

        if (confirmed == Confirmation.Declined)
        {
            // Nothing was applied: the plan stays usable until it expires.
            _plans.Release(plan.PlanId);
            return ToolResults.Ok(new JsonObject
            {
                ["cancelled"] = true,
                ["message"] = "The user did not confirm in the client; nothing was changed. The plan stays valid until it expires.",
                ["planId"] = plan.PlanId,
            });
        }

        var parameters = new Dictionary<string, object?> { ["Tenant"] = plan.Tenant, ["PlanJson"] = plan.PlanJson };
        var started = _jobs.StartJob(new JobRequest(operation, new[] { plan.Container }, parameters, plan.PlanId, "plan", SummaryLines(plan)));
        if (!started.Started)
        {
            // The job never started, so the plan was not used.
            _plans.Release(plan.PlanId);
            return ToolResults.Error(started.Error ?? "The job could not be started.", started.Hint);
        }

        return await JobTools.WaitAndDescribeAsync(_jobs, _options, started.Job!, new JsonObject { ["planId"] = plan.PlanId }, ct).ConfigureAwait(false);
    }

    // The plan's summary lines (what will change), for the audit record. Empty when the plan has none.
    private static IReadOnlyList<string> SummaryLines(StoredPlan plan)
    {
        try
        {
            using var doc = JsonDocument.Parse(plan.PlanJson);
            return doc.RootElement.TryGetProperty("summary", out var summary) && summary.ValueKind == JsonValueKind.Array
                ? summary.EnumerateArray().Where(l => l.ValueKind == JsonValueKind.String).Select(l => l.GetString()!).Take(110).ToList()
                : Array.Empty<string>();
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    // The yes/no prompt is the only server-enforced consent, so it shows what will change: the first lines of the plan's own
    // summary (the same lines the audit log keeps), cut to 500 characters.
    private const int ConfirmationLines = 8;
    private const int ConfirmationMaxLength = 500;

    private static string ConfirmationText(StoredPlan plan)
    {
        var verb = plan.Operation == "uninstall" ? "Uninstall apps" : "Install apps";
        var head = $"{verb} in container '{plan.Container}' (tenant '{plan.Tenant}')?";
        var lines = SummaryLines(plan).Where(l => !string.IsNullOrWhiteSpace(l)).Take(ConfirmationLines).ToList();
        var text = lines.Count == 0 ? head : head + "\n" + string.Join('\n', lines);
        return text.Length <= ConfirmationMaxLength ? text : text[..ConfirmationMaxLength];
    }

    // Puts the leading fields first, then every field of the plan view.
    private static JsonObject Reordered(JsonObject head, JsonObject view)
    {
        foreach (var property in view.ToList())
        {
            view.Remove(property.Key);
            head[property.Key] = property.Value;
        }

        return head;
    }
}

/// <summary>
/// The yes/no confirmation through MCP form elicitation (docs/requirements.md section 3). The preview announces it as confirmBy "form" when
/// the client supports it; the agent then does not ask in chat. Returns null when the form cannot be shown.
/// </summary>
/// <summary>Outcome of the apply confirmation form.</summary>
internal enum Confirmation
{
    Confirmed,
    Declined,

    /// <summary>The client cannot show forms (not advertised, or it answered "method not found"): confirmation may move to chat.</summary>
    Unsupported,

    /// <summary>Any other error: fail closed, nothing runs.</summary>
    Failed,
}

internal static class ApplyConfirmation
{
    private const string Field = "confirm";

    /// <summary>True when the connected client advertises form elicitation.</summary>
    public static bool IsAvailable(McpServer server) => Selection.McpElicitationPrompter.SupportsForms(server);

    public static async Task<Confirmation> AskAsync(McpServer server, string message, CancellationToken cancellationToken)
    {
        if (!IsAvailable(server))
        {
            return Confirmation.Unsupported;
        }

        var request = new ElicitRequestParams
        {
            Message = message,
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                {
                    [Field] = new ElicitRequestParams.BooleanSchema { Title = "Apply now", Description = "Check to apply the previewed plan.", Default = false },
                },
                Required = new List<string> { Field },
            },
        };

        try
        {
            var result = await server.ElicitAsync(request, cancellationToken).ConfigureAwait(false);
            if (!result.IsAccepted)
            {
                return Confirmation.Declined;
            }

            return result.Content is not null && result.Content.TryGetValue(Field, out var value) && value.ValueKind == JsonValueKind.True
                ? Confirmation.Confirmed
                : Confirmation.Declined;
        }
        catch (Exception ex) when (IsCapabilityError(ex))
        {
            return Confirmation.Unsupported;
        }
        catch (Exception ex) when (ex is McpException or JsonException or InvalidOperationException)
        {
            // Includes an InvalidOperationException after the capability check (for example a transport that is shutting down):
            // that is not "the client cannot show forms", so it must not open the chat path.
            return Confirmation.Failed;
        }
    }

    // Only "the client cannot do this" may move confirmation to chat. AskAsync checks the advertised capability first; a client
    // that advertised it but has no handler answers JSON-RPC -32601 (MethodNotFound).
    private static bool IsCapabilityError(Exception ex) =>
        ex is NotSupportedException
        || ex is McpProtocolException { ErrorCode: McpErrorCode.MethodNotFound or McpErrorCode.MissingRequiredClientCapability };
}
