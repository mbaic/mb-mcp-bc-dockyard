using System.Text.Json;
using BcDockyard.Mcp.Security;
using BcDockyard.Mcp.Tests.Support;

namespace BcDockyard.Mcp.Tests;

public class AuditLogTests
{
    [Fact]
    public void Two_writers_can_append_to_the_same_daily_file_at_once()
    {
        // Several server processes (VS Code windows, Copilot CLI) share the audit folder (C1).
        var dir = TestPaths.NewTempDirectory();
        var clock = new ManualTimeProvider();
        var writers = new[] { new AuditLog(dir, clock, user: "a"), new AuditLog(dir, clock, user: "b") };

        Parallel.For(0, 100, i => writers[i % 2].Write(new AuditEntry("stop_container", new[] { "bcdev" }, "started", $"job{i}")));

        var lines = TestPaths.ReadAllLinesShared(Path.Combine(dir, "audit-20261204.jsonl"));
        Assert.Equal(100, lines.Length);
        Assert.All(lines, l => JsonDocument.Parse(l).Dispose());
    }

    [Fact]
    public void Entries_are_written_as_json_lines_into_a_daily_file_and_are_redacted()
    {
        var dir = TestPaths.NewTempDirectory();
        var clock = new ManualTimeProvider();
        var audit = new AuditLog(dir, clock, user: "DOMAIN\\alice");

        audit.Write(new AuditEntry("stop_container", new[] { "bcdev", "bctest" }, "started", "job1", null, "Snapshot", "password=hunter2"));
        audit.Write(new AuditEntry("stop_container", new[] { "bcdev" }, "succeeded", "job1"));

        var file = Path.Combine(dir, "audit-20261204.jsonl");
        var lines = File.ReadAllLines(file);
        Assert.Equal(2, lines.Length);
        using var first = JsonDocument.Parse(lines[0]);
        Assert.Equal("stop_container", first.RootElement.GetProperty("tool").GetString());
        Assert.Equal("DOMAIN\\alice", first.RootElement.GetProperty("user").GetString());
        Assert.Equal("job1", first.RootElement.GetProperty("jobId").GetString());
        Assert.Equal("Snapshot", first.RootElement.GetProperty("selectionMethod").GetString());
        Assert.Equal(2, first.RootElement.GetProperty("containers").GetArrayLength());
        Assert.StartsWith("2026-12-04T12:00:00", first.RootElement.GetProperty("timestampUtc").GetString());
        Assert.DoesNotContain("hunter2", File.ReadAllText(file));
    }

    [Fact]
    public void A_new_day_starts_a_new_file()
    {
        var dir = TestPaths.NewTempDirectory();
        var clock = new ManualTimeProvider();
        var audit = new AuditLog(dir, clock);

        audit.Write(new AuditEntry("t", new[] { "a" }, "started"));
        clock.Advance(TimeSpan.FromDays(1));
        audit.Write(new AuditEntry("t", new[] { "a" }, "started"));

        Assert.True(File.Exists(Path.Combine(dir, "audit-20261204.jsonl")));
        Assert.True(File.Exists(Path.Combine(dir, "audit-20261205.jsonl")));
    }

    [Fact]
    public void Files_older_than_30_days_are_deleted()
    {
        var dir = TestPaths.NewTempDirectory();
        File.WriteAllText(Path.Combine(dir, "audit-20261001.jsonl"), "old\n");
        File.WriteAllText(Path.Combine(dir, "audit-20261110.jsonl"), "recent\n");
        File.WriteAllText(Path.Combine(dir, "other.txt"), "keep\n");
        var audit = new AuditLog(dir, new ManualTimeProvider());

        audit.Cleanup();

        Assert.False(File.Exists(Path.Combine(dir, "audit-20261001.jsonl")));
        Assert.True(File.Exists(Path.Combine(dir, "audit-20261110.jsonl")));
        Assert.True(File.Exists(Path.Combine(dir, "other.txt")));
    }

    [Fact]
    public void An_unwritable_audit_folder_raises_AuditException()
    {
        var blocker = Path.Combine(TestPaths.NewTempDirectory(), "file");
        File.WriteAllText(blocker, "x");
        var audit = new AuditLog(Path.Combine(blocker, "audit"), new ManualTimeProvider()); // a folder below a file

        Assert.Throws<AuditException>(() => audit.Write(new AuditEntry("t", new[] { "a" }, "started")));
    }
}

public class RateLimiterTests
{
    [Fact]
    public void Calls_over_the_limit_are_rejected_until_the_window_moves()
    {
        var clock = new ManualTimeProvider();
        var limiter = new RateLimiter(3, clock);

        Assert.True(limiter.TryAcquire(out _));
        Assert.True(limiter.TryAcquire(out _));
        Assert.True(limiter.TryAcquire(out _));
        Assert.False(limiter.TryAcquire(out var retry));
        Assert.InRange(retry, 1, 60);

        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True(limiter.TryAcquire(out _));
    }

    [Fact]
    public void Rejected_calls_do_not_extend_the_window()
    {
        var clock = new ManualTimeProvider();
        var limiter = new RateLimiter(1, clock);
        limiter.TryAcquire(out _);

        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.False(limiter.TryAcquire(out _));
        clock.Advance(TimeSpan.FromSeconds(31));

        Assert.True(limiter.TryAcquire(out _));
    }
}

