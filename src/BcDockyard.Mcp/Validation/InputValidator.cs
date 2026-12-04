using System.Text.RegularExpressions;
using BcDockyard.Mcp.Selection;

namespace BcDockyard.Mcp.Validation;

/// <summary>Result of a validation step. <see cref="Error"/> is the full message for the agent (precise, actionable).</summary>
public readonly record struct ValidationResult(bool IsValid, string? Error)
{
    public static ValidationResult Ok { get; } = new(true, null);

    public static ValidationResult Fail(string error) => new(false, error);
}

/// <summary>A resolved container selection (plan section 5.6).</summary>
public sealed record ContainerSelection(IReadOnlyList<string> Containers, bool ResolvedFromAll, SelectionMethod Method);

/// <summary>How the user's choice reached the server (audit log, plan section 13.4).</summary>
public enum SelectionMethod
{
    UserChoice,
    Elicitation,
}

/// <summary>
/// Input validation in C# (plan sections 5.6, 6.3, 7.5). Rejects and never sanitizes. The same patterns run again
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

    public static ValidationResult ValidateRange(string parameter, int value, int min, int max) =>
        value >= min && value <= max
            ? ValidationResult.Ok
            : ValidationResult.Fail($"Parameter '{parameter}' must be between {min} and {max} (got {value}).");

    /// <summary>
    /// Plan section 5.6.2, 5.6.4, 5.6.5 and 7.5. Checks the shape of the request, the snapshot and, when the client cannot
    /// elicit, the agent-supplied <paramref name="userChoice"/>. Pass <paramref name="elicitationAvailable"/> = true to skip the
    /// userChoice check (the user's own answer will be asked and is authoritative). Whether the names still exist
    /// is checked by the caller with <see cref="EnsureStillExist"/> because it needs a live list.
    /// </summary>
    /// <param name="multi">True for tools that accept <c>containers</c> / <c>all</c>; false for tools that take one <c>container</c>.</param>
    public static ValidationResult ValidateSelection(
        SelectionStore store,
        bool multi,
        string? selectionId,
        string? container,
        IReadOnlyList<string>? containers,
        bool all,
        string? userChoice,
        bool elicitationAvailable,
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
        List<string> requested;
        var fromAll = false;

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

            if (all)
            {
                requested = snapshot.Entries.Select(e => e.Name).ToList();
                fromAll = true;
                if (requested.Count == 0)
                {
                    return ValidationResult.Fail("The container list is empty, there is nothing to select. " + SelectRule);
                }
            }
            else
            {
                if (containers!.Count > MaxContainers)
                {
                    return ValidationResult.Fail($"At most {MaxContainers} containers per call (got {containers.Count}).");
                }

                requested = new List<string>();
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

            requested = new List<string> { container };
        }

        // Every requested name must be in the snapshot; numbers are never identifiers (plan section 5.6.5).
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

        if (!elicitationAvailable)
        {
            if (string.IsNullOrWhiteSpace(userChoice))
            {
                return ValidationResult.Fail("Parameter 'userChoice' is required: pass the user's verbatim answer to the question which container(s) to use. " + SelectRule);
            }

            var choice = store.ResolveUserChoice(snapshot, userChoice);
            if (choice.Error is not null)
            {
                return ValidationResult.Fail(choice.Error + " " + SelectRule);
            }

            var chosen = new HashSet<string>(choice.Names!, StringComparer.OrdinalIgnoreCase);
            if (!chosen.SetEquals(canonical))
            {
                return ValidationResult.Fail(
                    $"userChoice '{Truncate(userChoice, 80)}' selects {string.Join(", ", choice.Names!)}, but the call targets {string.Join(", ", canonical)}. " +
                    "Pass exactly the container(s) the user chose.");
            }
        }

        selection = new ContainerSelection(canonical, fromAll, elicitationAvailable ? SelectionMethod.Elicitation : SelectionMethod.UserChoice);
        return ValidationResult.Ok;
    }

    /// <summary>Plan section 5.6.2: every requested name must still exist at call time.</summary>
    public static ValidationResult EnsureStillExist(IEnumerable<string> requested, IEnumerable<string> existingNow)
    {
        var existing = new HashSet<string>(existingNow, StringComparer.OrdinalIgnoreCase);
        var missing = requested.Where(name => !existing.Contains(name)).ToList();
        return missing.Count == 0
            ? ValidationResult.Ok
            : ValidationResult.Fail($"Container(s) no longer exist: {string.Join(", ", missing)}. " + SelectRule);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "...";
}
