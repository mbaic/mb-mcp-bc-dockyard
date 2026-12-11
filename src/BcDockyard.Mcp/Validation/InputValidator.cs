using System.Text.RegularExpressions;
using BcDockyard.Mcp.Selection;

namespace BcDockyard.Mcp.Validation;

/// <summary>Result of a validation step. <see cref="Error"/> is the full message for the agent (precise, actionable).</summary>
public readonly record struct ValidationResult(bool IsValid, string? Error)
{
    public static ValidationResult Ok { get; } = new(true, null);

    public static ValidationResult Fail(string error) => new(false, error);
}

/// <summary>A resolved container selection (docs/requirements.md section 4).</summary>
public sealed record ContainerSelection(IReadOnlyList<string> Containers, bool ResolvedFromAll, SelectionMethod Method);

/// <summary>How the user's choice reached the server (docs/requirements.md section 5.4).</summary>
public enum SelectionMethod
{
    /// <summary>Names checked against the list snapshot (client without elicitation).</summary>
    Snapshot,

    /// <summary>The user picked in an elicitation form.</summary>
    Elicitation,

    /// <summary>Read-only tool called with names but no selectionId: names checked against the live container list (D53).</summary>
    Named,
}

/// <summary>
/// Input validation in C# (docs/requirements.md section 4). Rejects and never sanitizes. The same patterns run again
/// in PowerShell. Nothing here starts a process.
/// </summary>
public static class InputValidator
{
    public const string NamePattern = "^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$";
    public const string TenantPattern = "^[A-Za-z0-9_-]{1,64}$";
    public const string SelectRule = "Call list_containers, show the numbered list to the user and ask which container(s) to use.";
    public const int MaxContainers = 20;

