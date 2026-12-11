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
    public async Task Without_elicitation_the_names_are_checked_against_the_snapshot()
    {
        var (service, snapshot, _) = Create();

        var ok = await service.ResolveAsync(new NoPrompter(), false, snapshot.SelectionId, "bctest", null, false, Live(), default);
        var notInList = await service.ResolveAsync(new NoPrompter(), false, snapshot.SelectionId, "other", null, false, Live(), default);
        var noSnapshot = await service.ResolveAsync(new NoPrompter(), false, null, "bctest", null, false, Live(), default);

        Assert.Equal(SelectionKind.Resolved, ok.Kind);
        Assert.Equal(SelectionMethod.Snapshot, ok.Selection!.Method);
        Assert.Equal(SelectionKind.Invalid, notInList.Kind);
        Assert.Equal(SelectionKind.Invalid, noSnapshot.Kind);
    }

    [Fact]
    public async Task With_elicitation_the_user_is_asked_with_the_agents_names_preselected()
    {
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter();

        var result = await service.ResolveAsync(prompter, true, snapshot.SelectionId, null, new[] { "bcdev", "bctest" }, false, Live(), default);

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

        var result = await service.ResolveAsync(prompter, false, snapshot.SelectionId, "bcdev", null, false, Live(), default);

        Assert.Equal(SelectionKind.Resolved, result.Kind);
        Assert.Equal(new[] { "bcprod" }, result.Selection!.Containers);
    }

    [Fact]
    public async Task Declining_cancels_and_nothing_is_listed_or_run()
    {
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter { Answer = (_, _, _) => PromptResult.Declined };
        var listed = false;

        var result = await service.ResolveAsync(prompter, false, snapshot.SelectionId, "bcdev", null, false, _ => { listed = true; return Task.FromResult<IReadOnlyList<string>?>(new[] { "bcdev" }); }, default);

        Assert.Equal(SelectionKind.Cancelled, result.Kind);
        Assert.Null(result.Selection);
        Assert.False(listed);
    }

    [Fact]
    public async Task An_answer_outside_the_snapshot_is_rejected()
    {
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter { Answer = (_, _, _) => new PromptResult(PromptOutcome.Chosen, new[] { "evil" }) };

        var result = await service.ResolveAsync(prompter, false, snapshot.SelectionId, "bcdev", null, false, Live(), default);

        Assert.Equal(SelectionKind.Invalid, result.Kind);
    }

    [Fact]
    public async Task A_single_tool_never_accepts_two_answers()
    {
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter { Answer = (_, _, _) => new PromptResult(PromptOutcome.Chosen, new[] { "bcdev", "bctest" }) };

        var result = await service.ResolveAsync(prompter, false, snapshot.SelectionId, "bcdev", null, false, Live(), default);

        Assert.Equal(SelectionKind.Invalid, result.Kind);
    }

    [Fact]
    public async Task A_state_changing_selection_works_once_and_a_read_only_one_can_be_reused()
    {
        // N3: "restart all my containers" must not become N restarts from one list the user saw once.
        var (service, snapshot, _) = Create();

        var first = await service.ResolveAsync(new NoPrompter(), false, snapshot.SelectionId, "bcdev", null, false, Live(), default, singleUse: true);
        var second = await service.ResolveAsync(new NoPrompter(), false, snapshot.SelectionId, "bctest", null, false, Live(), default, singleUse: true);
        var readOnlyA = await service.ResolveAsync(new NoPrompter(), true, snapshot.SelectionId, null, new[] { "bcdev" }, false, Live(), default);

        Assert.Equal(SelectionKind.Resolved, first.Kind);
        Assert.Equal(SelectionKind.Invalid, second.Kind);
        Assert.Contains("unknown", second.Error, StringComparison.Ordinal);
        Assert.Equal(SelectionKind.Invalid, readOnlyA.Kind); // consumed for every tool: list again

        var (service2, snapshot2, _) = Create();
        var a = await service2.ResolveAsync(new NoPrompter(), true, snapshot2.SelectionId, null, new[] { "bcdev" }, false, Live(), default);
        var b = await service2.ResolveAsync(new NoPrompter(), true, snapshot2.SelectionId, null, new[] { "bctest" }, false, Live(), default);
        Assert.Equal(SelectionKind.Resolved, a.Kind);
        Assert.Equal(SelectionKind.Resolved, b.Kind);
    }

    [Fact]
    public async Task A_mistake_in_the_request_does_not_use_up_the_selection_and_a_form_failure_does_not_either()
    {
        var (service, snapshot, _) = Create();
        var broken = new FakePrompter { Answer = (_, _, _) => throw new InvalidOperationException("transport is shutting down") };

        var wrongName = await service.ResolveAsync(new NoPrompter(), false, snapshot.SelectionId, "other", null, false, Live(), default, singleUse: true);
        var formFailed = await service.ResolveAsync(broken, false, snapshot.SelectionId, "bcdev", null, false, Live(), default, singleUse: true);
        var retried = await service.ResolveAsync(new FakePrompter(), false, snapshot.SelectionId, "bcdev", null, false, Live(), default, singleUse: true);
        var again = await service.ResolveAsync(new FakePrompter(), false, snapshot.SelectionId, "bcdev", null, false, Live(), default, singleUse: true);

        Assert.Equal(SelectionKind.Invalid, wrongName.Kind);
        Assert.Equal(SelectionKind.Invalid, formFailed.Kind);
        Assert.Equal(SelectionKind.Resolved, retried.Kind);
        Assert.Equal(SelectionKind.Invalid, again.Kind);
    }

    [Fact]
    public async Task A_declined_form_also_uses_up_a_state_changing_selection()
    {
        var (service, snapshot, _) = Create();
        var decline = new FakePrompter { Answer = (_, _, _) => PromptResult.Declined };

        var declined = await service.ResolveAsync(decline, false, snapshot.SelectionId, "bcdev", null, false, Live(), default, singleUse: true);
        var after = await service.ResolveAsync(new NoPrompter(), false, snapshot.SelectionId, "bcdev", null, false, Live(), default, singleUse: true);

        Assert.Equal(SelectionKind.Cancelled, declined.Kind);
        Assert.Equal(SelectionKind.Invalid, after.Kind);
    }

    [Fact]
    public async Task A_form_that_cannot_be_shown_closes_the_selection_instead_of_using_the_agents_names()
    {
        // The client advertised forms, so a failure is not "the user cannot be asked": the agent's names must not stand (C3).
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter { Answer = (_, _, _) => throw new InvalidOperationException("transport is shutting down") };

        var result = await service.ResolveAsync(prompter, false, snapshot.SelectionId, "bcdev", null, false, Live(), default);

        Assert.Equal(SelectionKind.Invalid, result.Kind);
        Assert.Contains("selection form could not be shown", result.Error, StringComparison.Ordinal);
        Assert.Null(result.Selection);
    }

    [Fact]
    public async Task A_protocol_error_from_the_form_also_closes_the_selection()
    {
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter { Answer = (_, _, _) => throw new ModelContextProtocol.McpException("client error") };

        var result = await service.ResolveAsync(prompter, false, snapshot.SelectionId, "bcdev", null, false, Live(), default);

        Assert.Equal(SelectionKind.Invalid, result.Kind);
    }

    [Fact]
    public async Task Containers_that_no_longer_exist_are_rejected_after_the_other_checks()
    {
        var (service, snapshot, _) = Create();

        var result = await service.ResolveAsync(new NoPrompter(), true, snapshot.SelectionId, null, null, true, Live("bcdev"), default);

        Assert.Equal(SelectionKind.Invalid, result.Kind);
        Assert.Contains("bctest", result.Error);
        Assert.Contains("bcprod", result.Error);
    }

    [Fact]
    public async Task An_unknown_live_list_skips_the_early_check()
    {
        var (service, snapshot, _) = Create();

        var result = await service.ResolveAsync(new NoPrompter(), false, snapshot.SelectionId, "bcdev", null, false, _ => Task.FromResult<IReadOnlyList<string>?>(null), default);

        Assert.Equal(SelectionKind.Resolved, result.Kind);
    }

    [Fact]
    public async Task All_is_resolved_from_the_snapshot_and_reported()
    {
        var (service, snapshot, _) = Create();

        var result = await service.ResolveAsync(new NoPrompter(), true, snapshot.SelectionId, null, null, true, Live(), default);

        Assert.True(result.Selection!.ResolvedFromAll);
        Assert.Equal(3, result.Selection.Containers.Count);
    }

    [Fact]
    public async Task Validation_errors_never_reach_the_prompter_or_the_live_list()
    {
        var (service, snapshot, _) = Create();
        var prompter = new FakePrompter();
        var listed = false;

        var result = await service.ResolveAsync(prompter, false, "expired-or-unknown", "bcdev", null, false, _ => { listed = true; return Task.FromResult<IReadOnlyList<string>?>(Array.Empty<string>()); }, default);

        Assert.Equal(SelectionKind.Invalid, result.Kind);
        Assert.Empty(prompter.Asked);
        Assert.False(listed);
    }
}
