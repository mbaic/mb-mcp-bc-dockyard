using System.Text.RegularExpressions;

namespace BcDockyard.Mcp.Selection;

/// <summary>One numbered entry of a container list snapshot.</summary>
public sealed record SelectionEntry(int Number, string Name);

/// <summary>Server-side snapshot of the container names shown to the user (plan section 7.11).</summary>
public sealed record SelectionSnapshot(string SelectionId, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc, IReadOnlyList<SelectionEntry> Entries);

/// <summary>Outcome of <see cref="SelectionStore.TryGet"/>: a snapshot, or the reason there is none ("unknown" / "expired").</summary>
public sealed record SelectionLookup(SelectionSnapshot? Snapshot, string? Rejection);

/// <summary>Outcome of parsing the user's verbatim answer: resolved names, or a precise error.</summary>
public sealed record UserChoiceResult(IReadOnlyList<string>? Names, string? Error);

/// <summary>
/// In-memory store of container list snapshots (max 50, valid 10 minutes, plan sections 5.6 and 7.11). A snapshot may be
/// reused within its lifetime, but every operation still needs the user's choice.
/// </summary>
public sealed class SelectionStore
{
    public const int MaxEntries = 50;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private static readonly Regex NumberToken = new(@"^#?(\d{1,6})$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex RangeToken = new(@"^#?(\d{1,6})-#?(\d{1,6})$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly char[] Separators = { ',', ';', ' ', '\t', '\r', '\n', '&', '+' };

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

    /// <summary>
    /// Parses the user's verbatim answer against a snapshot: numbers (<c>2</c>, <c>#2</c>), lists (<c>2,3</c>, <c>2 and 3</c>),
    /// ranges (<c>1-3</c>), names (case-insensitive) and <c>all</c>. Any word that is none of these is an error.
    /// A name wins over a number or range reading (a container may be called "2-3").
    /// </summary>
    public UserChoiceResult ResolveUserChoice(SelectionSnapshot snapshot, string userChoice)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var resolved = new List<string>();

        void Add(string name)
        {
            if (!resolved.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                resolved.Add(name);
            }
        }

        foreach (var raw in userChoice.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw.Trim('"', '\'', '.', '!', '?');
            if (token.Length == 0 || string.Equals(token, "and", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(token, "all", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var entry in snapshot.Entries)
                {
                    Add(entry.Name);
                }

                continue;
            }

            var byName = snapshot.Entries.FirstOrDefault(e => string.Equals(e.Name, token, StringComparison.OrdinalIgnoreCase));
            if (byName is not null)
            {
                Add(byName.Name);
                continue;
            }

            var range = RangeToken.Match(token);
            if (range.Success)
            {
                var from = int.Parse(range.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                var to = int.Parse(range.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (from > to)
                {
                    return new UserChoiceResult(null, $"Range '{token}' is reversed.");
                }

                for (var number = from; number <= to; number++)
                {
                    var entry = snapshot.Entries.FirstOrDefault(e => e.Number == number);
                    if (entry is null)
                    {
                        return new UserChoiceResult(null, $"Number {number} is not in the list (1-{snapshot.Entries.Count}).");
                    }

                    Add(entry.Name);
                }

                continue;
            }

            var single = NumberToken.Match(token);
            if (single.Success)
            {
                var number = int.Parse(single.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                var entry = snapshot.Entries.FirstOrDefault(e => e.Number == number);
                if (entry is null)
                {
                    return new UserChoiceResult(null, $"Number {number} is not in the list (1-{snapshot.Entries.Count}).");
                }

                Add(entry.Name);
                continue;
            }

            return new UserChoiceResult(null, $"'{token}' is not a number, a container name from the list or 'all'.");
        }

        return resolved.Count == 0
            ? new UserChoiceResult(null, "userChoice names no container.")
            : new UserChoiceResult(resolved, null);
    }
}
