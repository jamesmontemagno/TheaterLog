namespace TheaterLog;

public sealed class MovieCacheMaintenance(IStore store, TimeProvider clock)
{
    // Bounded sweep of the cache partition only; checkpointing makes each invocation
    // resume where the previous one stopped without scanning identities or diaries.
    public async Task Cleanup()
    {
        for (var batch = 0; batch < 10; batch++)
        {
            var checkpoint = await store.Get("maintenance", "movieCache");
            var after = checkpoint?.As<CacheSweep>().After;
            var rows = await store.Query("movies", after is null ? "" : after + "!", "~", 100);
            var expired = rows.Where(row => row.As<CacheValue>().ExpiresAt <= clock.GetUtcNow()).Select(Write.Delete).ToArray();
            if (expired.Length > 0)
                try { await store.Commit("movies", expired); }
                catch (ApiException e) when (e.Status == 409) { }
            var next = rows.Count == 100 ? rows[^1].Key : null;
            try { await store.Commit("maintenance", [Write.Put("movieCache", new CacheSweep(next), checkpoint?.ETag)]); }
            catch (ApiException e) when (e.Status == 409) { return; }
            if (next is null) return;
        }
    }

    private sealed record CacheSweep(string? After);
}
