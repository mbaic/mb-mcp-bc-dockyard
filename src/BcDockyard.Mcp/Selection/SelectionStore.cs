namespace BcDockyard.Mcp.Selection;

/// <summary>One numbered entry of a container list snapshot.</summary>
public sealed record SelectionEntry(int Number, string Name);

/// <summary>Server-side snapshot of the container names shown to the user.</summary>
public sealed record SelectionSnapshot(string SelectionId, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc, IReadOnlyList<SelectionEntry> Entries);

/// <summary>Outcome of <see cref="SelectionStore.TryGet"/>: a snapshot, or the reason there is none ("unknown" / "expired").</summary>
public sealed record SelectionLookup(SelectionSnapshot? Snapshot, string? Rejection);

/// <summary>
/// In-memory store of container list snapshots (docs/requirements.md section 4). Read-only tools may reuse a
/// snapshot within its lifetime; state-changing tools use it once (<see cref="TryConsume"/>, D60).
/// </summary>
public sealed class SelectionStore
{
    public const int MaxEntries = 50;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly List<SelectionSnapshot> _snapshots = new();

    public SelectionStore(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Stores a snapshot. Numbers are 1-based in the order of <paramref name="namesInOrder"/>.</summary>
    public SelectionSnapshot Create(IReadOnlyList<string> namesInOrder)
    {
        ArgumentNullException.ThrowIfNull(namesInOrder);
        var now = _time.GetUtcNow();
        var entries = namesInOrder.Select((name, index) => new SelectionEntry(index + 1, name)).ToList();
        var snapshot = new SelectionSnapshot(Guid.NewGuid().ToString("N"), now, now + Lifetime, entries);

        lock (_gate)
        {
            _snapshots.RemoveAll(s => s.ExpiresUtc <= now);
            while (_snapshots.Count >= MaxEntries)
            {
                _snapshots.RemoveAt(0); // oldest first
            }

            _snapshots.Add(snapshot);
        }

        return snapshot;
    }

    /// <summary>Removes a snapshot so it cannot be used again. False when it is not there (used, expired or never existed).</summary>
    public bool TryConsume(string selectionId)
    {
        lock (_gate)
        {
            return _snapshots.RemoveAll(s => string.Equals(s.SelectionId, selectionId, StringComparison.Ordinal)) > 0;
        }
    }

    public SelectionLookup TryGet(string selectionId)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            var snapshot = _snapshots.FirstOrDefault(s => string.Equals(s.SelectionId, selectionId, StringComparison.Ordinal));
            if (snapshot is null)
            {
                return new SelectionLookup(null, "unknown");
            }

            if (snapshot.ExpiresUtc <= now)
            {
                _snapshots.Remove(snapshot);
                return new SelectionLookup(null, "expired");
            }

            return new SelectionLookup(snapshot, null);
        }
    }
}
