using BcDockyard.Mcp.Validation;

namespace BcDockyard.Mcp.Selection;

public enum PromptOutcome
{
    /// <summary>The user answered; <see cref="PromptResult.Names"/> is authoritative.</summary>
    Chosen,

    /// <summary>The user declined or cancelled: nothing runs.</summary>
    Declined,
}

public sealed record PromptResult(PromptOutcome Outcome, IReadOnlyList<string> Names)
{
    public static PromptResult Declined { get; } = new(PromptOutcome.Declined, Array.Empty<string>());
}

/// <summary>Asks the user directly which container(s) to use (docs/requirements.md section 4). Faked in tests.</summary>
public interface IUserChoicePrompter
{
    /// <summary>True when the connected client advertises form elicitation.</summary>
    bool IsAvailable { get; }

    Task<PromptResult> AskAsync(SelectionSnapshot snapshot, IReadOnlyList<string> preselected, bool multi, CancellationToken cancellationToken);
}

public enum SelectionKind
{
    Resolved,
    Cancelled,
    Invalid,
}

/// <summary>Outcome of <see cref="ContainerSelectionService.ResolveAsync"/>.</summary>
public sealed record SelectionOutcome(SelectionKind Kind, ContainerSelection? Selection, string? Error)
{
    public static SelectionOutcome Invalid(string error) => new(SelectionKind.Invalid, null, error);

    public static SelectionOutcome Cancelled { get; } = new(SelectionKind.Cancelled, null, "The user declined or cancelled the container selection. Nothing was run.");
}

/// <summary>
/// The mandatory container selection of docs/requirements.md section 4: validates the snapshot and request (every name must be in the
/// list the user was shown), asks the user through elicitation when the client supports it (the answer overrides the
/// agent's names), then checks that the containers still exist.
/// </summary>
public sealed class ContainerSelectionService
{
    private readonly SelectionStore _store;

    public ContainerSelectionService(SelectionStore store)
    {
        _store = store;
    }

    /// <param name="singleUse">State-changing tools: the selectionId is consumed by this call.</param>
    /// <param name="listExisting">Live container names (called once, only after the other checks passed); null when unknown, then the
    /// check is skipped and the module's own container assertion decides.</param>
    public async Task<SelectionOutcome> ResolveAsync(
        IUserChoicePrompter prompter,
        bool multi,
        string? selectionId,
        string? container,
        IReadOnlyList<string>? containers,
        bool all,
        Func<CancellationToken, Task<IReadOnlyList<string>?>> listExisting,
        CancellationToken cancellationToken,
        bool singleUse = false)
    {
        var check = InputValidator.ValidateSelection(_store, multi, selectionId, container, containers, all, out var selection);
        if (!check.IsValid)
        {
            return SelectionOutcome.Invalid(check.Error!);
        }

        // A state-changing call uses the list once, so "the user chooses each time" holds without forms (D60). Concurrent calls
        // with one id race on TryConsume: exactly one wins.
        SelectionOutcome? AlreadyUsed() => singleUse && !_store.TryConsume(selectionId!)
            ? SelectionOutcome.Invalid("selectionId is unknown (a selectionId works once for restart, stop, preview, install and uninstall). " + InputValidator.SelectRule)
            : null;

        if (!prompter.IsAvailable && AlreadyUsed() is { } used)
        {
            return used;
        }

        if (prompter.IsAvailable)
        {
            var snapshot = _store.TryGet(selectionId!).Snapshot!;
            PromptResult answer;
            try
            {
                answer = await prompter.AskAsync(snapshot, selection!.Containers, multi, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The client advertised forms, so a failure to show one is not "the user cannot be asked": fail closed (D54).
                return SelectionOutcome.Invalid("The selection form could not be shown; nothing was run. Call the tool again.");
            }

            if (AlreadyUsed() is { } usedAfterForm)
            {
                return usedAfterForm;
            }

            switch (answer.Outcome)
            {
                case PromptOutcome.Declined:
                    return SelectionOutcome.Cancelled;
                case PromptOutcome.Chosen:
                    var names = answer.Names
                        .Select(n => snapshot.Entries.FirstOrDefault(e => string.Equals(e.Name, n, StringComparison.OrdinalIgnoreCase))?.Name)
                        .ToList();
                    if (names.Count == 0 || names.Any(n => n is null) || (!multi && names.Count != 1))
                    {
                        return SelectionOutcome.Invalid("The user's answer did not match the container list. " + InputValidator.SelectRule);
                    }

                    selection = new ContainerSelection(names.Select(n => n!).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), selection!.ResolvedFromAll && multi && names.Count == snapshot.Entries.Count, SelectionMethod.Elicitation);
                    break;
            }
        }

        var existing = await listExisting(cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return new SelectionOutcome(SelectionKind.Resolved, selection, null);
        }

        var exist = InputValidator.EnsureStillExist(selection!.Containers, existing);
        return exist.IsValid ? new SelectionOutcome(SelectionKind.Resolved, selection, null) : SelectionOutcome.Invalid(exist.Error!);
    }

    /// <summary>
    /// Read-only tools called without a selectionId (D53): the names the user gave are checked against the live list of BC
    /// containers, and <c>all</c> means every container in it. No list is shown and nobody is asked, because nothing changes;
    /// state-changing tools always go through <see cref="ResolveAsync"/>. When the live list is unknown, named containers are
    /// passed on (the module's container check decides) and <c>all</c> is refused.
    /// </summary>
    public async Task<SelectionOutcome> ResolveNamedAsync(
        bool multi,
        string? container,
        IReadOnlyList<string>? containers,
        bool all,
        Func<CancellationToken, Task<IReadOnlyList<string>?>> listExisting,
        CancellationToken cancellationToken)
    {
        var shape = InputValidator.ValidateRequest(multi, container, containers, all, out var requested);
        if (!shape.IsValid)
        {
            // Usually the agent passed no container at all: point it at the list-and-ask flow.
            return SelectionOutcome.Invalid(shape.Error!.Contains(InputValidator.SelectRule, StringComparison.Ordinal) ? shape.Error : shape.Error + " If the user named no container: " + InputValidator.SelectRule);
        }

        var existing = await listExisting(cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return all
                ? SelectionOutcome.Invalid("The container list could not be read, so 'all' cannot be resolved. " + InputValidator.SelectRule)
                : new SelectionOutcome(SelectionKind.Resolved, new ContainerSelection(requested, false, SelectionMethod.Named), null);
        }

        if (all)
        {
            return existing.Count == 0
                ? SelectionOutcome.Invalid("There are no Business Central containers. " + InputValidator.SelectRule)
                : new SelectionOutcome(SelectionKind.Resolved, new ContainerSelection(existing.ToList(), true, SelectionMethod.Named), null);
        }

        var canonical = new List<string>();
        foreach (var name in requested)
        {
            var match = existing.FirstOrDefault(e => string.Equals(e, name, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                return SelectionOutcome.Invalid($"There is no Business Central container named '{name}' (containers: {string.Join(", ", existing)}). " + InputValidator.SelectRule);
            }

            canonical.Add(match);
        }

        return new SelectionOutcome(SelectionKind.Resolved, new ContainerSelection(canonical, false, SelectionMethod.Named), null);
    }
}
