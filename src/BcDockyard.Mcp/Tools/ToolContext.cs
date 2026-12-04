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
/// Shared flow of every container tool (plan section 5.6 and 7.10): validate the tool's own parameters, resolve the mandatory
/// container selection (elicitation first, else the <c>userChoice</c> guard), check that the containers still exist, run the
/// operation per container and build the per-container result. Never throws.
/// </summary>
public sealed class ToolContext
{
    private sealed class ListFailedException : Exception
    {
        public ListFailedException(PowerShellResult result) : base(result.ErrorMessage)
        {
            Result = result;
        }

        public PowerShellResult Result { get; }
    }

    private readonly ServerOptions _options;
    private readonly IPowerShellRunner _runner;
    private readonly ContainerSelectionService _selection;

    public ToolContext(ServerOptions options, IPowerShellRunner runner, ContainerSelectionService selection)
    {
        _options = options;
        _runner = runner;
        _selection = selection;
    }

    public ServerOptions Options => _options;

    /// <summary>The tenant to use: the argument when given (validated), else the configured default.</summary>
    public string? ResolveTenant(string? tenant, out CallToolResult? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(tenant))
        {
            return _options.DefaultTenant;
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

    /// <summary>Tools that take <c>containers</c> / <c>all</c>. Results are per container (plan section 5.6.8).</summary>
    public Task<CallToolResult> RunMultiAsync(
        McpServer server,
        string operation,
        string? selectionId,
        IReadOnlyList<string>? containers,
        bool all,
        string? userChoice,
        Func<string, Dictionary<string, object?>> parametersFor,
        CancellationToken cancellationToken) =>
        RunAsync(server, operation, multi: true, selectionId, null, containers, all, userChoice, parametersFor, cancellationToken);

    /// <summary>Tools that take exactly one <c>container</c>.</summary>
    public Task<CallToolResult> RunSingleAsync(
        McpServer server,
        string operation,
        string? selectionId,
        string? container,
        string? userChoice,
        Func<string, Dictionary<string, object?>> parametersFor,
        CancellationToken cancellationToken) =>
        RunAsync(server, operation, multi: false, selectionId, container, null, false, userChoice, parametersFor, cancellationToken);

    private async Task<CallToolResult> RunAsync(
        McpServer server,
        string operation,
        bool multi,
        string? selectionId,
        string? container,
        IReadOnlyList<string>? containers,
        bool all,
        string? userChoice,
        Func<string, Dictionary<string, object?>> parametersFor,
        CancellationToken ct)
    {
        IUserChoicePrompter prompter = new McpElicitationPrompter(server);
        if (!prompter.IsAvailable)
        {
            prompter = new NoPrompter();
        }

        SelectionOutcome outcome;
        try
        {
            outcome = await _selection.ResolveAsync(prompter, multi, selectionId, container, containers, all, userChoice, ListExistingAsync, ct).ConfigureAwait(false);
        }
        catch (ListFailedException ex)
        {
            return ToolResults.FromFailure(ex.Result);
        }

        switch (outcome.Kind)
        {
            case SelectionKind.Invalid:
                return ToolResults.Error(outcome.Error!);
            case SelectionKind.Cancelled:
                return ToolResults.Ok(new JsonObject { ["cancelled"] = true, ["message"] = outcome.Error });
        }

        var selection = outcome.Selection!;
        var runs = await Task.WhenAll(selection.Containers.Select(async name =>
        {
            var result = await _runner.RunAsync(operation, parametersFor(name), isReadOnly: true, _options.Timeout, ct).ConfigureAwait(false);
            return (Name: name, Result: result);
        })).ConfigureAwait(false);

        var results = new JsonArray();
        foreach (var (name, result) in runs)
        {
            var item = new JsonObject { ["container"] = name, ["ok"] = result.Ok, ["psHost"] = result.PsHost, ["fellBack"] = result.FellBack };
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

        var payload = new JsonObject
        {
            ["results"] = results,
            ["resolvedFromAll"] = selection.ResolvedFromAll,
            ["untrustedContent"] = true,
        };

        // One container failing never hides the others; the call is an error only when every container failed.
        var allFailed = runs.All(r => !r.Result.Ok);
        var built = ToolResults.Ok(payload);
        if (allFailed && built.IsError != true)
        {
            built.IsError = true;
        }

        return built;
    }

    private async Task<IReadOnlyList<string>> ListExistingAsync(CancellationToken ct)
    {
        var result = await _runner.RunAsync("list_containers", new Dictionary<string, object?>(), isReadOnly: true, _options.Timeout, ct).ConfigureAwait(false);
        if (!result.Ok)
        {
            throw new ListFailedException(result);
        }

        var names = new List<string>();
        if (result.Data is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                {
                    names.Add(name.GetString()!);
                }
            }
        }

        return names;
    }
}
