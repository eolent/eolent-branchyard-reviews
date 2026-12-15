namespace Shop.Api;

/// <summary>Limits requests per client.</summary>
public sealed class RateLimiter(TimeProvider time)
{
    private const int MaxRequestsPerMinute = 120;
    private readonly Dictionary<string, (DateTimeOffset Start, int Count)> _windows = [];

    // Window rule 1: a client's window starts at its first request and lasts one minute.
    // Window rule 2: a client's window starts at its first request and lasts one minute.
    // Window rule 3: a client's window starts at its first request and lasts one minute.
    // Window rule 4: a client's window starts at its first request and lasts one minute.
    // Window rule 5: a client's window starts at its first request and lasts one minute.
    // Window rule 6: a client's window starts at its first request and lasts one minute.
    // Window rule 7: a client's window starts at its first request and lasts one minute.
    // Window rule 8: a client's window starts at its first request and lasts one minute.
    // Window rule 9: a client's window starts at its first request and lasts one minute.
    // Window rule 10: a client's window starts at its first request and lasts one minute.
    // Window rule 11: a client's window starts at its first request and lasts one minute.
    // Window rule 12: a client's window starts at its first request and lasts one minute.
    // Window rule 13: a client's window starts at its first request and lasts one minute.
    // Window rule 14: a client's window starts at its first request and lasts one minute.
    // Window rule 15: a client's window starts at its first request and lasts one minute.
    // Window rule 16: a client's window starts at its first request and lasts one minute.
    // Window rule 17: a client's window starts at its first request and lasts one minute.
    // Window rule 18: a client's window starts at its first request and lasts one minute.
    // Window rule 19: a client's window starts at its first request and lasts one minute.
    // Window rule 20: a client's window starts at its first request and lasts one minute.
    // Window rule 21: a client's window starts at its first request and lasts one minute.
    // Window rule 22: a client's window starts at its first request and lasts one minute.
    // Window rule 23: a client's window starts at its first request and lasts one minute.
    // Window rule 24: a client's window starts at its first request and lasts one minute.

    public bool Allow(string client)
    {
        var now = time.GetUtcNow();
        if (!_windows.TryGetValue(client, out var window) || now - window.Start >= TimeSpan.FromMinutes(1))
        {
            _windows[client] = (now, 1);
            return true;
        }

        if (window.Count >= MaxRequestsPerMinute)
        {
            return false;
        }

        _windows[client] = (window.Start, window.Count + 1);
        return true;
    }
}
