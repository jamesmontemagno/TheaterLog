using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Runtime.ExceptionServices;

namespace TheaterLog.Client;

public sealed partial class ClientSession
{
    public const int MaxQueryLength = 120;
    private const int FeedPageSize = 15;
    private const int HydrationBatch = 8;
    private const int HydrationReserve = 10;
    private readonly ConcurrentDictionary<int, Task<Movie?>> movieRequests = new();

    /// <summary>Searches TMDB through the backend, caching results and remembering them for offline matching.</summary>
    public async Task<MoviePage> SearchAsync(string query, int page = 1, CancellationToken cancellation = default)
    {
        var identityId = RequireActive();
        var text = query.Trim();
        if (text.Length == 0) throw new ArgumentException("Enter a movie title.");
        if (text.Length > MaxQueryLength) throw new ArgumentException("Search for 120 characters or fewer.");
        var epoch = Interlocked.Read(ref generation);
        var result = await api.GetAsync($"movies/search?q={Uri.EscapeDataString(text)}&page={page.ToString(CultureInfo.InvariantCulture)}",
            ClientJson.Default.MoviePage, cancellation);
        Guard(epoch);
        await store.RememberResultsAsync(identityId, result.Items);
        await PublishAsync();
        return result;
    }

    /// <summary>Offline title matching across every movie this device has cached.</summary>
    public Task<IReadOnlyList<Movie>> CachedSearchAsync(string query, int limit = 20) =>
        scopeIdentityId is { } id ? store.SearchCachedAsync(id, query, limit) : Task.FromResult<IReadOnlyList<Movie>>([]);

    /// <summary>Upcoming releases; in demo mode this is the sample catalog.</summary>
    public async Task<MoviePage> UpcomingAsync(int page = 1, CancellationToken cancellation = default)
    {
        var identityId = RequireActive();
        var epoch = Interlocked.Read(ref generation);
        var result = await api.GetAsync($"movies/upcoming?page={page.ToString(CultureInfo.InvariantCulture)}",
            ClientJson.Default.MoviePage, cancellation);
        Guard(epoch);
        await store.CacheMoviesAsync(identityId, result.Items);
        await PublishAsync();
        return result;
    }

    /// <summary>
    /// Full movie details. Fresh cached details are returned without a request; concurrent callers share one request;
    /// a network failure falls back to whatever is cached. Returns null when the movie no longer exists.
    /// </summary>
    public async Task<Movie?> MovieAsync(int movieId, CancellationToken cancellation = default)
    {
        var identityId = RequireScope();
        var cached = await store.MovieAsync(identityId, movieId);
        if (cached is { Movie: { } fresh } && cached.IsFresh(clock.GetUtcNow()) && fresh.HasDetails()) return fresh;
        if (cached is { Unavailable: true } && cached.IsFresh(clock.GetUtcNow())) return cached.Movie;
        if (status != AccountStatus.Active) return cached?.Movie;
        var request = SharedMovieRequest(identityId, movieId);
        try
        {
            return await request.WaitAsync(cancellation);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellation.IsCancellationRequested)
        {
            if (error is ApiException { Status: HttpStatusCode.Unauthorized }) await RevokeAndPublishAsync();
            if (cached?.Movie is { } fallback) return fallback;
            throw;
        }
    }

