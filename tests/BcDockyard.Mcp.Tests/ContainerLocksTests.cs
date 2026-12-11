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
    public void A_second_process_holding_the_same_container_is_reported_as_busy_in_another_session()
    {
        // Two ContainerLocks over one folder stand for two server processes (VS Code window and Copilot CLI): the OS file
        // lock, not the in-memory table, is what keeps them apart (C1).
        var folder = Path.Combine(Support.TestPaths.NewTempDirectory(), "locks");
        var processA = new ContainerLocks(folder);
        var processB = new ContainerLocks(folder);

        using var held = processA.TryAcquireAll(new[] { "bcdev" }, "job-a").Lease;
        var other = processB.TryAcquireAll(new[] { "a", "BCDEV" }, "job-b");

        Assert.NotNull(held);
        Assert.Null(other.Lease);
        Assert.Equal("BCDEV", other.BusyContainer, ignoreCase: true);
        Assert.Null(other.BusyOwner); // not one of our jobs
        Assert.False(processB.IsLocked("a")); // all or nothing: the in-memory lock of "a" was given back
    }

    [Fact]
    public void A_lock_folder_that_cannot_be_used_gives_the_in_memory_lock_back()
    {
        // N4: a lock folder that is a file makes opening the lock files throw. The container must not stay "busy" for a job
        // that never started, and the next call must work as soon as the folder is usable again.
        var root = Support.TestPaths.NewTempDirectory();
        var folder = Path.Combine(root, "locks");
        File.WriteAllText(folder, "not a folder");
        var locks = new ContainerLocks(folder);

        Assert.ThrowsAny<Exception>(() => locks.TryAcquireAll(new[] { "bcdev", "bctest" }, "job-1"));

        Assert.False(locks.IsLocked("bcdev"));
        Assert.False(locks.IsLocked("bctest"));
        File.Delete(folder);
        using var again = locks.TryAcquireAll(new[] { "bcdev", "bctest" }, "job-2").Lease;
        Assert.NotNull(again);
    }

    [Fact]
    public void A_failure_on_the_second_lock_file_closes_the_first_one()
    {
        // N4: the files opened before the failure stay open (and locked) until the process ends if they are not closed.
        var folder = Path.Combine(Support.TestPaths.NewTempDirectory(), "locks");
        Directory.CreateDirectory(folder);
        var locks = new ContainerLocks(folder);
        var other = new ContainerLocks(folder);
        // "bcdev" sorts first and opens; "bctest" cannot: its lock file name is taken by a directory.
        var blocked = Path.Combine(folder, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("bctest")))[..16] + ".lock");
        Directory.CreateDirectory(blocked);

        Assert.ThrowsAny<Exception>(() => locks.TryAcquireAll(new[] { "bcdev", "bctest" }, "job-1"));

        using var free = other.TryAcquireAll(new[] { "bcdev" }, "job-2").Lease;
        Assert.NotNull(free); // the first lock file was closed
        Assert.False(locks.IsLocked("bcdev"));
    }

    [Fact]
    public void The_file_lock_is_released_with_the_lease()
    {
        var folder = Path.Combine(Support.TestPaths.NewTempDirectory(), "locks");
        var processA = new ContainerLocks(folder);
        var processB = new ContainerLocks(folder);

        processA.TryAcquireAll(new[] { "bcdev" }, "job-a").Lease!.Dispose();
        using var again = processB.TryAcquireAll(new[] { "bcdev" }, "job-b").Lease;

        Assert.NotNull(again);
    }

    [Fact]
    public void Reserved_device_names_work_as_container_names()
    {
        // The lock file name is a hash, because "con" or "nul" cannot be file names on Windows.
        var locks = new ContainerLocks(Path.Combine(Support.TestPaths.NewTempDirectory(), "locks"));

        using var lease = locks.TryAcquireAll(new[] { "con", "nul" }, "job-1").Lease;

        Assert.NotNull(lease);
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
