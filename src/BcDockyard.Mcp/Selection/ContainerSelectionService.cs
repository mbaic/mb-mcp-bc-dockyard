using BcDockyard.Mcp.Validation;

namespace BcDockyard.Mcp.Selection;

public enum PromptOutcome
{
    /// <summary>The client cannot ask, or asking failed: the userChoice guard applies instead.</summary>
    Unavailable,

    /// <summary>The user answered; <see cref="PromptResult.Names"/> is authoritative.</summary>
    Chosen,

    /// <summary>The user declined or cancelled: nothing runs.</summary>
    Declined,
}

public sealed record PromptResult(PromptOutcome Outcome, IReadOnlyList<string> Names)
{
    public static PromptResult Unavailable { get; } = new(PromptOutcome.Unavailable, Array.Empty<string>());

    public static PromptResult Declined { get; } = new(PromptOutcome.Declined, Array.Empty<string>());
}

/// <summary>Asks the user directly which container(s) to use (MCP elicitation, plan section 5.6.3). Faked in tests.</summary>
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
/// The mandatory container selection of plan section 5.6: validates the snapshot and request, asks the user through
/// elicitation when the client supports it (the answer overrides the agent's names), otherwise requires the agent's
/// verbatim <c>userChoice</c>, then checks that the containers still exist.
/// </summary>
public sealed class ContainerSelectionService
{
    private readonly SelectionStore _store;

    public ContainerSelectionService(SelectionStore store)
    {
        _store = store;
    }

    /// <param name="listExisting">Live container names (called once, only after the other checks passed); null when unknown, then the
    /// check is skipped and the module's own container assertion decides.</param>
    public async Task<SelectionOutcome> ResolveAsync(
        IUserChoicePrompter prompter,
        bool multi,
        string? selectionId,
        string? container,
        IReadOnlyList<string>? containers,
        bool all,
        string? userChoice,
        Func<CancellationToken, Task<IReadOnlyList<string>?>> listExisting,
        CancellationToken cancellationToken)
    {
        var useElicitation = prompter.IsAvailable;
        var check = InputValidator.ValidateSelection(_store, multi, selectionId, container, containers, all, userChoice, useElicitation, out var selection);
        if (!check.IsValid)
        {
            return SelectionOutcome.Invalid(check.Error!);
        }

        if (useElicitation)
        {
            var snapshot = _store.TryGet(selectionId!).Snapshot!;
            PromptResult answer;
            try
            {
                answer = await prompter.AskAsync(snapshot, selection!.Containers, multi, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                answer = PromptResult.Unavailable;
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
                default:
                    // Asking failed: fall back to the userChoice guard.
                    check = InputValidator.ValidateSelection(_store, multi, selectionId, container, containers, all, userChoice, false, out selection);
                    if (!check.IsValid)
                    {
                        return SelectionOutcome.Invalid(check.Error!);
                    }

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
}