public class TempFilesTests
{
    [Fact]
    public void Directory_is_created_and_restricted_to_the_current_user()
    {
        var root = TestPaths.NewTempDirectory();

        var path = TempFiles.EnsureDirectory(root);

        Assert.True(Directory.Exists(path));
        if (OperatingSystem.IsWindows())
        {
            var rules = new DirectoryInfo(path).GetAccessControl().GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier));
            var me = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            foreach (System.Security.AccessControl.FileSystemAccessRule rule in rules)
            {
                Assert.Equal(me, rule.IdentityReference);
            }

            Assert.False(new DirectoryInfo(path).GetAccessControl().AreAccessRulesProtected is false);
        }
        else
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(path));
        }

        Assert.Equal(path, TempFiles.EnsureDirectory(root)); // idempotent
    }

    [Fact]
    public void Result_paths_are_unique()
    {
        var dir = TestPaths.NewTempDirectory();

        Assert.NotEqual(TempFiles.NewResultPath(dir), TempFiles.NewResultPath(dir));
        Assert.StartsWith("bcdockyard-", Path.GetFileName(TempFiles.NewResultPath(dir)));
    }

    [Fact]
    public void Stale_stage_folders_are_removed_and_fresh_ones_stay()
    {
        // W6: a killed install never reaches its finally block, so its copies of the .app files would stay.
        var dir = TestPaths.NewTempDirectory();
        var stale = Path.Combine(dir, "stage-" + Guid.NewGuid().ToString("N"));
        var fresh = Path.Combine(dir, "stage-" + Guid.NewGuid().ToString("N"));
        var foreign = Path.Combine(dir, "unrelated");
        foreach (var folder in new[] { stale, fresh, foreign })
        {
            Directory.CreateDirectory(Path.Combine(folder, "0"));
            File.WriteAllText(Path.Combine(folder, "0", "One.app"), "x");
        }

        Directory.SetLastWriteTimeUtc(stale, DateTime.UtcNow - TimeSpan.FromHours(2));
        Directory.SetLastWriteTimeUtc(foreign, DateTime.UtcNow - TimeSpan.FromHours(2));

        var deleted = TempFiles.CleanStale(dir);

        Assert.Equal(1, deleted);
        Assert.False(Directory.Exists(stale));
        Assert.True(Directory.Exists(fresh));
        Assert.True(Directory.Exists(foreign));
    }

    [Fact]
    public void A_stage_whose_install_still_holds_its_lock_is_never_removed_however_old_it_is()
    {
        // N6: another server instance (another VS Code window, any job timeout) must not delete the files of a running install.
        var dir = TestPaths.NewTempDirectory();
        var stage = Path.Combine(dir, "stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var lockFile = Path.Combine(stage, TempFiles.StageLockName);
        var running = new FileStream(lockFile, FileMode.Create, FileAccess.ReadWrite, FileShare.None); // what Invoke-BcDockyardInstall does
        Directory.SetLastWriteTimeUtc(stage, DateTime.UtcNow - TimeSpan.FromHours(5));

        var whileRunning = TempFiles.CleanStale(dir);
        running.Dispose(); // the install ended or its process was killed: the OS releases the lock
        var afterwards = TempFiles.CleanStale(dir);

        Assert.Equal(0, whileRunning);
        Assert.Equal(1, afterwards);
        Assert.False(Directory.Exists(stage));
    }

    [Fact]
    public void A_stale_stage_link_is_not_followed_or_deleted()
    {
        var dir = TestPaths.NewTempDirectory();
        var target = TestPaths.NewTempDirectory();
        File.WriteAllText(Path.Combine(target, "keep.txt"), "x");
        var link = Path.Combine(dir, "stage-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateSymbolicLink(link, target);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return; // creating links needs a privilege on some Windows machines
        }

        Directory.SetLastWriteTimeUtc(link, DateTime.UtcNow - TimeSpan.FromHours(2));

        TempFiles.CleanStale(dir);

        Assert.True(File.Exists(Path.Combine(target, "keep.txt")));
    }

    [Fact]
    public void A_link_in_place_of_the_temp_folder_is_refused()
    {
        // Setting an ACL on a link would change the ACL of its target (C10).
        var root = TestPaths.NewTempDirectory();
        var target = TestPaths.NewTempDirectory();
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(root, "bc-dockyard"), target);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return;
        }

        Assert.Throws<InvalidOperationException>(() => TempFiles.EnsureDirectory(root));
    }

    [Fact]
    public void Stale_files_are_removed_and_fresh_ones_stay()
    {
        var dir = TestPaths.NewTempDirectory();
        var stale = TempFiles.NewResultPath(dir);
        var fresh = TempFiles.NewResultPath(dir);
        var foreign = Path.Combine(dir, "unrelated.json");
        foreach (var file in new[] { stale, fresh, foreign })
        {
            File.WriteAllText(file, "{}");
        }

        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow - TimeSpan.FromHours(2));
        File.SetLastWriteTimeUtc(foreign, DateTime.UtcNow - TimeSpan.FromHours(2));

        var deleted = TempFiles.CleanStale(dir);

        Assert.Equal(1, deleted);
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(foreign));
    }
}
