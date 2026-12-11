using System.ComponentModel;
using BcDockyard.Mcp.Selection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BcDockyard.Mcp.Tools;

/// <summary>
/// Read-only container tools. With a selectionId they accept only containers from that list; without one (D53) they accept the
/// names the user gave, checked against the live container list. Nothing here ever picks a container. Annotations are set explicitly. Results start with a short readable summary.
/// </summary>
[McpServerToolType]
public sealed class ReadOnlyContainerTools
{
    private const string Rule = "Pass the containers the user named (or all). If the user named none, call list_containers, ask, and pass its selectionId too; never choose for the user. ";
    private const string Report = "If partialFailure is true, tell the user which containers failed and why.";

    private readonly ToolContext _context;

    public ReadOnlyContainerTools(ToolContext context)
    {
        _context = context;
    }

    [McpServerTool(Name = "get_container_status", Title = "Container status and resources", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("State, BC version, ports and (when running) CPU and memory of the chosen containers. " + Rule + Report)]
    public Task<CallToolResult> GetContainerStatus(
        McpServer server,
        [Description("From list_containers; optional when the user named the containers.")] string? selectionId = null,
        [Description("Container names the user named or chose (or use all).")] string[]? containers = null,
        [Description("All containers (of the list, when a selectionId is given).")] bool all = false,
        CancellationToken cancellationToken = default) =>
        _context.RunMultiAsync(server, "get_container_status", selectionId, containers, all, name => new() { ["Name"] = name }, cancellationToken);

    [McpServerTool(Name = "get_container_logs", Title = "Container logs", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Last log lines of the chosen containers (at most 64 KB each). " + Rule + Report)]
    public Task<CallToolResult> GetContainerLogs(
        McpServer server,
        [Description("From list_containers; optional when the user named the containers.")] string? selectionId = null,
        [Description("Container names the user named or chose (or use all).")] string[]? containers = null,
        [Description("All containers (of the list, when a selectionId is given).")] bool all = false,
        [Description("Lines, 1-2000 (default 100).")] int lines = 100,
        CancellationToken cancellationToken = default)
    {
        var bad = _context.CheckRange("lines", lines, 1, 2000);
        return bad is not null
            ? Task.FromResult(bad)
            : _context.RunMultiAsync(server, "get_container_logs", selectionId, containers, all, name => new() { ["Name"] = name, ["Lines"] = lines }, cancellationToken);
    }

    [McpServerTool(Name = "get_event_log_errors", Title = "Service tier event log errors", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Newest service tier error events of the chosen containers. " + Rule + Report)]
    public Task<CallToolResult> GetEventLogErrors(
        McpServer server,
        [Description("From list_containers; optional when the user named the containers.")] string? selectionId = null,
        [Description("Container names the user named or chose (or use all).")] string[]? containers = null,
        [Description("All containers (of the list, when a selectionId is given).")] bool all = false,
        [Description("Events, 1-200 (default 10).")] int count = 10,
        CancellationToken cancellationToken = default)
    {
        var bad = _context.CheckRange("count", count, 1, 200);
        return bad is not null
            ? Task.FromResult(bad)
            : _context.RunMultiAsync(server, "get_event_log_errors", selectionId, containers, all, name => new() { ["Name"] = name, ["Count"] = count }, cancellationToken);
    }

    [McpServerTool(Name = "get_api_access_info", Title = "API access information", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("How to reach the API of ONE chosen container (protocol, port, endpoints). Changes nothing, handles no credentials. " + Rule)]
    public Task<CallToolResult> GetApiAccessInfo(
        McpServer server,
        [Description("From list_containers; optional when the user named the containers.")] string? selectionId = null,
        [Description("One container name the user named or chose.")] string? container = null,
        [Description("Tenant (default: default).")] string? tenant = null,
        CancellationToken cancellationToken = default)
    {
        var resolved = _context.ResolveTenant(tenant, out var error);
        return error is not null
            ? Task.FromResult(error)
            : _context.RunSingleAsync(server, "get_api_access_info", selectionId, container, name => new() { ["Name"] = name, ["Tenant"] = resolved }, cancellationToken);
    }

    [McpServerTool(Name = "list_apps", Title = "List apps", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Apps (id, name, publisher, version, installed, published) of the chosen containers. " + Rule + Report)]
    public Task<CallToolResult> ListApps(
        McpServer server,
        [Description("From list_containers; optional when the user named the containers.")] string? selectionId = null,
        [Description("Container names the user named or chose (or use all).")] string[]? containers = null,
        [Description("All containers (of the list, when a selectionId is given).")] bool all = false,
        [Description("Tenant (default: default).")] string? tenant = null,
        [Description("Leave out Microsoft apps (default true).")] bool excludeMicrosoft = true,
        CancellationToken cancellationToken = default)
    {
        var resolved = _context.ResolveTenant(tenant, out var error);
        return error is not null
            ? Task.FromResult(error)
            : _context.RunMultiAsync(server, "list_apps", selectionId, containers, all, name => new() { ["Name"] = name, ["Tenant"] = resolved, ["ExcludeMicrosoft"] = excludeMicrosoft }, cancellationToken);
    }
}
