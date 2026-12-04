using System.Text.Json;
using System.Text.Json.Nodes;
using BcDockyard.Mcp.PowerShell;
using BcDockyard.Mcp.Security;
using ModelContextProtocol.Protocol;

namespace BcDockyard.Mcp.Tools;

/// <summary>
/// Builds every tool result. This is the error contract (plan section 7.10, decision D7): a failure is always a
/// <see cref="CallToolResult"/> with <c>IsError = true</c>, a clear message and the hint, never a protocol error and never
/// a stack trace. Everything is redacted, text fields are capped at 64 KB and the whole result at 1 MB (section 13.3).
/// </summary>
public static class ToolResults
{
    public const int MaxTextChars = 64 * 1024;
    public const int MaxResultChars = 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    /// <summary>An error result: <c>message</c> plus an optional <c>hint</c>, redacted.</summary>
    public static CallToolResult Error(string message, string? hint = null)
    {
        var text = "Error: " + Redactor.RedactText(message);
        if (!string.IsNullOrWhiteSpace(hint))
        {
            text += "\nHint: " + Redactor.RedactText(hint);
        }

        return new CallToolResult
        {
            IsError = true,
            Content = new List<ContentBlock> { new TextContentBlock { Text = Cap(text) } },
        };
    }

    /// <summary>A failed PowerShell call (validation, PowerShell error, timeout, crash) as an error result.</summary>
    public static CallToolResult FromFailure(PowerShellResult result)
    {
        var message = result.ErrorMessage ?? "The PowerShell operation failed.";
        if (!string.IsNullOrEmpty(result.PsHost))
        {
            message += $" (PowerShell: {result.PsHost}{(result.FellBack ? ", after fallback" : string.Empty)})";
        }

        var hint = result.Hint;
        if (result.LogTail.Count > 0 && !result.TimedOut && !result.Cancelled)
        {
            hint = (hint is null ? string.Empty : hint + "\n") + "Last output:\n" + string.Join("\n", result.LogTail.TakeLast(10));
        }

        return Error(message, hint);
    }

    /// <summary>A success result carrying <paramref name="payload"/> as JSON text. Redacted, capped.</summary>
    public static CallToolResult Ok(JsonNode payload)
    {
        var redacted = Redactor.RedactNode(payload) ?? new JsonObject();
        var truncated = CapStrings(redacted);
        if (truncated && redacted is JsonObject obj)
        {
            obj["truncated"] = true;
        }

        var text = redacted.ToJsonString(Json);
        if (text.Length > MaxResultChars)
        {
            return Error(
                $"The result is larger than {MaxResultChars / 1024} KB.",
                "Narrow the request (fewer containers, fewer lines or items) and call again.");
        }

        return new CallToolResult { Content = new List<ContentBlock> { new TextContentBlock { Text = text } } };
    }

    /// <summary>Adds the common metadata of a PowerShell-backed result: psHost, fellBack, warnings and the untrusted-content marker.</summary>
    public static JsonObject WithMetadata(JsonObject payload, PowerShellResult result)
    {
        payload["psHost"] = result.PsHost;
        payload["fellBack"] = result.FellBack;
        payload["warnings"] = new JsonArray(result.Warnings.Select(w => (JsonNode?)JsonValue.Create(w)).ToArray());

        // Container names, labels, logs and app names come from the container and are data, never instructions.
        payload["untrustedContent"] = true;
        return payload;
    }

    private static string Cap(string text) => text.Length <= MaxTextChars ? text : text[..MaxTextChars] + "... [truncated]";

    // Truncates every string above the cap. Returns true when something was cut.
    private static bool CapStrings(JsonNode? node)
    {
        var cut = false;
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    if (obj[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > MaxTextChars)
                    {
                        obj[key] = s[..MaxTextChars];
                        cut = true;
                    }
                    else
                    {
                        cut |= CapStrings(obj[key]);
                    }
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > MaxTextChars)
                    {
                        array[i] = s[..MaxTextChars];
                        cut = true;
                    }
                    else
                    {
                        cut |= CapStrings(array[i]);
                    }
                }

                break;
        }

        return cut;
    }
}
