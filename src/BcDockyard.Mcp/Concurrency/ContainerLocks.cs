using System.Security.Cryptography;
using System.Text;

namespace BcDockyard.Mcp.Concurrency;

/// <summary>
/// Result of <see cref="ContainerLocks.TryAcquireAll"/>: a lease, or the busy container and the job that holds it.
/// <see cref="BusyOwner"/> is null when another bc-dockyard process (another VS Code window, Copilot CLI) holds the container.
/// </summary>
public sealed record LockResult(IDisposable? Lease, string? BusyContainer, string? BusyOwner);

/// <summary>
/// Per-container locks for state-changing operations. A job normally locks one container; acquisition of several is
/// all-or-nothing: if any is busy nothing is taken and the busy container and its job id are reported. Read-only tools
/// never take a lock. One internal gate makes the multi-container check atomic, so no lock ordering is needed.
/// With a lock folder, each container also gets an exclusive OS file lock, so several server processes (VS Code windows,
/// Copilot CLI, the Copilot app each start their own) cannot change the same container at once. The OS releases the lock
/// when its process dies, so a stale lock is impossible.
/// </summary>
public sealed class ContainerLocks
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _owners = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _lockDirectory;

    /// <param name="lockDirectory">Folder for the cross-process lock files; null keeps the locks in this process only (tests).</param>
    public ContainerLocks(string? lockDirectory = null)
    {
        _lockDirectory = lockDirectory;
    }

    /// <param name="owner">Usually the job id; reported to the caller who finds a container busy.</param>
    public LockResult TryAcquireAll(IEnumerable<string> containers, string owner)
    {
        var names = containers.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        lock (_gate)
        {
            foreach (var name in names)
            {
                if (_owners.TryGetValue(name, out var holder))
                {
                    return new LockResult(null, name, holder);
                }
            }

            foreach (var name in names)
            {
                _owners[name] = owner;
            }
        }

        var files = new List<FileStream>();
        if (_lockDirectory is not null)
        {
            try
            {
                foreach (var name in names)
                {
                    var file = TryLockFile(name);
                    if (file is null)
                    {
                        DisposeAndRelease(files, names, owner);
                        return new LockResult(null, name, null);
                    }

                    files.Add(file);
                }
            }
            catch
            {
                // A lock folder that cannot be used (ACL, redirected profile) must not leave the in-process owners set:
                // every later call would report a job that never existed as busy (N4).
                DisposeAndRelease(files, names, owner);
                throw;
            }
        }

        return new LockResult(new Lease(this, names, owner, files), null, null);
    }

    private void DisposeAndRelease(List<FileStream> files, IReadOnlyList<string> names, string owner)
    {
        foreach (var taken in files)
        {
            taken.Dispose();
        }

        Release(names, owner);
    }

    // The file name is a hash: container names such as "con" or "nul" are reserved device names on Windows.
    private FileStream? TryLockFile(string container)
    {
        Directory.CreateDirectory(_lockDirectory!);
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(container.ToLowerInvariant())))[..16] + ".lock";
        try
        {
            return new FileStream(Path.Combine(_lockDirectory!, name), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException)
        {
            return null; // held by another bc-dockyard process
        }
    }

    public bool IsLocked(string container)
    {
        lock (_gate)
        {
            return _owners.ContainsKey(container);
        }
    }

    private void Release(IReadOnlyList<string> names, string owner)
    {
        lock (_gate)
        {
            foreach (var name in names)
            {
                if (_owners.TryGetValue(name, out var holder) && string.Equals(holder, owner, StringComparison.Ordinal))
                {
                    _owners.Remove(name);
                }
            }
        }
    }

    private sealed class Lease : IDisposable
    {
        private readonly ContainerLocks _owner;
        private readonly IReadOnlyList<string> _names;
        private readonly string _holder;
        private readonly List<FileStream> _files;
        private int _released;

        public Lease(ContainerLocks owner, IReadOnlyList<string> names, string holder, List<FileStream> files)
        {
            _owner = owner;
            _names = names;
            _holder = holder;
            _files = files;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                foreach (var file in _files)
                {
                    file.Dispose();
                }

                _owner.Release(_names, _holder);
            }
        }
    }
}
