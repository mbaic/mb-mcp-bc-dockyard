using System.Text.Json;
using System.Text.Json.Nodes;
using BcDockyard.Mcp.Options;
using BcDockyard.Mcp.PowerShell;
using BcDockyard.Mcp.Selection;
using BcDockyard.Mcp.Validation;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BcDockyard.Mcp.Tools;

/// <summary>
/// Shared flow of every container tool (docs/requirements.md section 4): validate the tool's own parameters, resolve the mandatory
/// container selection (names from the list snapshot, the user's picker where the client supports it), check that the containers still exist, run the
/// operation per container and build the per-container result. Never throws.
/// </summary>
public sealed class ToolContext
{
    private readonly ServerOptions _options;
    private readonly IPowerShellRunner _runner;
    private readonly ContainerSelectionService _selection;
    private readonly IContainerLister _lister;

    public ToolContext(ServerOptions options, IPowerShellRunner runner, ContainerSelectionService selection, IContainerLister lister)
    {
        _options = options;
        _runner = runner;
        _selection = selection;
        _lister = lister;
    }

    public ServerOptions Options => _options;

    /// <summary>The tenant to use: the argument when given (validated), else the configured default.</summary>
    public string? ResolveTenant(string? tenant, out CallToolResult? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(tenant))
        {
            return ServerOptions.DefaultTenant;
        }

        var check = InputValidator.ValidateTenant("tenant", tenant);
        if (!check.IsValid)
        {
            error = ToolResults.Error(check.Error!);
            return null;
        }

