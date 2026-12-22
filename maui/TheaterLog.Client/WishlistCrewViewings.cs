namespace TheaterLog.Client;

/// <summary>Full-movie statistics for visible wishlist cards, never inferred from the paged feed.</summary>
public sealed class WishlistCrewViewings(ClientSession session, bool includeSelf = false, bool sharedWishlist = false)
{
    private readonly Lock gate = new();
    private readonly SemaphoreSlim requests = new(3, 3);
    private readonly Dictionary<int, Entry> entries = [];
    private SessionState current = SessionState.Empty;

    public event EventHandler? Changed;

    /// <summary>Only visible movies can start requests. Returning to the page explicitly refreshes them.</summary>
    public Task UpdateAsync(SessionState state, IEnumerable<int> visibleMovieIds, bool refresh = false)
    {
        List<(int MovieId, Entry Entry)> pending = [];
        lock (gate)
        {
            var scopeChanged = Scope(current) != Scope(state);
            if (scopeChanged || refresh || NeedsRefresh(current, state))
            {
                foreach (var entry in entries.Values) entry.Cancellation?.Cancel();
                var previous = entries.ToList();
                entries.Clear();
                if (!scopeChanged)
                    foreach (var (id, entry) in previous)
                        if (entry.Viewers is { Count: > 0 }) entries[id] = new Entry { Viewers = entry.Viewers };
            }
            current = state;
            var visible = visibleMovieIds.Where(id => Contains(state, id)).ToHashSet();
            foreach (var (id, entry) in entries.ToList())
            {
                if (!Contains(state, id) || Scope(state).Length == 0)
                {
                    entry.Cancellation?.Cancel();
                    entries.Remove(id);
                }
                else if (!visible.Contains(id) && entry.Cancellation is not null)
                {
                    entry.Cancellation.Cancel();
                    entries[id] = new Entry { Viewers = entry.Viewers is { Count: > 0 } ? entry.Viewers : null };
                }
            }
            if (Scope(state).Length == 0 || !state.Sync.IsOnline || state.Sync.IsSyncing) return Task.CompletedTask;
            foreach (var id in visible)
            {
                if (!entries.TryGetValue(id, out var entry)) entries[id] = entry = new Entry();
                if (entry.Attempted) continue;
                entry.Attempted = true;
                entry.Cancellation = new CancellationTokenSource();
                pending.Add((id, entry));
            }
        }
        return Task.WhenAll(pending.Select(item => LoadAsync(item.MovieId, item.Entry, state)));
    }

    public CrewViewingStatus? For(int movieId)
    {
        lock (gate)
        {
            if (Scope(current).Length == 0 || !Contains(current, movieId)) return null;
            entries.TryGetValue(movieId, out var entry);
            var known = entry?.Known == true && current.Sync.IsOnline && !current.Sync.IsSyncing;
            return new CrewViewingStatus(known ? entry!.Viewers : entry?.Viewers is { Count: > 0 } ? entry.Viewers : null,
                known, entry?.Cancellation is not null || current.Sync.IsSyncing, !current.Sync.IsOnline, entry?.Error,
                includeSelf, current.IdentityId);
        }
    }

    private async Task LoadAsync(int movieId, Entry entry, SessionState started)
    {
        var cancellation = entry.Cancellation!;
        IReadOnlyList<Member>? viewers = null;
        string? error = null;
        var acquired = false;
        try
        {
            await requests.WaitAsync(cancellation.Token);
            acquired = true;
            cancellation.Token.ThrowIfCancellationRequested();
            if (Scope(started) != Scope(session.State)) throw new OperationCanceledException("Your circle changed.");
            var stats = await session.StatsAsync(movieId, cancellation.Token);
            if (stats is not null)
            {
                var seen = stats.Seen.Select(m => m.IdentityId).ToHashSet(StringComparer.Ordinal);
                viewers = started.Group!.Members
                    .Where(m => (includeSelf || m.IdentityId != started.IdentityId) && seen.Contains(m.IdentityId))
                    .DistinctBy(m => m.IdentityId, StringComparer.Ordinal).ToList();
            }
        }
        catch (OperationCanceledException failure) when (cancellation.IsCancellationRequested || failure is not TaskCanceledException) { }
        catch (Exception failure) { error = ClientSession.Describe(failure); }
        finally
        {
            if (acquired) requests.Release();
        }
        var changed = false;
        lock (gate)
        {
            if (entries.TryGetValue(movieId, out var active) && ReferenceEquals(active, entry))
            {
                if (!cancellation.IsCancellationRequested && Scope(started) == Scope(session.State) &&
                    !NeedsRefresh(started, session.State) && Contains(session.State, movieId))
                {
                    if (viewers is not null)
                    {
                        entry.Viewers = viewers;
                        entry.Known = true;
                    }
                    entry.Error = error;
                }
                entry.Cancellation = null;
                changed = true;
            }
        }
        cancellation.Dispose();
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string Scope(SessionState state) => state.CanEdit && state.Group is not null
        ? $"{state.IdentityId}|{state.IsDemo}|{state.CircleRevision}|{DiaryMath.SharingSignature(state.Group)}" : "";

    private bool Contains(SessionState state, int movieId) => sharedWishlist
        ? state.SharedWishlist.Items.Any(item => item.Movie.Id == movieId)
        : state.Wishlist.Contains(movieId);

    // Hosts can coalesce sync progress; a fresh immutable status also detects completion with an unchanged clock.
    private bool NeedsRefresh(SessionState before, SessionState after) =>
        !ReferenceEquals(before.Sync, after.Sync) || !before.Diary.SequenceEqual(after.Diary) ||
        (sharedWishlist
            ? SharedWishlistSignature(before) != SharedWishlistSignature(after)
            : !before.Wishlist.SequenceEqual(after.Wishlist));

    private static string SharedWishlistSignature(SessionState state) => string.Join(';',
        state.SharedWishlist.Items.Select(item =>
            $"{item.Movie.Id}:{string.Join(',', item.Members.Select(member => member.IdentityId))}"));

    private sealed class Entry
    {
        public IReadOnlyList<Member>? Viewers { get; set; }
        public bool Known { get; set; }
        public bool Attempted { get; set; }
        public string? Error { get; set; }
        public CancellationTokenSource? Cancellation { get; set; }
    }
}

public sealed record CrewViewingStatus(IReadOnlyList<Member>? Viewers, bool IsKnown, bool IsLoading,
    bool IsOffline, string? Error, bool IncludesSelf = false, string? CurrentIdentityId = null)
{
    public bool IsCached => Viewers is { Count: > 0 } && !IsKnown;

    public string Text
    {
        get
        {
            if (Viewers is { Count: > 0 } viewers)
            {
                var text = $"Seen by {viewers.Count} crew {(viewers.Count == 1 ? "member" : "members")}";
                return IsCached ? $"{text} (cached). {Unavailable}" : text;
            }
            return IsKnown
                ? IncludesSelf ? "No crew members have seen this yet" : "No other crew members have seen this"
                : Unavailable;
        }
    }

    public string AccessibilityText => Viewers is { Count: > 0 } viewers
        ? $"{Text} Viewers: {string.Join(", ", viewers.Select(m =>
            m.IdentityId == CurrentIdentityId ? "You" : m.DisplayName))}." : Text;

    private string Unavailable => IsOffline ? "Connect to check current crew viewings."
        : IsLoading ? "Checking crew viewings…"
        : Error is not null ? $"Crew viewings unavailable. {Error}" : "Crew viewings not checked yet.";
}
