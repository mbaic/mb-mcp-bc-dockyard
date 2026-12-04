using BcDockyard.Mcp.Selection;
using BcDockyard.Mcp.Tests.Support;
using BcDockyard.Mcp.Validation;

namespace BcDockyard.Mcp.Tests;

public class ContainerSelectionServiceTests
{
    private sealed class FakePrompter : IUserChoicePrompter
    {
        public bool IsAvailable { get; init; } = true;

        public Func<SelectionSnapshot, IReadOnlyList<string>, bool, PromptResult> Answer { get; set; } = (_, pre, _) => new PromptResult(PromptOutcome.Chosen, pre);

        public List<(IReadOnlyList<string> Preselected, bool Multi)> Asked { get; } = new();

        public Task<PromptResult> AskAsync(SelectionSnapshot snapshot, IReadOnlyList<string> preselected, bool multi, CancellationToken cancellationToken)
        {
            Asked.Add((preselected, multi));
            return Task.FromResult(Answer(snapshot, preselected, multi));
        }
    }

    private static (ContainerSelectionService Service, SelectionSnapshot Snapshot, List<int> ListCalls) Create(params string[] existing)
    {
        var store = new SelectionStore(new ManualTimeProvider());
        var snapshot = store.Create(new[] { "bcdev", "bctest", "bcprod" });
        return (new ContainerSelectionService(store), snapshot, new List<int>());
    }

    private static Func<CancellationToken, Task<IReadOnlyList<string>?>> Live(params string[] names) =>
        _ => Task.FromResult<IReadOnlyList<string>?>(names.Length == 0 ? new[] { "bcdev", "bctest", "bcprod" } : names);

    [Fact]
    public async Task Without_elicitation_the_userChoice_guard_decides()
    {
        var (service, snapshot, _) = Create();

        var ok = await service.ResolveAsync(new NoPrompter(), false, snapshot.SelectionId, "bctest", null, false, "2", Live(), default);
        var wrong = await service.ResolveAsync(new NoPrompter(), false, snapshot.SelectionId, "bctest", null, false, "3", Live(), default);
        var missing = await service.ResolveAsync(new NoPrompter(), false, snapshot.SelectionId, "bctest", null, false, null, Live(), default);

        Assert.Equal(SelectionKind.Resolved, ok.Kind);
        Assert.Equal(SelectionMethod.UserChoice, ok.Selection!.Method);
        Assert.Equal(SelectionKind.Invalid, wrong.Kind);
        Assert.Equal(SelectionKind.Invalid, missing.Kind);
    }

    [Fact]
    public async Task With_elicitation_the_user_is_asked_with_the_agents_names_preselected_and_no_userChoice_is_needed()
    {
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter();

        var result = await service.ResolveAsync(prompter, true, snapshot.SelectionId, null, new[] { "bcdev", "bctest" }, false, null, Live(), default);

        Assert.Equal(SelectionKind.Resolved, result.Kind);
        Assert.Equal(SelectionMethod.Elicitation, result.Selection!.Method);
        var asked = Assert.Single(prompter.Asked);
        Assert.Equal(new[] { "bcdev", "bctest" }, asked.Preselected);
        Assert.True(asked.Multi);
    }

    [Fact]
    public async Task The_users_answer_overrides_the_names_the_agent_passed()
    {
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter { Answer = (_, _, _) => new PromptResult(PromptOutcome.Chosen, new[] { "bcprod" }) };

        var result = await service.ResolveAsync(prompter, false, snapshot.SelectionId, "bcdev", null, false, null, Live(), default);

        Assert.Equal(SelectionKind.Resolved, result.Kind);
        Assert.Equal(new[] { "bcprod" }, result.Selection!.Containers);
    }

    [Fact]
    public async Task Declining_cancels_and_nothing_is_listed_or_run()
    {
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter { Answer = (_, _, _) => PromptResult.Declined };
        var listed = false;

        var result = await service.ResolveAsync(prompter, false, snapshot.SelectionId, "bcdev", null, false, null, _ => { listed = true; return Task.FromResult<IReadOnlyList<string>?>(new[] { "bcdev" }); }, default);

        Assert.Equal(SelectionKind.Cancelled, result.Kind);
        Assert.Null(result.Selection);
        Assert.False(listed);
    }

