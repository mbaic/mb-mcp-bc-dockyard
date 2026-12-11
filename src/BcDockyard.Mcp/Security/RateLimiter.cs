namespace BcDockyard.Mcp.Security;

/// <summary>
/// Sliding-window limit on tool calls for the whole server instance (docs/requirements.md section 5.5): at most
/// <c>limit</c> calls in any 60 seconds. Excess calls get an <c>isError</c> "rate limit" result.
/// </summary>
public sealed class RateLimiter
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly int _limit;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Queue<DateTimeOffset> _calls = new();

    public RateLimiter(int limitPerMinute, TimeProvider? time = null)
    {
        _limit = limitPerMinute;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Counts the call. When false, <paramref name="retryAfterSeconds"/> says when to try again.</summary>
    public bool TryAcquire(out int retryAfterSeconds)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            while (_calls.Count > 0 && now - _calls.Peek() >= Window)
            {
                _calls.Dequeue();
            }

            if (_calls.Count >= _limit)
            {
                retryAfterSeconds = (int)Math.Ceiling((Window - (now - _calls.Peek())).TotalSeconds);
                if (retryAfterSeconds < 1)
                {
                    retryAfterSeconds = 1;
                }

                return false;
            }

            _calls.Enqueue(now);
            retryAfterSeconds = 0;
            return true;
        }
    }
}
