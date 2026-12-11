namespace BcDockyard.Mcp.Plans;

/// <summary>A stored preview plan.</summary>
public sealed record StoredPlan(
    string PlanId,
    string Operation,
    string Container,
    string Tenant,
    string PlanJson,
    DateTimeOffset CreatedUtc,
    DateTimeOffset ExpiresUtc,
    string ConfirmBy = "chat");

/// <summary>Outcome of <see cref="PlanStore.TryConsume"/>: the plan, or a precise rejection reason for the agent.</summary>
public sealed record PlanConsumeResult(StoredPlan? Plan, string? Rejection);

/// <summary>
/// In-memory store of preview plans: single-use, expires after 10 minutes, at most 20 entries (docs/requirements.md section 3).
/// Only the preview tools create plans; apply tools only consume them by id, so an agent can never inject an action list.
/// Lost when the server restarts.
/// </summary>
public sealed class PlanStore
{
    public const int MaxEntries = 20;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private sealed class Entry
    {
        public required StoredPlan Plan { get; set; }

        public bool Used { get; set; }
    }

    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly List<Entry> _entries = new();

    public PlanStore(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    /// <param name="operation">"uninstall" or "install".</param>
    /// <param name="confirmBy">"form" (the server asks yes/no when the plan is applied) or "chat" (the agent asked the user).</param>
    public StoredPlan Create(string operation, string container, string tenant, string planJson, string confirmBy = "chat")
    {
        var now = _time.GetUtcNow();
        var plan = new StoredPlan(Guid.NewGuid().ToString("N"), operation, container, tenant, planJson, now, now + Lifetime, confirmBy);

        lock (_gate)
        {
            _entries.RemoveAll(e => e.Plan.ExpiresUtc <= now);
            while (_entries.Count >= MaxEntries)
            {
                // Prefer dropping an already used plan, else the oldest.
                var victim = _entries.FirstOrDefault(e => e.Used) ?? _entries[0];
                _entries.Remove(victim);
            }

            _entries.Add(new Entry { Plan = plan });
        }

        return plan;
    }

    /// <summary>Atomically marks the plan used and returns it, or says why it cannot be applied.</summary>
    public PlanConsumeResult TryConsume(string planId, string operation)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            var entry = _entries.FirstOrDefault(e => string.Equals(e.Plan.PlanId, planId, StringComparison.Ordinal));
            if (entry is null)
            {
                return new PlanConsumeResult(null, "unknown planId (plans are lost when the server restarts): run the preview again");
            }

            if (!string.Equals(entry.Plan.Operation, operation, StringComparison.Ordinal))
            {
                return new PlanConsumeResult(null, $"planId belongs to a {entry.Plan.Operation} preview, not to {operation}: use the matching apply tool");
            }

            if (entry.Plan.ExpiresUtc <= now)
            {
                _entries.Remove(entry);
                return new PlanConsumeResult(null, "planId expired (plans are valid for 10 minutes): run the preview again");
            }

            if (entry.Used)
            {
                return new PlanConsumeResult(null, "planId was already used (plans are single-use): run the preview again");
            }

            entry.Used = true;
            return new PlanConsumeResult(entry.Plan, null);
        }
    }

    /// <summary>
    /// Makes a consumed plan usable again. Only for the case where nothing was applied (the job could not start, the user
    /// declined the confirmation): the plan was never used, so single-use semantics still hold.
    /// </summary>
    public void Release(string planId)
    {
        lock (_gate)
        {
            var entry = _entries.FirstOrDefault(e => string.Equals(e.Plan.PlanId, planId, StringComparison.Ordinal));
            if (entry is not null)
            {
                entry.Used = false;
            }
        }
    }

    /// <summary>
    /// Switches an unused plan to chat confirmation (the promised form could not be shown). Returns false if the plan is unknown.
    /// </summary>
    public bool SwitchToChat(string planId)
    {
        lock (_gate)
        {
            var entry = _entries.FirstOrDefault(e => string.Equals(e.Plan.PlanId, planId, StringComparison.Ordinal));
            if (entry is null)
            {
                return false;
            }

            entry.Plan = entry.Plan with { ConfirmBy = "chat" };
            entry.Used = false;
            return true;
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }
}
