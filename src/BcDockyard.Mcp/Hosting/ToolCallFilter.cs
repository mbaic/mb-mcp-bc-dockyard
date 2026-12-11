using BcDockyard.Mcp.Security;
using BcDockyard.Mcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BcDockyard.Mcp.Hosting;

/// <summary>
/// Wraps every <c>tools/call</c>: rate limit (docs/requirements.md section 5.5) and the error contract (D7). Whatever goes wrong
/// inside a tool or while binding its arguments comes back as a tool result with <c>isError = true</c>, never as a protocol
/// error and never as a crash. Cancellation by the client is passed through.
/// </summary>
public static class ToolCallFilter
{
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Create(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, cancellationToken) =>
        {
            var services = context.Services ?? context.Server.Services;
            var logger = services?.GetService<ILoggerFactory>()?.CreateLogger("BcDockyard.Tools");

            var limiter = services?.GetService<RateLimiter>();
            if (limiter is not null && !limiter.TryAcquire(out var retryAfter))
            {
                logger?.LogWarning("Rate limit hit for tool {Tool}", context.Params?.Name);
                return ToolResults.Error("Rate limit exceeded: too many tool calls in the last minute.", $"Wait about {retryAfter} s and call again.");
            }

            try
            {
                return await next(context, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger?.LogError("Tool {Tool} failed with {Type}: {Message}", context.Params?.Name, ex.GetType().Name, Redactor.RedactText(ex.Message));

                // McpException messages are written by the SDK for the caller (for example invalid arguments); anything else may
                // carry internals, so only its type is reported.
                var detail = ex is McpException ? Redactor.RedactText(ex.Message) : $"unexpected {ex.GetType().Name}";
                return ToolResults.Error($"The tool call failed: {detail}.", "Check the tool name and arguments against tools/list. Details are in the server's stderr log.");
            }
        };
}
