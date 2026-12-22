using System.Net;

namespace TheaterLog.Client;

public sealed partial class ClientSession
{
    private bool wishlistLoading;
    private string? wishlistError;
    public bool WishlistLoading => wishlistLoading;
    public string? WishlistError => wishlistError;

    public async Task ShareWishlistAsync(Movie movie, bool shared, long? expectedRevision = null)
    {
        var id = RequireActive();
        var selection = State;
        var group = selection.Group ?? throw new InvalidOperationException("Choose a circle first.");
        if (movie.Id <= 0) throw new ArgumentException("Choose a valid movie.");
        await store.CacheMoviesAsync(id, [movie]);
        await store.ChangeSharedWishlistAsync(id, group, data =>
        {
            if (data.Pending.Any(p => p.MovieId == movie.Id && p.Conflict))
                throw new InvalidOperationException("This share changed elsewhere. Retry the failed action first.");
            data.Pending.Add(new WishlistIntent(movie.Id, shared, Guid.NewGuid().ToString()));
            return data;
        }, requireCurrentRoster: true, revision: expectedRevision ?? selection.CircleRevision);
        await PublishAsync();
        RequestSync();
    }

    /// <summary>Each of the user's circles with this movie's desired share state and status, in directory order.</summary>
    public async Task<IReadOnlyList<CircleWishlistChoice>> WishlistCirclesAsync(int movieId)
    {
        var id = RequireActive();
        var current = State;
        var choices = new List<CircleWishlistChoice>();
        foreach (var group in current.Groups)
        {
            var data = await store.SharedWishlistAsync(id, group);
            var failed = data.Pending.FirstOrDefault(p => p.MovieId == movieId && p.Error is not null);
            choices.Add(new(group, current.CircleLabel(group), data.Desired(movieId),
                data.KnownDesired(movieId) is null ? "Sharing not checked" : data.Status(movieId),
                data.Pending.Any(p => p.MovieId == movieId && p.Conflict), failed?.Error));
        }
        return choices;
    }

    /// <summary>
    /// Shares <paramref name="movie"/> with exactly the <paramref name="circles"/> picked (as displayed) and removes it from
    /// the user's other circles. Unknown circles also get explicit intents; all are committed together.
    /// </summary>
    public async Task ShareWishlistAsync(Movie movie, IReadOnlyCollection<Group> circles, IReadOnlyList<Group>? displayedCircles = null)
    {
        var id = RequireActive();
        if (movie.Id <= 0) throw new ArgumentException("Choose a valid movie.");
        var current = State;
        var displayed = displayedCircles ?? current.Groups;
        if (circles.Any(c => !displayed.Any(g => DiaryMath.SharingSignature(g) == DiaryMath.SharingSignature(c))))
            throw new InvalidOperationException("Your circles changed. Choose again.");
        if (!await store.SetSharedWishlistSelectionAsync(id, movie, displayed, circles.Select(c => c.Id).ToHashSet(StringComparer.Ordinal),
            current.CircleLabel)) return;
        await PublishAsync();
        RequestSync();
    }

    public Task RetryWishlistAsync(int movieId) => RetryWishlistAsync(movieId, null);

    /// <summary>Retries this movie's failed wishlist action in the specified circle, or the active circle if omitted.</summary>
    public async Task RetryWishlistAsync(int movieId, Group? circle)
    {
        var selection = State;
        var id = RequireActive();
        var group = circle ?? selection.Group ?? throw new InvalidOperationException("Choose a circle first.");
        await operation.WaitAsync();
        try
        {
            var retry = false;
            var epoch = Interlocked.Read(ref generation);
            await store.ChangeSharedWishlistAsync(id, group, data =>
            {
                // A definitive version conflict requires an explicit new intent. Lost responses keep the exact payload.
                data.Pending.ReplaceAll(p =>
                {
                    if (p.MovieId != movieId || p.Error is null) return p;
                    retry = true;
                    return p.Conflict
                        ? p with { MutationId = Guid.NewGuid().ToString(), Prepared = null, Conflict = false, Error = null }
                        : p with { Error = null };
                });
                return data;
            }, requireCurrentRoster: true, revision: circle is null ? selection.CircleRevision : null);
            if (!retry) return;
            await DrainWishlistAsync(id, group, epoch, CancellationToken.None, movieId);
            var current = State;
            if (current.Group is { } active && active.Id == group.Id && active.MembershipId == group.MembershipId)
                await RefreshWishlistCoreAsync(id, active, epoch, current.CircleRevision, false, CancellationToken.None);
        }
        catch (ApiException error) when (error.Status == HttpStatusCode.Unauthorized)
        {
            await RevokeAsync();
            throw;
        }
        finally { operation.Release(); await PublishSafelyAsync(); }
    }

