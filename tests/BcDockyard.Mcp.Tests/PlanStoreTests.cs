using BcDockyard.Mcp.Plans;
using BcDockyard.Mcp.Tests.Support;

namespace BcDockyard.Mcp.Tests;

public class PlanStoreTests
{
    private static StoredPlan NewPlan(PlanStore store, string operation = "uninstall") => store.Create(operation, "bcdev", "default", "{}");

    [Fact]
    public void A_plan_can_be_consumed_exactly_once()
    {
        var store = new PlanStore(new ManualTimeProvider());
        var plan = NewPlan(store);

        var first = store.TryConsume(plan.PlanId, "uninstall");
        var second = store.TryConsume(plan.PlanId, "uninstall");

        Assert.Equal(plan.PlanId, first.Plan!.PlanId);
        Assert.Null(second.Plan);
        Assert.Contains("already used", second.Rejection);
    }

    [Fact]
    public void Unknown_plan_is_rejected()
    {
        var result = new PlanStore().TryConsume("nope", "install");

        Assert.Null(result.Plan);
        Assert.Contains("unknown", result.Rejection);
    }

    [Fact]
    public void Plan_expires_after_ten_minutes()
    {
        var clock = new ManualTimeProvider();
        var store = new PlanStore(clock);
        var plan = NewPlan(store);

        clock.Advance(TimeSpan.FromMinutes(10));
        var result = store.TryConsume(plan.PlanId, "uninstall");

        Assert.Null(result.Plan);
        Assert.Contains("expired", result.Rejection);
    }

    [Fact]
    public void Wrong_operation_is_rejected_and_does_not_burn_the_plan()
    {
        var store = new PlanStore(new ManualTimeProvider());
        var plan = NewPlan(store, "install");

        var wrong = store.TryConsume(plan.PlanId, "uninstall");
        var right = store.TryConsume(plan.PlanId, "install");

        Assert.Contains("install preview", wrong.Rejection);
        Assert.NotNull(right.Plan);
    }

    [Fact]
    public void Store_holds_at_most_20_plans_and_drops_used_ones_first()
    {
        var store = new PlanStore(new ManualTimeProvider());
        var first = NewPlan(store);
        var second = NewPlan(store);
        store.TryConsume(second.PlanId, "uninstall");
        for (var i = 0; i < PlanStore.MaxEntries - 2; i++)
        {
            NewPlan(store);
        }

        NewPlan(store); // 21st: the used plan makes room

        Assert.Equal(PlanStore.MaxEntries, store.Count);
        Assert.Contains("unknown", store.TryConsume(second.PlanId, "uninstall").Rejection);
        Assert.NotNull(store.TryConsume(first.PlanId, "uninstall").Plan);
    }

    [Fact]
    public async Task Concurrent_consumption_has_exactly_one_winner()
    {
        var store = new PlanStore(new ManualTimeProvider());
        var plan = NewPlan(store);

        var results = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => store.TryConsume(plan.PlanId, "uninstall"))));

        Assert.Single(results, r => r.Plan is not null);
    }

    [Fact]
    public void A_released_plan_can_be_consumed_again_but_only_once_more()
    {
        var store = new PlanStore(new ManualTimeProvider());
        var plan = NewPlan(store);
        Assert.NotNull(store.TryConsume(plan.PlanId, "uninstall").Plan);

        store.Release(plan.PlanId);

        Assert.NotNull(store.TryConsume(plan.PlanId, "uninstall").Plan);
        Assert.Contains("already used", store.TryConsume(plan.PlanId, "uninstall").Rejection);
    }

    [Fact]
    public void Releasing_an_unknown_plan_is_harmless()
    {
        new PlanStore().Release("nope");
    }

    [Fact]
    public void Switching_to_chat_changes_the_confirmation_and_keeps_the_plan_usable()
    {
        var store = new PlanStore();
        var plan = store.Create("uninstall", "bcdev", "default", "{}", "form");
        Assert.NotNull(store.TryConsume(plan.PlanId, "uninstall").Plan);

        Assert.True(store.SwitchToChat(plan.PlanId));

        var again = store.TryConsume(plan.PlanId, "uninstall").Plan;
        Assert.NotNull(again);
        Assert.Equal("chat", again!.ConfirmBy);
        Assert.False(store.SwitchToChat("nope"));
    }
}