    /// <summary>Concurrent callers for one movie share a single request; it is unpublished before it completes.</summary>
    private Task<Movie?> SharedMovieRequest(string identityId, int movieId)
    {
        while (true)
        {
            if (movieRequests.TryGetValue(movieId, out var existing)) return existing;
            var source = new TaskCompletionSource<Movie?>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!movieRequests.TryAdd(movieId, source.Task)) continue;
            _ = CompleteMovieRequestAsync(source, identityId, movieId);
            return source.Task;
        }
    }

    private async Task CompleteMovieRequestAsync(TaskCompletionSource<Movie?> source, string identityId, int movieId)
    {
        Movie? result = null;
        Exception? failure = null;
        try { result = await FetchMovieAsync(identityId, movieId); }
        catch (Exception error) { failure = error; }
        movieRequests.TryRemove(KeyValuePair.Create(movieId, source.Task));
        if (failure is null) source.SetResult(result);
        else source.SetException(failure);
    }

    private async Task<Movie?> FetchMovieAsync(string identityId, int movieId)
    {
        var epoch = Interlocked.Read(ref generation);
        try
        {
            var movie = await api.GetAsync("movies/" + movieId.ToString(CultureInfo.InvariantCulture), ClientJson.Default.Movie);
            Guard(epoch);
            await store.CacheMoviesAsync(identityId, [movie]);
            await PublishAsync();
            return movie;
        }
        catch (ApiException error) when (error.Status == HttpStatusCode.NotFound)
        {
            Guard(epoch);
            await store.MarkUnavailableAsync(identityId, movieId);
            await PublishAsync();
            return null;
        }
    }

    /// <summary>Circle statistics for a movie, or null when there is no circle (or membership was just lost).</summary>
    public Task<MovieStats?> StatsAsync(int movieId, CancellationToken cancellation = default) =>
        CircleReadAsync(group => $"groups/{Uri.EscapeDataString(group.Id)}/movies/{movieId.ToString(CultureInfo.InvariantCulture)}/stats",
            ClientJson.Default.MovieStats, cancellation);

    /// <summary>
    /// One page of Circle Matches: movies other members rated 4+ stars that this identity hasn't logged on the server.
    /// Null when there is no circle (or membership was just lost). Callers also hide local, unsynced logs with
    /// <see cref="CircleMatchPresentation.Unlogged"/>.
    /// </summary>
    public Task<Page<CircleMatch>?> CircleMatchesAsync(string? cursor = null, CancellationToken cancellation = default) =>
        CircleReadAsync(group =>
        {
            var path = $"groups/{Uri.EscapeDataString(group.Id)}/matches?membershipId={Uri.EscapeDataString(group.MembershipId)}" +
                $"&limit={CircleMatchPageSize.ToString(CultureInfo.InvariantCulture)}";
            return cursor is null ? path : path + "&cursor=" + Uri.EscapeDataString(cursor);
        }, ClientJson.Default.CircleMatchPage, cancellation);

    private const int CircleMatchPageSize = 30;

    /// <summary>
    /// The active circle's year in review, computed by the server from every visit live members share with it. Null when
    /// there is no circle (or membership was just lost). <paramref name="offsetMinutes"/> sets where the year starts.
    /// </summary>
    public Task<Wrapped?> CircleWrappedAsync(int year, int offsetMinutes, CancellationToken cancellation = default) =>
        CircleReadAsync(group => $"groups/{Uri.EscapeDataString(group.Id)}/wrapped?membershipId={Uri.EscapeDataString(group.MembershipId)}" +
            $"&year={year.ToString(CultureInfo.InvariantCulture)}&offsetMinutes={offsetMinutes.ToString(CultureInfo.InvariantCulture)}",
            ClientJson.Default.Wrapped, cancellation);

    private async Task<T?> CircleReadAsync<T>(Func<Group, string> path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type,
        CancellationToken cancellation) where T : class
    {
        string identityId;
        Group? group;
        var expected = State;
        var epoch = Interlocked.Read(ref generation);
        await operation.WaitAsync(cancellation);
        try
        {
            Guard(epoch);
            GuardSelection(expected);
            identityId = RequireActive();
            group = (await store.ScopeAsync(identityId)).Group;
            if (expected.IdentityId != identityId || DiaryMath.SharingSignature(expected.Group) != DiaryMath.SharingSignature(group))
                throw new OperationCanceledException("Your circle changed.");
        }
        finally { operation.Release(); }
        if (group is null) return null;
        var signature = DiaryMath.SharingSignature(group);
        T? result = null;
        Exception? failure = null;
        try
        {
            result = await api.GetAsync(path(group), type, cancellation);
        }
        catch (Exception error) { failure = error; }

        // The network must not block identity/circle changes. Apply both data and authorization failures only
        // after checking the committed membership again, serialized with those changes.
        await operation.WaitAsync(cancellation);
        try
        {
            Guard(epoch);
            GuardSelection(expected);
            if (scopeIdentityId != identityId || status != AccountStatus.Active ||
                DiaryMath.SharingSignature((await store.ScopeAsync(identityId)).Group) != signature)
                throw new OperationCanceledException("Your circle changed.");
            if (failure is ApiException { Status: HttpStatusCode.Forbidden or HttpStatusCode.Conflict })
            {
                await RefreshDirectoryAsync(identityId, epoch, cancellation);
                return null;
            }
            if (failure is ApiException { Status: HttpStatusCode.Unauthorized })
                await RevokeAndPublishAsync();
            if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
            if (result is MovieStats stats) TagItems(stats.Reviews, expected);
            return result;
        }
        finally { operation.Release(); }
    }

    public async Task ToggleWishlistAsync(Movie movie)
    {
        var identityId = RequireScope();
        await store.SetWishlistAsync(identityId, movie, !State.Wishlist.Contains(movie.Id));
        await PublishAsync();
    }

    public async Task ToggleFavoriteAsync(Movie movie)
    {
        if (movie.Id <= 0) throw new ArgumentOutOfRangeException(nameof(movie));
        var identityId = RequireScope();
        await store.SetFavoriteAsync(identityId, movie.Id, !State.Favorites.Contains(movie.Id), movie);
        await PublishAsync();
    }

    // Serialize cursor reads through cache commits without making a new circle wait for the previous one.
    private sealed class FeedPaging
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public long Visit;
        public long? ReadingVisit;
    }

    private volatile FeedPaging feedPaging = new();

    /// <summary>Switching to a circle refreshes it unless its Watched feed loaded within this interval.</summary>
    public static readonly TimeSpan CircleRefreshInterval = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, DateTimeOffset> feedRefreshedAt = new(StringComparer.Ordinal);

    // Keyed like the saved feed: a roster or name change clears that cache, so it also forgets the refresh.
    private static string RefreshKey(string identityId, Group group) => $"{identityId}/{DiaryMath.SharingSignature(group)}";

    /// <summary>True unless this circle's first Watched page loaded on this device within <see cref="CircleRefreshInterval"/>.</summary>
    public bool NeedsCircleRefresh(Group group) => State.IdentityId is not { } id ||
        !feedRefreshedAt.TryGetValue(RefreshKey(id, group), out var at) || clock.GetUtcNow() - at >= CircleRefreshInterval;

    /// <summary>
    /// Refreshes the active circle's Watched feed and Wishlist unless they were refreshed recently, for example right after
    /// switching circles. <see cref="SyncStatus.RefreshingCircle"/> names the circle while it runs; failures are reported
    /// through <see cref="SyncStatus.FeedError"/> and the wishlist status rather than thrown. Returns true when it ran.
    /// </summary>
    public async Task<bool> RefreshCircleIfStaleAsync(CancellationToken cancellation = default)
    {
        var expected = State;
        if (expected.Status != AccountStatus.Active || !expected.Sync.IsOnline || expected.Group is not { } group ||
            expected.FeedLoaded && !NeedsCircleRefresh(group)) return false;
        sync = sync with { RefreshingCircle = group.MembershipId };
        await PublishSafelyAsync();
        try
        {
            try { await RefreshFeedAsync(cancellation); }
            catch (Exception error) when (error is not OperationCanceledException && SameSelection(expected))
            {
                sync = sync with { FeedError = Describe(error) };
            }
            if (SameSelection(expected))
            {
                try { await RefreshWishlistAsync(cancellation: cancellation); }
                catch (Exception error) when (error is not OperationCanceledException) { /* Shown as the wishlist status. */ }
            }
        }
        catch (Exception) { /* Best effort: a changed circle or account refreshes itself, and a revoked credential is already published. */ }
        finally
        {
            if (sync.RefreshingCircle == group.MembershipId) sync = sync with { RefreshingCircle = null };
            await PublishSafelyAsync();
        }
        return true;
    }

    public void EndFeedBrowsing() => Interlocked.Increment(ref feedPaging.Visit);

    public async Task RefreshFeedAsync(CancellationToken cancellation = default)
    {
        var identityId = RequireActive();
        var expected = State;
        if (expected.Group is not { } group) return;
        var epoch = Interlocked.Read(ref generation);
        try
        {
            await RefreshFeedCoreAsync(identityId, group, epoch, expected.CircleRevision, cancellation);
            if (!SameSelection(expected)) return;
            sync = sync with { FeedError = null };
        }
        catch (Exception) when (!SameSelection(expected)) { throw new OperationCanceledException("Circle changed."); }
        catch (ApiException error) when (error.Status == HttpStatusCode.Unauthorized)
        {
            await RevokeAndPublishAsync();
            throw;
        }
        await PublishAsync();
    }

    public async Task LoadMoreFeedAsync(CancellationToken cancellation = default)
    {
        var identityId = RequireActive();
        var expected = State;
        if (expected.Group is not { } group || !expected.FeedHasMore) return;
        var paging = feedPaging;
        var visit = Interlocked.Read(ref paging.Visit);
        var epoch = Interlocked.Read(ref generation);
        await paging.Gate.WaitAsync(cancellation);
        try
        {
            var scope = await store.ScopeAsync(identityId);
            GuardSelection(expected);
            if (scope.FeedCursor is not { } cursor) return;
            var signature = DiaryMath.SharingSignature(group);
            var page = await FeedPageAsync(identityId, group, cursor, epoch, expected.CircleRevision, cancellation);
            if (page is null || DiaryMath.SharingSignature(State.Group) != signature) return;
            await store.StoreFeedAsync(identityId, signature, page.Items, page.NextCursor, append: true, expected.CircleRevision);
            paging.ReadingVisit = visit;
            if (SameSelection(expected)) sync = sync with { FeedError = null };
        }
        finally { paging.Gate.Release(); }
        await PublishAsync();
    }

    private async Task<bool> RefreshFeedCoreAsync(string identityId, Group group, long epoch, long revision,
        CancellationToken cancellation, bool automatic = false)
    {
        var paging = feedPaging;
        if (!await paging.Gate.WaitAsync(automatic ? 0 : Timeout.Infinite, cancellation)) return false;
        try
        {
            if (automatic && paging.ReadingVisit == Interlocked.Read(ref paging.Visit)) return false;
            Guard(epoch);
            if (State.CircleRevision != revision) throw new OperationCanceledException("Circle changed.");
            var signature = DiaryMath.SharingSignature(group);
            var page = await FeedPageAsync(identityId, group, null, epoch, revision, cancellation);
            if (page is null) return false;
            var current = await store.ScopeAsync(identityId);
            if (DiaryMath.SharingSignature(current.Group) != signature) return false;
            await store.StoreFeedAsync(identityId, signature, page.Items, page.NextCursor, append: false, revision);
            feedRefreshedAt[RefreshKey(identityId, group)] = clock.GetUtcNow();
            paging.ReadingVisit = null;
            return true;
        }
        finally { paging.Gate.Release(); }
    }

    private async Task<Page<FeedItem>?> FeedPageAsync(string identityId, Group group, string? cursor, long epoch, long revision,
        CancellationToken cancellation)
    {
        var path = $"groups/{Uri.EscapeDataString(group.Id)}/feed?limit={FeedPageSize.ToString(CultureInfo.InvariantCulture)}";
        if (cursor is not null) path += "&cursor=" + Uri.EscapeDataString(cursor);
        try
        {
            var page = await api.GetAsync(path, ClientJson.Default.FeedPage, cancellation);
            Guard(epoch);
            if (Stale()) throw new OperationCanceledException();
            return page;
        }
        catch (Exception) when (Stale()) { throw new OperationCanceledException("Circle changed."); }
        catch (ApiException error) when (error.Status == HttpStatusCode.Forbidden)
        {
            Guard(epoch);
            await RefreshDirectoryAsync(identityId, epoch, cancellation);
            if (State.CircleRevision == revision) throw;
            return null;
        }

        bool Stale() => Interlocked.Read(ref generation) != epoch || State.CircleRevision != revision;
    }

    /// <summary>
    /// Fetches missing or stale metadata for movies referenced by the diary, wishlist and outbox. It leaves headroom in the
    /// request budget for interactive use and stops at the first rate limit or connectivity failure.
    /// </summary>
    public async Task HydrateAsync(CancellationToken cancellation = default)
    {
        var identityId = RequireActive();
        var epoch = Interlocked.Read(ref generation);
        var batch = new List<Movie>();
        foreach (var movieId in await store.MoviesNeedingMetadataAsync(identityId))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                batch.Add(await api.GetAsync("movies/" + movieId.ToString(CultureInfo.InvariantCulture),
                    ClientJson.Default.Movie, cancellation, HydrationReserve));
            }
            catch (ApiException error) when (error.Status == HttpStatusCode.NotFound)
            {
                Guard(epoch);
                await store.MarkUnavailableAsync(identityId, movieId);
                continue;
            }
            catch (Exception error) when (!cancellation.IsCancellationRequested &&
                (error is ApiException { Status: HttpStatusCode.TooManyRequests } || ApiClient.IsTransient(error)))
            {
                break;
            }
            if (batch.Count >= HydrationBatch)
            {
                Guard(epoch);
                await store.CacheMoviesAsync(identityId, batch);
                batch.Clear();
                await PublishAsync();
            }
        }
        Guard(epoch);
        if (batch.Count > 0) await store.CacheMoviesAsync(identityId, batch);
        await PublishAsync();
    }

    private async Task HydrateSafelyAsync(CancellationToken cancellation)
    {
        try { await HydrateAsync(cancellation); }
        catch (Exception error) when (error is not OperationCanceledException || !cancellation.IsCancellationRequested)
        {
            if (error is ApiException { Status: HttpStatusCode.Unauthorized }) await RevokeAndPublishAsync();
        }
    }

    private async Task RevokeAndPublishAsync()
    {
        await RevokeAsync();
        await PublishSafelyAsync();
    }
}
