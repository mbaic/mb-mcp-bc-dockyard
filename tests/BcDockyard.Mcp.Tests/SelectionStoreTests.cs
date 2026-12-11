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
}
