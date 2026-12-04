namespace BcDockyard.Mcp.Concurrency;

/// <summary>Result of <see cref="ContainerLocks.TryAcquireAll"/>: a lease, or the busy container and the job that holds it.</summary>
public sealed record LockResult(IDisposable? Lease, string? BusyContainer, string? BusyOwner);

/// <summary>
/// Per-container locks for state-changing operations (plan section 7.7). Acquisition of several containers is
/// all-or-nothing: if any is busy nothing is taken and the busy container and its job id are reported. Read-only tools
/// never take a lock. One internal gate makes the multi-container check atomic, so no lock ordering is needed.
/// </summary>
public sealed class ContainerLocks
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _owners = new(StringComparer.OrdinalIgnoreCase);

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

        return new LockResult(new Lease(this, names, owner), null, null);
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
        private int _released;

        public Lease(ContainerLocks owner, IReadOnlyList<string> names, string holder)
        {
            _owner = owner;
            _names = names;
            _holder = holder;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _owner.Release(_names, _holder);
            }
        }
    }
}
