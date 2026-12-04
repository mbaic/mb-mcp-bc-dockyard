using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BcDockyard.Mcp.Selection;

/// <summary>
/// <see cref="IUserChoicePrompter"/> over MCP form elicitation (SDK 2.4.1 <c>McpServer.ElicitAsync</c>). Single tools ask a
/// single-select, multi tools a multi-select with the agent's names pre-selected. Any failure to ask reports
/// <see cref="PromptOutcome.Unavailable"/> so the <c>userChoice</c> guard applies.
/// </summary>
public sealed class McpElicitationPrompter : IUserChoicePrompter
{
    private const string Field = "containers";
    private readonly McpServer _server;

    public McpElicitationPrompter(McpServer server)
    {
        _server = server;
    }

    public bool IsAvailable => _server.ClientCapabilities?.Elicitation is { } e && (e.Form is not null || e.Url is null);

    public async Task<PromptResult> AskAsync(SelectionSnapshot snapshot, IReadOnlyList<string> preselected, bool multi, CancellationToken cancellationToken)
    {
        var options = snapshot.Entries
            .Select(e => new ElicitRequestParams.EnumSchemaOption { Const = e.Name, Title = $"{e.Number}. {e.Name}" })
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

        ElicitResult result;
        try
        {
            result = await _server.ElicitAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or McpException or NotSupportedException)
        {
            return PromptResult.Unavailable;
        }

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