    [Fact]
    public async Task An_answer_outside_the_snapshot_is_rejected()
    {
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter { Answer = (_, _, _) => new PromptResult(PromptOutcome.Chosen, new[] { "evil" }) };

        var result = await service.ResolveAsync(prompter, false, snapshot.SelectionId, "bcdev", null, false, null, Live(), default);

        Assert.Equal(SelectionKind.Invalid, result.Kind);
    }

    [Fact]
    public async Task A_single_tool_never_accepts_two_answers()
    {
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter { Answer = (_, _, _) => new PromptResult(PromptOutcome.Chosen, new[] { "bcdev", "bctest" }) };

        var result = await service.ResolveAsync(prompter, false, snapshot.SelectionId, "bcdev", null, false, null, Live(), default);

        Assert.Equal(SelectionKind.Invalid, result.Kind);
    }

    [Fact]
    public async Task When_asking_fails_the_userChoice_guard_applies()
    {
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter { Answer = (_, _, _) => PromptResult.Unavailable };

        var withoutChoice = await service.ResolveAsync(prompter, false, snapshot.SelectionId, "bcdev", null, false, null, Live(), default);
        var withChoice = await service.ResolveAsync(prompter, false, snapshot.SelectionId, "bcdev", null, false, "1", Live(), default);

        Assert.Equal(SelectionKind.Invalid, withoutChoice.Kind);
        Assert.Equal(SelectionKind.Resolved, withChoice.Kind);
        Assert.Equal(SelectionMethod.UserChoice, withChoice.Selection!.Method);
    }

    [Fact]
    public async Task A_prompter_that_throws_is_treated_as_unavailable()
    {
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter { Answer = (_, _, _) => throw new InvalidOperationException("client does not support it") };

        var result = await service.ResolveAsync(prompter, false, snapshot.SelectionId, "bcdev", null, false, "bcdev", Live(), default);

        Assert.Equal(SelectionKind.Resolved, result.Kind);
    }

    [Fact]
    public async Task Containers_that_no_longer_exist_are_rejected_after_the_other_checks()
    {
        var (service, snapshot, _) = Create();

        var result = await service.ResolveAsync(new NoPrompter(), true, snapshot.SelectionId, null, null, true, "all", Live("bcdev"), default);

        Assert.Equal(SelectionKind.Invalid, result.Kind);
        Assert.Contains("bctest", result.Error);
        Assert.Contains("bcprod", result.Error);
    }

    [Fact]
    public async Task An_unknown_live_list_skips_the_early_check()
    {
        var (service, snapshot, _) = Create();

        var result = await service.ResolveAsync(new NoPrompter(), false, snapshot.SelectionId, "bcdev", null, false, "1", _ => Task.FromResult<IReadOnlyList<string>?>(null), default);

        Assert.Equal(SelectionKind.Resolved, result.Kind);
    }

    [Fact]
    public async Task All_is_resolved_from_the_snapshot_and_reported()
    {
        var (service, snapshot, _) = Create();

        var result = await service.ResolveAsync(new NoPrompter(), true, snapshot.SelectionId, null, null, true, "all", Live(), default);

        Assert.True(result.Selection!.ResolvedFromAll);
        Assert.Equal(3, result.Selection.Containers.Count);
    }

    [Fact]
    public async Task Validation_errors_never_reach_the_prompter_or_the_live_list()
    {
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter();
        var listed = false;

        var result = await service.ResolveAsync(prompter, false, "expired-or-unknown", "bcdev", null, false, null, _ => { listed = true; return Task.FromResult<IReadOnlyList<string>?>(Array.Empty<string>()); }, default);

        Assert.Equal(SelectionKind.Invalid, result.Kind);
        Assert.Empty(prompter.Asked);
        Assert.False(listed);
    }
}