    public async Task RefreshWishlistAsync(bool more = false, CancellationToken cancellation = default)
    {
        var selection = State;
        await operation.WaitAsync(cancellation);
        try
        {
            GuardSelection(selection);
            wishlistLoading = true;
            wishlistError = null;
            await PublishSafelyAsync();
            var id = RequireActive();
            var epoch = Interlocked.Read(ref generation);
            await RefreshDirectoryAsync(id, epoch, cancellation);
            if (SameSelection(selection) && selection.Group is { } group)
                await RefreshWishlistCoreAsync(id, group, epoch, selection.CircleRevision, more, cancellation);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            GuardSelection(selection);
            wishlistError = Describe(error);
            if (error is HttpRequestException) sync = sync with { IsOnline = false };
            if (error is ApiException { Status: HttpStatusCode.Unauthorized }) await RevokeAsync();
            throw;
        }
        finally { wishlistLoading = false; operation.Release(); await PublishSafelyAsync(); }
    }

    /// <summary>Refreshes this movie's share state for the active circle, or for every circle when <paramref name="allCircles"/> is set.</summary>
    public async Task LoadWishlistStateAsync(int movieId, CancellationToken cancellation = default, bool allCircles = false)
    {
        var selection = State;
        await operation.WaitAsync(cancellation);
        try
        {
            var id = RequireActive();
            var epoch = Interlocked.Read(ref generation);
            GuardSelection(selection);
            await RefreshDirectoryAsync(id, epoch, cancellation);
            if (!SameSelection(selection)) return;
            var groups = allCircles ? State.Groups : selection.Group is { } active ? [active] : [];
            foreach (var group in groups)
            {
                var own = await api.GetAsync(WishlistPath(group, movieId), ClientJson.Default.WishlistState, cancellation);
                Guard(epoch);
                ValidateWishlistState(own, group, movieId);
                await store.ChangeSharedWishlistAsync(id, group, data => { data.Own[movieId] = own; return data; },
                    requireCurrentRoster: true, revision: allCircles ? null : selection.CircleRevision);
            }
        }
        catch (ApiException error) when (error.Status == HttpStatusCode.Unauthorized)
        {
            await RevokeAsync();
            throw;
        }
        catch (ApiException error) when (error.Status is HttpStatusCode.Forbidden or HttpStatusCode.Conflict)
        {
            GuardSelection(selection);
            await RefreshDirectoryAsync(RequireActive(), Interlocked.Read(ref generation), cancellation);
            throw;
        }
        finally { operation.Release(); await PublishSafelyAsync(); }
    }

