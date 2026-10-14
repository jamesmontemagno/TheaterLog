namespace TheaterLog.Client;

/// <summary>
/// Client-side pacing for the backend's shared per-identity "movies" bucket (feed, statistics, search,
/// upcoming and movie details share 60 requests per minute). A server 429 blocks the bucket for Retry-After.
/// </summary>
public sealed class RequestBudget(int limit, TimeSpan window, TimeProvider? clock = null)
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly Queue<DateTimeOffset> issued = new();
    private readonly Lock gate = new();
    private DateTimeOffset blockedUntil;

    public int Limit { get; } = limit;

    public int Available
    {
        get
        {
            lock (gate)
            {
                var now = clock.GetUtcNow();
                if (now < blockedUntil) return 0;
                Trim(now);
                return Math.Max(0, Limit - issued.Count);
            }
        }
    }

    /// <summary>Takes one request slot unless fewer than <paramref name="reserve"/> slots would remain.</summary>
    public bool TryAcquire(int reserve, out TimeSpan wait)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (now < blockedUntil)
            {
                wait = blockedUntil - now;
                return false;
            }
            Trim(now);
            if (issued.Count + reserve >= Limit)
            {
                wait = issued.Count == 0 ? window : issued.Peek() + window - now;
                return false;
            }
            issued.Enqueue(now);
            wait = TimeSpan.Zero;
            return true;
        }
    }

    public void BlockFor(TimeSpan duration)
    {
        lock (gate)
        {
            var until = clock.GetUtcNow() + (duration <= TimeSpan.Zero ? window : duration);
            if (until > blockedUntil) blockedUntil = until;
        }
    }

    private void Trim(DateTimeOffset now)
    {
        while (issued.Count > 0 && issued.Peek() + window <= now) issued.Dequeue();
    }
}
