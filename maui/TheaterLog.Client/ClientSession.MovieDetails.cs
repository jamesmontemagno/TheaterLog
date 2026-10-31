using System.Collections.Concurrent;
using System.Globalization;
using System.Net;

namespace TheaterLog.Client;

public sealed partial class ClientSession
{
    private readonly ConcurrentDictionary<(string Identity, long Epoch, int Movie), Task<CachedMovieDetails>> detailsRequests = new();

    public async Task<CachedMovieDetails?> CachedDetailsAsync(int movieId)
    {
        var epoch = Interlocked.Read(ref generation);
        var identityId = RequireScope();
        var cached = await store.MovieDetailsAsync(identityId, movieId);
        Guard(epoch);
        if (scopeIdentityId != identityId) throw new OperationCanceledException("Your identity changed.");
        return cached;
    }

    /// <summary>Called only by an explicit expansion or retry, never by basic movie lookup or hydration.</summary>
    public async Task<CachedMovieDetails> ExtendedDetailsAsync(int movieId, CancellationToken cancellation = default)
    {
        if (movieId <= 0) throw new ArgumentOutOfRangeException(nameof(movieId));
        var identityId = RequireScope();
        var epoch = Interlocked.Read(ref generation);
        var cached = await store.MovieDetailsAsync(identityId, movieId);
        Guard(epoch);
        if (scopeIdentityId != identityId) throw new OperationCanceledException("Your identity changed.");
        if (cached?.IsFresh(clock.GetUtcNow()) == true) return cached;
        if (status != AccountStatus.Active)
            throw new InvalidOperationException("Recover your identity to load movie details. Saved details remain available.");
        var key = (identityId, epoch, movieId);
        Task<CachedMovieDetails> request;
        while (!detailsRequests.TryGetValue(key, out request!))
        {
            var source = new TaskCompletionSource<CachedMovieDetails>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!detailsRequests.TryAdd(key, source.Task)) continue;
            _ = CompleteDetailsAsync(source, key);
            request = source.Task;
            break;
        }
        return await request.WaitAsync(cancellation);
    }

    private async Task CompleteDetailsAsync(TaskCompletionSource<CachedMovieDetails> source,
        (string Identity, long Epoch, int Movie) key)
    {
        CachedMovieDetails? result = null;
        Exception? failure = null;
        try
        {
            MovieDetails? details;
            try
            {
                details = await api.GetAsync($"movies/{key.Movie.ToString(CultureInfo.InvariantCulture)}/details",
                    ClientJson.Default.MovieDetails, lifetime.Token);
            }
            catch (ApiException error) when (error.Status == HttpStatusCode.NotFound) { details = null; }
            await operation.WaitAsync(lifetime.Token);
            try
            {
                Guard(key.Epoch);
                if (scopeIdentityId != key.Identity) throw new OperationCanceledException("Your identity changed.");
                await store.CacheMovieDetailsAsync(key.Identity, key.Movie, details);
                result = await store.MovieDetailsAsync(key.Identity, key.Movie)
                    ?? throw new StorageException("Movie details could not be saved. Try again.");
            }
            finally { operation.Release(); }
        }
        catch (Exception error)
        {
            failure = error;
            if (error is ApiException { Status: HttpStatusCode.Unauthorized })
            {
                try
                {
                    await operation.WaitAsync();
                    try
                    {
                        if (Interlocked.Read(ref generation) == key.Epoch && scopeIdentityId == key.Identity)
                            await RevokeAndPublishAsync();
                    }
                    finally { operation.Release(); }
                }
                catch (Exception revocationError) { failure = revocationError; }
            }
        }
        detailsRequests.TryRemove(KeyValuePair.Create(key, source.Task));
        if (failure is null) source.SetResult(result!);
        else source.SetException(failure);
    }
}
