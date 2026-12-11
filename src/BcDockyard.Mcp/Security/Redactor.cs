using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BcDockyard.Mcp.Security;

/// <summary>
/// Secret redaction for every result, error, hint, log tail and log line (docs/requirements.md section 5.3). Stateless.
/// Fails closed: if a pattern times out the whole text is withheld, never passed through.
/// </summary>
public static class Redactor
{
    public const string Mask = "[REDACTED]";
    public const string Withheld = "[output withheld: redaction failed]";

    // Bare "pass" is not a secret word: it matched "Compass", "Bypass" or "passed" and hid ordinary diagnostics.
    private const string SecretWords =
        "pass(?:word|wd|phrase)|pwd|secret|token|api[-_]?key|access[-_]?key|account[-_]?key|private[-_]?key|client[-_]?secret|" +
        "connection[-_]?string|shared[-_]?access[-_]?signature|sas[-_]?token|navuserpassword|credential";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    // NonBacktracking guarantees linear time: a log line of several MB cannot stall the server (no lookarounds are used for that reason).
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking;

    // key = value / key: value / "key": "value" / NAME_PASSWORD=value (docker inspect style env pairs). The value is
    // a quoted string or a run up to whitespace, comma, semicolon or quote. Values that are already masked are skipped.
    private static readonly Regex KeyValue = new(
        "(?<key>[\"']?[\\w.-]*(?:" + SecretWords + ")[\\w.-]*[\"']?)(?<sep>\\s*[:=]\\s*)(?<value>\"(?:[^\"\\\\]|\\\\.)*\"|'[^']*'|[^\\s,;\"']+)",
        Options, Timeout);

    private static readonly Regex AuthorizationHeader = new(
        "(?<key>authorization[\"']?\\s*[:=]\\s*)(?:(?:bearer|basic|negotiate|digest|ntlm)\\s+)?[^\\s,;\"']+",
        Options, Timeout);

    private static readonly Regex BearerToken = new("\\bbearer\\s+[A-Za-z0-9._~+/=-]{8,}", Options, Timeout);

    private static readonly Regex CredentialParameter = new("(?<key>-(?:credential|password|passwd|pwd|secret|token|apikey|accesskey)\\s+)\\S+", Options, Timeout);

    // Azure SAS signature in a URL query (BC artifact, license and blob URLs in BcContainerHelper output): ?sig=... / &sig=...
    private static readonly Regex SasSignature = new("(?<key>[?&]sig=)[^&\\s\"'<>]+", Options, Timeout);

    // Credentials embedded in a URL: scheme://user:password@host
    private static readonly Regex UrlUserInfo = new("(?<key>\\b[a-z][a-z0-9+.-]*://[^/\\s:@\"'<>]+:)[^/\\s@\"'<>]+@", Options, Timeout);

    // Well-known prefixed tokens that appear without a key: GitHub, Slack, OpenAI/Anthropic-style keys, AWS access key ids.
    private static readonly Regex PrefixedToken = new(
        "\\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|xox[abposr]-[A-Za-z0-9-]{10,}|sk-[A-Za-z0-9_-]{20,}|AKIA[0-9A-Z]{16})",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, Timeout);

    private static readonly Regex Jwt =new("\\beyJ[A-Za-z0-9_-]{8,}\\.[A-Za-z0-9_-]{8,}\\.[A-Za-z0-9_-]*", RegexOptions.CultureInvariant, Timeout);

    private static readonly Regex PrivateKeyBlock = new(
        "-----BEGIN [A-Z ]*PRIVATE KEY-----.*?(?:-----END [A-Z ]*PRIVATE KEY-----|$)",
        RegexOptions.CultureInvariant | RegexOptions.Singleline, Timeout);

    // Property names whose value is masked wholesale in JSON results.
    private static readonly Regex SecretName = new("(?:" + SecretWords + ")", Options, Timeout);

    /// <summary>Returns <paramref name="text"/> with secrets masked. Null stays null.</summary>
    public static string? Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        try
        {
            var result = PrivateKeyBlock.Replace(text, Mask);
            result = UrlUserInfo.Replace(result, m => IsMasked(m) ? m.Value : m.Groups["key"].Value + Mask + "@");
            result = SasSignature.Replace(result, m => IsMasked(m) ? m.Value : m.Groups["key"].Value + Mask);
            result = PrefixedToken.Replace(result, Mask);
            result = AuthorizationHeader.Replace(result, m => IsMasked(m) ? m.Value : m.Groups["key"].Value + Mask);
            result = BearerToken.Replace(result, m => IsMasked(m) ? m.Value : "Bearer " + Mask);
            result = CredentialParameter.Replace(result, m => IsMasked(m) ? m.Value : m.Groups["key"].Value + Mask);
            result = KeyValue.Replace(result, m => IsMasked(m) ? m.Value : m.Groups["key"].Value + m.Groups["sep"].Value + Mask);
            result = Jwt.Replace(result, Mask);
            return result;
        }
        catch (RegexMatchTimeoutException)
        {
            return Withheld;
        }
    }

    // A match that already contains the mask (second pass over redacted text) stays as it is, which makes Redact idempotent.
    private static bool IsMasked(Match match) => match.Value.Contains(Mask, StringComparison.Ordinal);

    /// <summary>Non-null convenience for messages.</summary>
    public static string RedactText(string text) => Redact(text) ?? string.Empty;

    /// <summary>
    /// Redacts a JSON value: strings are scanned, and the value of any property whose name looks like a secret
    /// (password, token, ...) is replaced entirely. Structure is preserved so the result stays valid JSON.
    /// </summary>
    public static JsonNode? RedactNode(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonObject obj:
            {
                var copy = new JsonObject();
                foreach (var pair in obj)
                {
                    if (pair.Value is not null && IsSecretName(pair.Key) && IsMaskableValue(pair.Value))
                    {
                        copy[pair.Key] = Mask;
                    }
                    else
                    {
                        copy[pair.Key] = RedactNode(pair.Value);
                    }
                }

                return copy;
            }

            case JsonArray array:
            {
                var copy = new JsonArray();
                foreach (var item in array)
                {
                    copy.Add(RedactNode(item));
                }

                return copy;
            }

            case JsonValue value:
                if (value.TryGetValue<string>(out var text))
                {
                    return JsonValue.Create(Redact(text));
                }

                return value.DeepClone();
            default:
                return node.DeepClone();
        }
    }

    /// <summary>Redacts a JSON element and returns a new detached element.</summary>
    public static JsonElement RedactElement(JsonElement element)
    {
        var node = JsonNode.Parse(element.GetRawText());
        return JsonSerializer.SerializeToElement(RedactNode(node));
    }

    private static bool IsSecretName(string name)
    {
        try
        {
            return SecretName.IsMatch(name);
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    // Strings (not empty), objects and arrays under a secret-looking name are masked; flags and numbers are not secrets.
    private static bool IsMaskableValue(JsonNode node) =>
        node is JsonObject or JsonArray || (node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrEmpty(s));
}