        return tenant;
    }

    public CallToolResult? CheckRange(string parameter, int value, int min, int max)
    {
        var check = InputValidator.ValidateRange(parameter, value, min, max);
        return check.IsValid ? null : ToolResults.Error(check.Error!);
    }

    /// <summary>Outcome of the selection step: either a result to return as is, or the resolved containers.</summary>
    public sealed record Resolution(CallToolResult? Failure, ContainerSelection? Selection);

    /// <summary>The mandatory container selection (docs/requirements.md section 4) for a state-changing single-container tool; the selectionId is used up.</summary>
    public Task<Resolution> ResolveSingleAsync(McpServer server, string? selectionId, string? container, CancellationToken ct) =>
        ResolveAsync(PrompterFor(server), multi: false, selectionId, container, null, false, ct, singleUse: true);

    /// <summary>Tools that take <c>containers</c> / <c>all</c>. Results are per container (docs/requirements.md section 4).</summary>
    public Task<CallToolResult> RunMultiAsync(
        McpServer server,
        string operation,
        string? selectionId,
        IReadOnlyList<string>? containers,
        bool all,
        Func<string, Dictionary<string, object?>> parametersFor,
        CancellationToken cancellationToken) =>
        RunMultiAsync(PrompterFor(server), operation, selectionId, containers, all, parametersFor, cancellationToken);

    /// <summary>Same, with an explicit prompter (tests use a fake client).</summary>
    public Task<CallToolResult> RunMultiAsync(
        IUserChoicePrompter prompter,
        string operation,
        string? selectionId,
        IReadOnlyList<string>? containers,
        bool all,
        Func<string, Dictionary<string, object?>> parametersFor,
        CancellationToken cancellationToken) =>
        RunAsync(prompter, operation, multi: true, selectionId, null, containers, all, parametersFor, cancellationToken);

    /// <summary>Tools that take exactly one <c>container</c>.</summary>
    public Task<CallToolResult> RunSingleAsync(
        McpServer server,
        string operation,
        string? selectionId,
        string? container,
        Func<string, Dictionary<string, object?>> parametersFor,
        CancellationToken cancellationToken) =>
        RunAsync(PrompterFor(server), operation, multi: false, selectionId, container, null, false, parametersFor, cancellationToken);

    private static IUserChoicePrompter PrompterFor(McpServer server)
    {
        IUserChoicePrompter prompter = new McpElicitationPrompter(server);
        return prompter.IsAvailable ? prompter : new NoPrompter();
    }

    private async Task<Resolution> ResolveAsync(
        IUserChoicePrompter prompter,
        bool multi,
        string? selectionId,
        string? container,
        IReadOnlyList<string>? containers,
        bool all,
        CancellationToken ct,
        bool singleUse = false)
    {
        var outcome = await _selection.ResolveAsync(prompter, multi, selectionId, container, containers, all, _lister.ListNamesAsync, ct, singleUse).ConfigureAwait(false);
        return ToResolution(outcome);
    }

    private static Resolution ToResolution(SelectionOutcome outcome) =>
        outcome.Kind switch
        {
            SelectionKind.Invalid => new Resolution(ToolResults.Error(outcome.Error!), null),
            SelectionKind.Cancelled => new Resolution(ToolResults.Ok(new JsonObject { ["cancelled"] = true, ["message"] = outcome.Error }), null),
            _ => new Resolution(null, outcome.Selection),
        };

    private async Task<CallToolResult> RunAsync(
        IUserChoicePrompter prompter,
        string operation,
        bool multi,
        string? selectionId,
        string? container,
        IReadOnlyList<string>? containers,
        bool all,
        Func<string, Dictionary<string, object?>> parametersFor,
        CancellationToken ct)
    {
        // RunAsync serves only read-only tools: without a selectionId the names are checked against the live list (D53).
        var resolution = string.IsNullOrWhiteSpace(selectionId)
            ? ToResolution(await _selection.ResolveNamedAsync(multi, container, containers, all, _lister.ListNamesAsync, ct).ConfigureAwait(false))
            : await ResolveAsync(prompter, multi, selectionId, container, containers, all, ct).ConfigureAwait(false);
        if (resolution.Failure is not null)
        {
            return resolution.Failure;
        }

        var selection = resolution.Selection!;
        var runs = await Task.WhenAll(selection.Containers.Select(async name =>
        {
            var result = await _runner.RunAsync(operation, parametersFor(name), _options.Timeout, ct).ConfigureAwait(false);
            return (Name: name, Result: result);
        })).ConfigureAwait(false);

        var results = new JsonArray();
        foreach (var (name, result) in runs)
        {
            var item = new JsonObject { ["container"] = name, ["ok"] = result.Ok };
            if (result.Ok)
            {
                item["data"] = result.Data is { } data ? JsonNode.Parse(data.GetRawText()) : null;
                if (result.Warnings.Count > 0)
                {
                    item["warnings"] = new JsonArray(result.Warnings.Select(w => (JsonNode?)JsonValue.Create(w)).ToArray());
                }
            }
            else
            {
                item["error"] = result.ErrorMessage;
                item["hint"] = result.Hint;
            }

            results.Add(item);
        }

        // One container failing never hides the others; the call is an error only when every container failed.
        var failedNames = runs.Where(r => !r.Result.Ok).Select(r => r.Name).ToList();
        var allFailed = failedNames.Count == runs.Length;
        var partialFailure = failedNames.Count > 0 && !allFailed;

        // Short readable summary first (a per-container failure cannot be overlooked), JSON details second.
        var lines = new List<string>();
        var count = Summaries.CountLine(runs.Length, failedNames);
        if (count.Length > 0)
        {
            lines.Add(count);
        }

        foreach (var (name, result) in runs)
        {
            lines.Add(result.Ok
                ? $"{name}: {Summaries.Describe(operation, result.Data)}"
                : $"{name}: FAILED - {result.ErrorMessage}");
        }

        var payload = new JsonObject();
        if (partialFailure)
        {
            payload["partialFailure"] = true;
            payload["failedContainers"] = new JsonArray(failedNames.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
        }

        payload["results"] = results;
        payload["resolvedFromAll"] = selection.ResolvedFromAll;
        payload["untrustedContent"] = true;
        var built = ToolResults.Ok(payload, string.Join('\n', lines));
        if (allFailed && built.IsError != true)
        {
            built.IsError = true;
        }

        return built;
    }
}
