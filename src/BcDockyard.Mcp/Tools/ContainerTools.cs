using System.ComponentModel;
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
/// <c>list_containers</c>: the entry point of the container selection rule (every state-changing tool needs a selectionId from it, used once).
/// Tools never throw: every outcome is a <see cref="CallToolResult"/> built by <see cref="ToolResults"/>.
/// </summary>
[McpServerToolType]
public sealed class ContainerTools
{
    private static readonly IReadOnlyDictionary<string, object?> NoParameters = new Dictionary<string, object?>();

    private readonly ServerOptions _options;
    private readonly IPowerShellRunner _runner;
    private readonly SelectionStore _selections;

    public ContainerTools(ServerOptions options, IPowerShellRunner runner, SelectionStore selections)
    {
        _options = options;
        _runner = runner;
        _selections = selections;
    }

    [McpServerTool(Name = "list_containers", Title = "List Business Central containers", ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Lists the local Business Central containers (numbered) and returns a selectionId. Call it before any container operation. selectBy \"chat\": show the list and ask which container(s) to use; \"form\": the server asks the user, do not ask in chat.")]
    public async Task<CallToolResult> ListContainers(McpServer server, CancellationToken cancellationToken)
    {
        var result = await _runner.RunAsync("list_containers", NoParameters, _options.Timeout, cancellationToken).ConfigureAwait(false);
        if (!result.Ok)
        {
            return ToolResults.FromFailure(result);
        }

        if (result.Data is not { ValueKind: JsonValueKind.Array } data)
        {
            return ToolResults.Error("The container list has an unexpected format.", "This is a bug in the PowerShell module; check the version of bc-dockyard.");
        }

        var rows = new List<(string Name, JsonElement Item)>();
        var skipped = 0;
        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object &&
                item.TryGetProperty("name", out var nameElement) &&
                nameElement.ValueKind == JsonValueKind.String &&
                InputValidator.IsValidName(nameElement.GetString()))
            {
                rows.Add((nameElement.GetString()!, item));
            }
            else
            {
                skipped++;
            }
        }

        rows.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        // Same idea as confirmBy: the server knows whether it will show the selection form, so the agent must not ask in chat too.
        var selectBy = McpElicitationPrompter.SupportsForms(server) ? "form" : "chat";
        var snapshot = _selections.Create(rows.Select(r => r.Name).ToList());

        var containers = new JsonArray();
        foreach (var entry in snapshot.Entries)
        {
            var item = rows[entry.Number - 1].Item;
            containers.Add(new JsonObject
            {
                ["number"] = entry.Number,
                ["name"] = entry.Name,
                ["state"] = Text(item, "state"),
                ["bcVersion"] = Text(item, "bcVersion"),
                ["country"] = Text(item, "country"),
                ["platform"] = Text(item, "platform"),
                ["image"] = Text(item, "image"),
            });
        }

        var payload = new JsonObject
        {
            ["selectionId"] = snapshot.SelectionId,
            ["expiresUtc"] = snapshot.ExpiresUtc.UtcDateTime.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            ["containers"] = containers,
            ["selectBy"] = selectBy,
        };
        if (skipped > 0)
        {
            payload["skipped"] = $"{skipped} container(s) with a name this server does not support were left out.";
        }

        var lines = snapshot.Entries.Select(e =>
        {
            var item = rows[e.Number - 1].Item;
            var version = Text(item, "bcVersion");
            return $"{e.Number}. {e.Name} - {Text(item, "state") ?? "unknown"}" + (string.IsNullOrEmpty(version) ? string.Empty : $", BC {version} ({Text(item, "country")})");
        }).ToList();
        var how = selectBy == "form"
            ? "The server asks the user to pick in a form: do not ask in chat. Call the tool with the container the user named (the form answer wins)."
            : "Ask the user which container to use.";
        var summary = lines.Count == 0 ? "No Business Central containers found." : string.Join('\n', lines) + "\n" + how;
        return ToolResults.Ok(ToolResults.WithMetadata(payload, result), summary);
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