    private async Task DrainWishlistAsync(string id, Group group, long epoch, CancellationToken cancellation, int? onlyMovieId = null)
    {
        var blocked = new HashSet<int>();
        foreach (var intent in (await store.SharedWishlistAsync(id, group)).Pending)
        {
            if (onlyMovieId is not null && intent.MovieId != onlyMovieId) continue;
            if (blocked.Contains(intent.MovieId)) continue;
            if (intent.Conflict) { blocked.Add(intent.MovieId); continue; }
            var current = intent;
            try
            {
                var data = await store.SharedWishlistAsync(id, group);
                if (current.Prepared is null)
                {
                    if (!data.Own.TryGetValue(current.MovieId, out var own))
                    {
                        own = await api.GetAsync(WishlistPath(group, current.MovieId), ClientJson.Default.WishlistState, cancellation);
                        Guard(epoch);
                        ValidateWishlistState(own, group, current.MovieId);
                    }
                    current = current with { Prepared = new PutWishlist(group.MembershipId, current.Shared, own.Version, current.MutationId) };
                    await store.ChangeSharedWishlistAsync(id, group, value =>
                    {
                        value.Own[current.MovieId] = own;
                        value.Pending.ReplaceAll(p => p.MutationId == current.MutationId ? current : p);
                        return value;
                    });
                }
                var receipt = await api.PutAsync(WishlistPath(group, current.MovieId).Split('?')[0], current.Prepared,
                    ClientJson.Default.PutWishlist, ClientJson.Default.WishlistState, cancellation);
                Guard(epoch);
                ValidateWishlistState(receipt, group, current.MovieId);
                // Replays return the original receipt, which may have been superseded on another device.
                var result = await api.GetAsync(WishlistPath(group, current.MovieId), ClientJson.Default.WishlistState, cancellation);
                Guard(epoch);
                ValidateWishlistState(result, group, current.MovieId);
                if (result.Shared != current.Shared)
                    throw new ApiException(HttpStatusCode.Conflict, "conflict", "Changed on another device. Retry to use the current version.");
                await store.ChangeSharedWishlistAsync(id, group, value =>
                {
                    value.Own[current.MovieId] = result;
                    value.Pending.RemoveAll(p => p.MutationId == current.MutationId);
                    if (!result.Shared)
                        value = value with
                        {
                            Items = value.Items.Select(item => item.Movie.Id != current.MovieId ? item :
                                    item with { Members = item.Members.Where(member => member.IdentityId != id).ToList() })
                                .Where(item => item.Members.Count > 0).ToList()
                        };
                    return value;
                });
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                if (error is ApiException { Status: HttpStatusCode.Unauthorized }) throw;
                var conflict = error is ApiException { Status: HttpStatusCode.Conflict or HttpStatusCode.Forbidden };
                if (conflict)
                {
                    await store.ChangeSharedWishlistAsync(id, group, value =>
                    {
                        value.Own.Remove(current.MovieId);
                        value.Pending.ReplaceAll(p => p.MutationId == current.MutationId
                            ? p with { Error = "Couldn't confirm this action. Reconnect and retry.", Conflict = true } : p);
                        return value;
                    });
                    await RefreshDirectoryAsync(id, epoch, cancellation);
                    if (!State.Groups.Any(g => g.Id == group.Id && g.MembershipId == group.MembershipId)) return;
                    try
                    {
                        var own = await api.GetAsync(WishlistPath(group, current.MovieId), ClientJson.Default.WishlistState, cancellation);
                        Guard(epoch);
                        ValidateWishlistState(own, group, current.MovieId);
                        await store.ChangeSharedWishlistAsync(id, group, value => { value.Own[current.MovieId] = own; return value; });
                    }
                    catch (Exception refreshError) when (refreshError is not OperationCanceledException &&
                        refreshError is not ApiException { Status: HttpStatusCode.Unauthorized })
                    {
                        // The definitive rejection remains failed even if its follow-up read is unavailable.
                        await store.ChangeSharedWishlistAsync(id, group, value => { value.Own.Remove(current.MovieId); return value; });
                    }
                }
                Guard(epoch);
                await store.ChangeSharedWishlistAsync(id, group, value =>
                {
                    value.Pending.ReplaceAll(p => p.MutationId == current.MutationId
                        ? p with { Error = conflict ? "Changed on another device. Retry to use the current version." : Describe(error), Conflict = conflict } : p);
                    return value;
                });
                blocked.Add(current.MovieId);
                if (ApiClient.IsTransient(error)) return;
            }
        }
    }

    private async Task RefreshWishlistCoreAsync(string id, Group group, long epoch, long revision, bool more, CancellationToken cancellation)
    {
        wishlistLoading = true;
        wishlistError = null;
        await PublishSafelyAsync();
        try
        {
            var data = await store.SharedWishlistAsync(id, group);
            if (more && data.Cursor is null) return;
            var path = WishlistPath(group) + "&limit=30";
            if (more) path += "&cursor=" + Uri.EscapeDataString(data.Cursor!);
            var page = await api.GetAsync(path, ClientJson.Default.WishlistPage, cancellation);
            Guard(epoch);
            await store.ChangeSharedWishlistAsync(id, group, value => value with
            {
                Items = (more ? value.Items.Concat(page.Items) : page.Items)
                    .GroupBy(i => i.Movie.Id).OrderBy(g => g.Key)
                    .Select(g => new WishlistItem(g.Last().Movie, g.SelectMany(i => i.Members)
                        .DistinctBy(m => m.IdentityId).ToList())).ToList(),
                Cursor = page.NextCursor, Loaded = true
            }, requireCurrentRoster: true, revision: revision);
            sync = sync with { IsOnline = true };
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (State.CircleRevision != revision) throw new OperationCanceledException("Circle changed.");
            wishlistError = Describe(error);
            if (error is HttpRequestException) sync = sync with { IsOnline = false };
            if (error is ApiException { Status: HttpStatusCode.Unauthorized }) { await RevokeAsync(); throw; }
            if (error is ApiException { Status: HttpStatusCode.Conflict or HttpStatusCode.Forbidden })
                await RefreshDirectoryAsync(id, epoch, cancellation);
        }
        finally { wishlistLoading = false; }
    }

    private static string WishlistPath(Group group, int? movieId = null) =>
        GroupPath(group, "wishlist") + (movieId is null ? "" : "/" + movieId.Value) +
        "?membershipId=" + Uri.EscapeDataString(group.MembershipId);

    private static void ValidateWishlistState(WishlistState value, Group group, int movieId)
    {
        if (value.MembershipId != group.MembershipId || value.MovieId != movieId)
            throw new InvalidOperationException("The server returned a different wishlist membership or movie.");
    }
}

internal static class WishlistListExtensions
{
    public static void ReplaceAll<T>(this List<T> list, Func<T, T> replace)
    {
        for (var i = 0; i < list.Count; i++) list[i] = replace(list[i]);
    }
}