    private static readonly Regex NameRegex = new(NamePattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex TenantRegex = new(TenantPattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static bool IsValidName(string? value) => value is not null && value.Length <= 64 && NameRegex.IsMatch(value);

    public static bool IsValidTenant(string? value) => value is not null && value.Length <= 64 && TenantRegex.IsMatch(value);

    public static ValidationResult ValidateName(string parameter, string? value) =>
        IsValidName(value)
            ? ValidationResult.Ok
            : ValidationResult.Fail($"Parameter '{parameter}' must match {NamePattern} (letters, digits, '_', '.', '-'; at most 64 characters).");

    public static ValidationResult ValidateTenant(string parameter, string? value) =>
        IsValidTenant(value)
            ? ValidationResult.Ok
            : ValidationResult.Fail($"Parameter '{parameter}' must match {TenantPattern} (letters, digits, '_', '-'; at most 64 characters).");

    public const string AppIdPattern = "^[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$";
    public const string PlanIdPattern = "^[0-9a-f]{32}$";
    public const int MaxApps = 50;

    private static readonly Regex AppIdRegex = new(AppIdPattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex PlanIdRegex = new(PlanIdPattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex LocalPathRegex = new(@"^[A-Za-z]:\\", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static bool IsValidPlanId(string? value) => value is not null && PlanIdRegex.IsMatch(value);

    /// <summary>1-50 unique GUID strings (from list_apps). Returns the lower-case, de-duplicated ids.</summary>
    public static ValidationResult ValidateAppIds(string parameter, IReadOnlyList<string>? values, out IReadOnlyList<string> normalized)
    {
        normalized = Array.Empty<string>();
        if (values is null || values.Count == 0)
        {
            return ValidationResult.Fail($"Parameter '{parameter}' is required: 1 to {MaxApps} app ids (GUIDs) from list_apps.");
        }

        if (values.Count > MaxApps)
        {
            return ValidationResult.Fail($"Parameter '{parameter}' accepts at most {MaxApps} app ids (got {values.Count}).");
        }

        var list = new List<string>();
        foreach (var value in values)
        {
            if (value is null || !AppIdRegex.IsMatch(value))
            {
                return ValidationResult.Fail($"Parameter '{parameter}' must contain only app ids in GUID form ({AppIdPattern}).");
            }

            var lower = value.ToLowerInvariant();
            if (!list.Contains(lower))
            {
                list.Add(lower);
            }
        }

        normalized = list;
        return ValidationResult.Ok;
    }

    /// <summary>An absolute local Windows path (drive letter, no UNC, no device paths), without control characters or dot segments.</summary>
    public static ValidationResult ValidateFolderPath(string parameter, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 1024 || !LocalPathRegex.IsMatch(value))
        {
            return ValidationResult.Fail($"Parameter '{parameter}' must be an absolute local folder path such as C:\\Apps\\MyApp (drive letter, at most 1024 characters, no UNC path).");
        }

        if (value.Any(char.IsControl) || value.IndexOfAny(new[] { '<', '>', '"', '|', '?', '*' }) >= 0 || value.Contains(':', StringComparison.Ordinal) && value.IndexOf(':', 2) >= 0)
        {
            return ValidationResult.Fail($"Parameter '{parameter}' contains characters that are not allowed in a folder path.");
        }

        if (value.Split('\\', '/').Any(segment => segment is ".." or "."))
        {
            return ValidationResult.Fail($"Parameter '{parameter}' must not contain '.' or '..' segments.");
        }

        return ValidationResult.Ok;
    }

    public static ValidationResult ValidateRange(string parameter, int value, int min, int max) =>
        value >= min && value <= max
            ? ValidationResult.Ok
            : ValidationResult.Fail($"Parameter '{parameter}' must be between {min} and {max} (got {value}).");

    /// <summary>
    /// Checks the shape of the request and that every requested name is in the snapshot the user was shown. Whether the names
    /// still exist is checked by the caller with <see cref="EnsureStillExist"/> because it needs a live list.
    /// </summary>
    /// <param name="multi">True for tools that accept <c>containers</c> / <c>all</c>; false for tools that take one <c>container</c>.</param>
    public static ValidationResult ValidateSelection(
        SelectionStore store,
        bool multi,
        string? selectionId,
        string? container,
        IReadOnlyList<string>? containers,
        bool all,
        out ContainerSelection? selection)
    {
        ArgumentNullException.ThrowIfNull(store);
        selection = null;

        if (string.IsNullOrWhiteSpace(selectionId))
        {
            return ValidationResult.Fail("Parameter 'selectionId' is required. " + SelectRule);
        }

        var lookup = store.TryGet(selectionId);
        if (lookup.Snapshot is null)
        {
            return ValidationResult.Fail($"selectionId is {lookup.Rejection}. " + SelectRule);
        }

        var snapshot = lookup.Snapshot;
        var shape = ValidateRequest(multi, container, containers, all, out var requested);
        if (!shape.IsValid)
        {
            return shape;
        }

        if (all)
        {
            requested = snapshot.Entries.Select(e => e.Name).ToList();
            if (requested.Count == 0)
            {
                return ValidationResult.Fail("The container list is empty, there is nothing to select. " + SelectRule);
            }
        }

        // Every requested name must be in the snapshot; numbers are never identifiers (docs/requirements.md section 4).
        var canonical = new List<string>();
        foreach (var name in requested)
        {
            var entry = snapshot.Entries.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                var available = string.Join(", ", snapshot.Entries.Select(e => $"{e.Number}. {e.Name}"));
                return ValidationResult.Fail($"Container '{name}' is not in the list the user chose from (available: {available}). " + SelectRule);
            }

            canonical.Add(entry.Name);
        }

        selection = new ContainerSelection(canonical, all, SelectionMethod.Snapshot);
        return ValidationResult.Ok;
    }

    /// <summary>
    /// The shape of a container request: <c>containers</c> (1-20 valid, distinct names) or <c>all</c> for multi tools, one valid
    /// <c>container</c> otherwise. <paramref name="requested"/> holds the names as given; it is empty for <c>all</c>.
    /// </summary>
    public static ValidationResult ValidateRequest(bool multi, string? container, IReadOnlyList<string>? containers, bool all, out List<string> requested)
    {
        requested = new List<string>();
        if (multi)
        {
            var hasNames = containers is { Count: > 0 };
            if (hasNames == all)
            {
                return ValidationResult.Fail("Pass exactly one of 'containers' (1-20 names) or 'all' = true.");
            }

            if (!string.IsNullOrWhiteSpace(container))
            {
                return ValidationResult.Fail("This tool takes 'containers' or 'all', not 'container'.");
            }

            if (!all)
            {
                if (containers!.Count > MaxContainers)
                {
                    return ValidationResult.Fail($"At most {MaxContainers} containers per call (got {containers.Count}).");
                }

                foreach (var name in containers)
                {
                    var nameCheck = ValidateName("containers", name);
                    if (!nameCheck.IsValid)
                    {
                        return nameCheck;
                    }

                    if (requested.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        return ValidationResult.Fail($"Container '{name}' is listed more than once.");
                    }

                    requested.Add(name);
                }
            }
        }
        else
        {
            if (all || containers is { Count: > 0 })
            {
                return ValidationResult.Fail("This tool takes exactly one 'container', not 'containers' or 'all'.");
            }

            if (string.IsNullOrWhiteSpace(container))
            {
                return ValidationResult.Fail("Parameter 'container' is required. " + SelectRule);
            }

            var nameCheck = ValidateName("container", container);
            if (!nameCheck.IsValid)
            {
                return nameCheck;
            }

            requested.Add(container);
        }

        return ValidationResult.Ok;
    }

    /// <summary>docs/requirements.md section 4: every requested name must still exist at call time.</summary>
    public static ValidationResult EnsureStillExist(IEnumerable<string> requested, IEnumerable<string> existingNow)
    {
        var existing = new HashSet<string>(existingNow, StringComparer.OrdinalIgnoreCase);
        var missing = requested.Where(name => !existing.Contains(name)).ToList();
        return missing.Count == 0
            ? ValidationResult.Ok
            : ValidationResult.Fail($"Container(s) no longer exist: {string.Join(", ", missing)}. " + SelectRule);
    }
}
