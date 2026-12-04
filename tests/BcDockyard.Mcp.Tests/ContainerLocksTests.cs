using BcDockyard.Mcp.Concurrency;

namespace BcDockyard.Mcp.Tests;

public class ContainerLocksTests
{
    [Fact]
    public void Second_lock_on_the_same_container_is_rejected_and_names_the_owner()
    {
        var locks = new ContainerLocks();

        using var first = locks.TryAcquireAll(new[] { "bcdev" }, "job-1").Lease;
        var second = locks.TryAcquireAll(new[] { "BCDEV" }, "job-2");

        Assert.NotNull(first);
        Assert.Null(second.Lease);
        Assert.Equal("BCDEV", second.BusyContainer, ignoreCase: true);
        Assert.Equal("job-1", second.BusyOwner);
    }

    [Fact]
    public void Different_containers_can_run_in_parallel()
    {
        var locks = new ContainerLocks();

        using var a = locks.TryAcquireAll(new[] { "a" }, "job-1").Lease;
        using var b = locks.TryAcquireAll(new[] { "b" }, "job-2").Lease;

        Assert.NotNull(a);
        Assert.NotNull(b);
    }

    [Fact]
    public void Multi_container_acquisition_is_all_or_nothing()
    {
        var locks = new ContainerLocks();
        using var held = locks.TryAcquireAll(new[] { "b" }, "job-1").Lease;

        var result = locks.TryAcquireAll(new[] { "a", "b", "c" }, "job-2");

        Assert.Null(result.Lease);
        Assert.Equal("b", result.BusyContainer);
        Assert.False(locks.IsLocked("a"));
        Assert.False(locks.IsLocked("c"));
    }

    [Fact]
    public void Disposing_the_lease_releases_the_containers_once()
    {
        var locks = new ContainerLocks();
        var lease = locks.TryAcquireAll(new[] { "a", "b" }, "job-1").Lease!;

        lease.Dispose();
        var other = locks.TryAcquireAll(new[] { "a" }, "job-2").Lease;
        lease.Dispose(); // second dispose must not release job-2's lock

        Assert.NotNull(other);
        Assert.True(locks.IsLocked("a"));
        Assert.False(locks.IsLocked("b"));
    }

    [Fact]
    public async Task Concurrent_acquisition_has_exactly_one_winner()
    {
        var locks = new ContainerLocks();

        var results = await Task.WhenAll(Enumerable.Range(0, 32).Select(i => Task.Run(() => locks.TryAcquireAll(new[] { "a", "b" }, "job-" + i))));

        Assert.Single(results, r => r.Lease is not null);
    }
}
