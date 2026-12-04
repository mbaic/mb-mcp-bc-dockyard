namespace BcDockyard.Mcp.Selection;

/// <summary>A prompter for clients without elicitation: always unavailable, the userChoice guard applies.</summary>
public sealed class NoPrompter : IUserChoicePrompter
{
    public bool IsAvailable => false;

    public Task<PromptResult> AskAsync(SelectionSnapshot snapshot, IReadOnlyList<string> preselected, bool multi, CancellationToken cancellationToken) =>
        Task.FromResult(PromptResult.Unavailable);
}
