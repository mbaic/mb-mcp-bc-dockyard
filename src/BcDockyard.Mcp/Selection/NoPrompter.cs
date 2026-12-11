namespace BcDockyard.Mcp.Selection;

/// <summary>A prompter for clients without elicitation: always unavailable.</summary>
public sealed class NoPrompter : IUserChoicePrompter
{
    public bool IsAvailable => false;

    // Callers check IsAvailable first, so reaching this is a bug.
    public Task<PromptResult> AskAsync(SelectionSnapshot snapshot, IReadOnlyList<string> preselected, bool multi, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("No selection form is available for this client.");
}
