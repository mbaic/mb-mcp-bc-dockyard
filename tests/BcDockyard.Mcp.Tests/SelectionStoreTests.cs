using BcDockyard.Mcp.Selection;
using BcDockyard.Mcp.Tests.Support;

namespace BcDockyard.Mcp.Tests;

public class SelectionStoreTests
{
    private static readonly string[] Names = { "bcdev", "bctest", "bcprod", "2-3" };

    private static (SelectionStore Store, SelectionSnapshot Snapshot, ManualTimeProvider Clock) Create()
    {
        var clock = new ManualTimeProvider();
        var store = new SelectionStore(clock);
        return (store, store.Create(Names), clock);
    }

    [Fact]
    public void Numbers_are_one_based_in_the_given_order()
    {
        var (_, snapshot, _) = Create();

        Assert.Equal(1, snapshot.Entries[0].Number);
        Assert.Equal("bcdev", snapshot.Entries[0].Name);
        Assert.Equal(4, snapshot.Entries[3].Number);
    }

    [Fact]
    public void Snapshot_expires_after_ten_minutes()
    {
        var (store, snapshot, clock) = Create();

        clock.Advance(TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(59));
        Assert.NotNull(store.TryGet(snapshot.SelectionId).Snapshot);

        clock.Advance(TimeSpan.FromSeconds(2));
        var lookup = store.TryGet(snapshot.SelectionId);
        Assert.Null(lookup.Snapshot);
        Assert.Equal("expired", lookup.Rejection);
        Assert.Equal("unknown", store.TryGet(snapshot.SelectionId).Rejection);
    }

    [Fact]
    public void Store_keeps_at_most_50_snapshots_and_drops_the_oldest()
    {
        var store = new SelectionStore(new ManualTimeProvider());
        var first = store.Create(new[] { "a" });
        for (var i = 0; i < SelectionStore.MaxEntries; i++)
        {
            store.Create(new[] { "a" });
        }

        Assert.Equal("unknown", store.TryGet(first.SelectionId).Rejection);
    }

    [Fact]
    public void Expired_snapshots_are_evicted_before_live_ones()
    {
        var clock = new ManualTimeProvider();
        var store = new SelectionStore(clock);
        var old = store.Create(new[] { "a" });
        clock.Advance(TimeSpan.FromMinutes(11));
        var fresh = store.Create(new[] { "b" });

        Assert.Null(store.TryGet(old.SelectionId).Snapshot);
        Assert.NotNull(store.TryGet(fresh.SelectionId).Snapshot);
    }

    [Theory]
    [InlineData("2", new[] { "bctest" })]
    [InlineData("#2", new[] { "bctest" })]
    [InlineData("2,3", new[] { "bctest", "bcprod" })]
    [InlineData("2 and 3", new[] { "bctest", "bcprod" })]
    [InlineData("1-3", new[] { "bcdev", "bctest", "bcprod" })]
    [InlineData("bcdev", new[] { "bcdev" })]
    [InlineData("BCDEV, bctest", new[] { "bcdev", "bctest" })]
    [InlineData("all", new[] { "bcdev", "bctest", "bcprod", "2-3" })]
    [InlineData("All.", new[] { "bcdev", "bctest", "bcprod", "2-3" })]
    [InlineData("1, 1, #1", new[] { "bcdev" })]
    [InlineData("2-3", new[] { "2-3" })] // a name wins over a range reading
    public void User_choice_is_parsed(string answer, string[] expected)
    {
        var (store, snapshot, _) = Create();

        var result = store.ResolveUserChoice(snapshot, answer);

        Assert.Null(result.Error);
        Assert.Equal(expected, result.Names);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("5")]
    [InlineData("1-9")]
    [InlineData("3-1")]
    [InlineData("nope")]
    [InlineData("2 and nope")]
    [InlineData("")]
    [InlineData("and")]
    public void Bad_user_choice_is_an_error(string answer)
    {
        var (store, snapshot, _) = Create();

        var result = store.ResolveUserChoice(snapshot, answer);

        Assert.NotNull(result.Error);
        Assert.Null(result.Names);
    }
}
