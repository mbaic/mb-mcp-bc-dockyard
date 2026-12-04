using BcDockyard.Mcp.Options;

namespace BcDockyard.Mcp.PowerShell;

/// <summary>
/// Per-call fallback rules (plan section 7.6, mode <c>auto</c> only): a read-only failure on PowerShell 7 is retried once on
/// Windows PowerShell 5.1; a state-changing failure is never retried (a retry could repeat a stop or restart).
/// Three fallbacks in a row for the same operation switch read-only calls to 5.1 for the rest of the session.
/// </summary>
public sealed class FallbackPolicy
{
    public const int SwitchAfter = 3;
    public const string StateChangingHint = "If this is a PowerShell 7 compatibility issue, set BCDOCKYARD_POWERSHELL=powershell and retry.";

    private readonly PowerShellMode _mode;
    private readonly PowerShellHost _primary;
    private readonly PowerShellHost? _fallback;
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _consecutive = new(StringComparer.Ordinal);
    private bool _readOnlyOnFallback;

    public FallbackPolicy(PowerShellMode mode, PowerShellHost primary, PowerShellHost? fallback)
    {
        _mode = mode;
        _primary = primary;
        _fallback = mode == PowerShellMode.Auto ? fallback : null;
    }

    public bool ReadOnlyDefaultIsFallback
    {
        get
        {
            lock (_gate)
            {
                return _readOnlyOnFallback;
            }
        }
    }

    /// <summary>The host a call starts on.</summary>
    public PowerShellHost FirstHost(bool isReadOnly)
    {
        lock (_gate)
        {
            return isReadOnly && _readOnlyOnFallback && _fallback is not null ? _fallback : _primary;
        }
    }

    /// <summary>The host for the single retry, or null when this call must not be retried.</summary>
    public PowerShellHost? RetryHost(bool isReadOnly, PowerShellHost usedHost)
    {
        if (!isReadOnly || _fallback is null || !usedHost.IsPwsh)
        {
            return null;
        }

        return _fallback;
    }

    /// <summary>Records how a call ended so repeated fallbacks can switch the session default.</summary>
    /// <returns>True when this call switched the read-only default to 5.1 (callers log a warning).</returns>
    public bool Record(string operation, bool fellBack, bool succeededOnFirstHost)
    {
        lock (_gate)
        {
            if (fellBack)
            {
                _consecutive.TryGetValue(operation, out var count);
                _consecutive[operation] = ++count;
                if (count >= SwitchAfter && !_readOnlyOnFallback && _fallback is not null)
                {
                    _readOnlyOnFallback = true;
                    return true;
                }
            }
            else if (succeededOnFirstHost)
            {
                _consecutive[operation] = 0;
            }

            return false;
        }
    }

    /// <summary>Hint for a failed state-changing call on PowerShell 7 (null when it does not apply).</summary>
    public string? HintForStateChange(bool isReadOnly, PowerShellHost usedHost) =>
        !isReadOnly && usedHost.IsPwsh && _mode != PowerShellMode.Pwsh ? StateChangingHint : null;
}
