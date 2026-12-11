using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BcDockyard.Mcp.Selection;

/// <summary>
/// <see cref="IUserChoicePrompter"/> over MCP form elicitation (SDK 2.4.1 <c>McpServer.ElicitAsync</c>). Single tools ask a
/// single-select, multi tools a multi-select with the agent's names pre-selected. A failure to ask is thrown to the caller.
/// </summary>
public sealed class McpElicitationPrompter : IUserChoicePrompter
{
    private const string Field = "containers";
    private readonly McpServer _server;

    public McpElicitationPrompter(McpServer server)
    {
        _server = server;
    }

    public bool IsAvailable => SupportsForms(_server);

    /// <summary>
    /// True when the client advertises form elicitation. An empty <c>elicitation</c> capability means form mode (MCP 2025-11-25
    /// backwards compatibility); a client that lists only <c>url</c> cannot show a form. The one place this rule lives.
    /// </summary>
    public static bool SupportsForms(McpServer server) =>
        server.ClientCapabilities?.Elicitation is { } e && (e.Form is not null || e.Url is null);

    public async Task<PromptResult> AskAsync(SelectionSnapshot snapshot, IReadOnlyList<string> preselected, bool multi, CancellationToken cancellationToken)
    {
        // Plain names: clients such as VS Code number the options themselves ("1 1. bc29" otherwise).
        var options = snapshot.Entries
            .Select(e => new ElicitRequestParams.EnumSchemaOption { Const = e.Name, Title = e.Name })
            .ToList();

        ElicitRequestParams.PrimitiveSchemaDefinition schema = multi
            ? new ElicitRequestParams.TitledMultiSelectEnumSchema
            {
                Title = "Containers",
                Description = "Choose the container(s) to use.",
                MinItems = 1,
                Items = new ElicitRequestParams.TitledEnumItemsSchema { AnyOf = options },
                Default = preselected.ToList(),
            }
            : new ElicitRequestParams.TitledSingleSelectEnumSchema
            {
                Title = "Container",
                Description = "Choose the container to use.",
                OneOf = options,
                Default = preselected.Count == 1 ? preselected[0] : null,
            };

        var request = new ElicitRequestParams
        {
            Message = "Which Business Central container(s) should bc-dockyard use?",
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition> { [Field] = schema },
                Required = new List<string> { Field },
            },
        };

        // Failures are not caught here: the selection service turns them into a closed (refused) selection.
        var result = await _server.ElicitAsync(request, cancellationToken).ConfigureAwait(false);

        if (!result.IsAccepted)
        {
            return PromptResult.Declined;
        }

        if (result.Content is null || !result.Content.TryGetValue(Field, out var value))
        {
            return PromptResult.Declined;
        }

        var names = new List<string>();
        if (value.ValueKind == JsonValueKind.String)
        {
            names.Add(value.GetString() ?? string.Empty);
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            names.AddRange(value.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString() ?? string.Empty));
        }

        return names.Count == 0 ? PromptResult.Declined : new PromptResult(PromptOutcome.Chosen, names);
    }
}
