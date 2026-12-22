using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using SQLite;

namespace TheaterLog.Client;

/// <summary>A local persistence failure. Nothing was committed and published state is unchanged.</summary>
public sealed class StorageException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record AccountRecord(string? ActiveIdentityId, string? PendingAdoptionId, bool Revoked, string? PendingDeletionId = null);

public sealed record IdentityScope(string IdentityId, CircleDirectory Directory, string? SyncCursor)
{
    public Group? Group => Directory.Active;
    public string? FeedCursor => Group is null ? null : Directory.Cursors.GetValueOrDefault(Group.MembershipId);
}

public sealed record StoredEntry(Viewing Value, Viewing? Server);

public sealed record CachedMovie(Movie? Movie, bool Unavailable, DateTimeOffset FetchedAt, DateTimeOffset ExpiresAt)
{
    public bool IsFresh(DateTimeOffset now) => ExpiresAt > now;
}

public sealed record StoreSnapshot(IdentityScope Scope, IReadOnlyList<StoredEntry> Entries, IReadOnlyList<OutboxItem> Outbox,
    IReadOnlyDictionary<int, Movie> Movies, IReadOnlyList<FeedItem> Feed, IReadOnlyList<int> Wishlist, IReadOnlyList<int> Favorites,
    IReadOnlyList<int> RecentResults, SharedWishlistData Shared, int PendingWishlistCount)
{
    internal IReadOnlyList<string> FeedJson { get; init; } = [];
    internal string? WishlistJson { get; init; }
}

/// <summary>
/// Versioned, row-oriented sqlite-net store. Every row is scoped by identity; data that belongs to another
/// identity is never adopted. Private diaries are never erased implicitly; replaceable caches may be cleared on
/// identity changes. Each public mutation is one SQLite transaction.
/// </summary>
public sealed partial class LocalStore : IAsyncDisposable, IDisposable
{
    public const int CurrentSchemaVersion = 4;
    public const int MetadataCacheLimit = 200;
    public const int RecentResultLimit = 100;
    public static readonly TimeSpan MetadataLifetime = TimeSpan.FromDays(1);

    private const string Unreadable = "TheaterLog could not read its local diary. Nothing was erased. Export from a working build or keep your recovery code before resetting app data.";
    private const string DeletedElsewhere = "Deleted on another device. A deleted visit cannot be restored; keep your changes as a new private visit or discard them.";
    private readonly SQLiteConnection connection;
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool initialized;

    public LocalStore(string databasePath, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        this.clock = clock ?? TimeProvider.System;
        try
        {
            connection = new SQLiteConnection(databasePath,
                SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.FullMutex);
        }
        catch (Exception error) when (IsStorageFailure(error))
        {
            throw new StorageException("TheaterLog could not open its local database. Free some storage and try again.", error);
        }
    }

    /// <summary>Test hook invoked inside every write transaction, before commit.</summary>
    internal Action<string>? BeforeCommit { get; set; }

    public int SchemaVersion { get; private set; }

    public void Dispose() => connection.Dispose();

    public ValueTask DisposeAsync()
    {
        connection.Dispose();
        return ValueTask.CompletedTask;
    }

    // ----- Account -----

    public Task<AccountRecord> LoadAccountAsync() => ReadAsync(db =>
    {
        var row = db.Find<AccountRow>(AccountRow.ActiveKey);
        return new AccountRecord(row?.ActiveIdentityId, row?.PendingAdoptionId, row?.Revoked ?? false, row?.PendingDeletionId);
    });

    /// <summary>Records the identity being adopted before the secure vault is written, so either side can resume.</summary>
    public Task BeginAdoptionAsync(string identityId) => WriteAsync("begin-adoption", db =>
    {
        var row = Account(db);
        row.PendingAdoptionId = identityId;
        db.InsertOrReplace(row);
    });

    public Task CompleteAdoptionAsync(string identityId) => WriteAsync("complete-adoption", db =>
    {
        var row = Account(db);
        if (row.ActiveIdentityId != identityId)
        {
            db.DeleteAll<MovieDetailsRow>();
        }
        row.ActiveIdentityId = identityId;
        row.PendingAdoptionId = null;
        row.Revoked = false;
        db.InsertOrReplace(row);
        if (db.Find<ScopeRow>(identityId) is null) db.Insert(new ScopeRow { IdentityId = identityId });
    });

    public Task CancelAdoptionAsync() => WriteAsync("cancel-adoption", db =>
    {
        var row = Account(db);
        row.PendingAdoptionId = null;
        db.InsertOrReplace(row);
    });

    public Task SetRevokedAsync(bool revoked) => WriteAsync("revoke", db =>
    {
        var row = Account(db);
        row.Revoked = revoked;
        db.InsertOrReplace(row);
    });

    /// <summary>
    /// Records that the user asked the server to delete this identity, before the request is sent. Until the outcome is
    /// known, a later 401 or an interrupted cleanup finishes the local deletion instead of leaving a dead credential.
    /// </summary>
    public Task BeginDeletionAsync(string identityId) => WriteAsync("begin-deletion", db =>
    {
        var row = Account(db);
        row.PendingDeletionId = identityId;
        db.InsertOrReplace(row);
    });

    public Task CancelDeletionAsync() => WriteAsync("cancel-deletion", db =>
    {
        var row = Account(db);
        row.PendingDeletionId = null;
        db.InsertOrReplace(row);
    });

    public Task<bool> HasDataAsync(string identityId) => ReadAsync(db =>
        PendingShares(db, identityId) > 0 ||
        db.Table<ViewingRow>().Where(r => r.IdentityId == identityId).Count() > 0 ||
        db.Table<OutboxRow>().Where(r => r.IdentityId == identityId).Count() > 0);

    public Task<IReadOnlyList<OrphanedDiary>> OrphansAsync(string? activeIdentityId) => ReadAsync(db =>
    {
        var visits = db.Query<IdentityCount>("SELECT IdentityId, COUNT(*) AS Count FROM viewings WHERE Deleted = 0 GROUP BY IdentityId");
        var pending = db.Query<IdentityCount>("SELECT IdentityId, COUNT(*) AS Count FROM outbox GROUP BY IdentityId")
            .ToDictionary(r => r.IdentityId, r => r.Count);
        foreach (var scope in db.Table<ScopeRow>().Where(r => r.IdentityId != activeIdentityId).ToList())
        {
            var count = PendingShares(db, scope.IdentityId);
            if (count > 0) pending[scope.IdentityId] = pending.GetValueOrDefault(scope.IdentityId) + count;
        }
        var ids = visits.Select(r => r.IdentityId).Union(pending.Keys).Where(id => id != activeIdentityId).Order(StringComparer.Ordinal);
        return (IReadOnlyList<OrphanedDiary>)ids.Select(id => new OrphanedDiary(id,
            visits.FirstOrDefault(v => v.IdentityId == id)?.Count ?? 0, pending.GetValueOrDefault(id))).ToList();
    });

    /// <summary>Permanently removes one identity's local rows. Only called for explicit user deletion.</summary>
    public Task DeleteIdentityDataAsync(string identityId) => WriteAsync("delete-identity", db =>
    {
        foreach (var table in new[] { "viewings", "outbox", "movies", "movie_details", "feed", "wishlist", "favorites", "recent_results", "drafts", "shared_wishlist", "circle_wishlist" })
            db.Execute($"DELETE FROM {table} WHERE IdentityId = ?", identityId);
        db.Delete<ScopeRow>(identityId);
        var account = Account(db);
        if (account.ActiveIdentityId == identityId)
        {
            account.ActiveIdentityId = null;
            account.Revoked = false;
        }
        if (account.PendingDeletionId == identityId) account.PendingDeletionId = null;
        db.InsertOrReplace(account);
    });

    // ----- Snapshot -----

    public Task<StoreSnapshot> SnapshotAsync(string identityId, string? feedSignature = null) => ReadAsync(db =>
    {
        var scope = Scope(db, identityId);
        feedSignature ??= DiaryMath.SharingSignature(scope.Group);
        var entries = db.Table<ViewingRow>().Where(r => r.IdentityId == identityId).ToList()
            .Select(r => new StoredEntry(Read(r.ValueJson, ClientJson.Default.Viewing),
                r.ServerJson is null ? null : Read(r.ServerJson, ClientJson.Default.Viewing))).ToList();
        var outbox = Outbox(db, identityId);
        var movies = new Dictionary<int, Movie>();
        foreach (var row in db.Table<MovieRow>().Where(r => r.IdentityId == identityId).ToList())
            if (row.Json is not null) movies[row.MovieId] = Read(row.Json, ClientJson.Default.Movie);
        var feedJson = db.Table<FeedRow>().Where(r => r.IdentityId == identityId && r.Signature == feedSignature)
            .OrderBy(r => r.Position).ToList().Select(r => r.Json).ToList();
        var feed = feedJson.Select(json => Read(json, ClientJson.Default.FeedItem)).ToList();
        var wishlist = db.Table<WishlistRow>().Where(r => r.IdentityId == identityId)
            .OrderByDescending(r => r.AddedAt).ToList().Select(r => r.MovieId).ToList();
        var favorites = db.Table<FavoriteRow>().Where(r => r.IdentityId == identityId)
            .OrderBy(r => r.MovieId).ToList().Select(r => r.MovieId).ToList();
        var recent = db.Table<RecentRow>().Where(r => r.IdentityId == identityId)
            .OrderByDescending(r => r.ViewedAt).ToList().Select(r => r.MovieId).ToList();
        var shared = ReadShared(db, identityId, scope.Group, out var wishlistJson);
        return new StoreSnapshot(scope, entries, outbox, movies, feed, wishlist, favorites, recent,
            shared, PendingShares(db, identityId)) { FeedJson = feedJson, WishlistJson = wishlistJson };
    });

    public Task<IdentityScope> ScopeAsync(string identityId) => ReadAsync(db => Scope(db, identityId));

    public Task<StoredEntry?> EntryAsync(string identityId, string viewingId) => ReadAsync(db =>
        db.Find<ViewingRow>(Key(identityId, viewingId)) is { } row
            ? new StoredEntry(Read(row.ValueJson, ClientJson.Default.Viewing),
                row.ServerJson is null ? null : Read(row.ServerJson, ClientJson.Default.Viewing))
            : null);

    public Task<IReadOnlyList<OutboxItem>> OutboxAsync(string identityId) =>
        ReadAsync(db => (IReadOnlyList<OutboxItem>)Outbox(db, identityId));

    // ----- Group scope -----

    public Task AdoptGroupAsync(string identityId, Group? group) => ReconcileAsync(new Me(identityId, group));

    // ----- Diary and outbox -----

    /// <summary>
    /// Commits the latest local value, its movie metadata and a new queued mutation together. The expected version is
    /// chosen inside the transaction: successors of a pending mutation inherit the acknowledged version later, while a
    /// first edit uses the version the editor started from so a concurrent remote change becomes a visible conflict.
    /// </summary>
    public Task<PutViewing> SaveDraftAsync(string identityId, Viewing value, Movie movie, string mutationId,
        string? baseVersion, string? editorDraftKey = null, VisitAudience? audience = null) => ReadWriteAsync("save-draft", db =>
    {
        var write = SaveDraft(db, identityId, value, mutationId, baseVersion, audience is null ? null : [audience]);
        FinishSave(db, identityId, movie, editorDraftKey);
        return write;
    });

    /// <summary>
    /// Commits every copy of one log (one per circle) and deletes copies for circles that were deselected, all in one
    /// transaction so a crash never leaves a half-shared log.
    /// </summary>
    public Task SaveLogAsync(string identityId, IReadOnlyList<(Viewing Value, string? BaseVersion)> saves,
        IReadOnlyList<(string Id, string? BaseVersion)> deletes, Movie movie, IReadOnlyList<VisitAudience> audiences, string? editorDraftKey = null) =>
        WriteAsync("save-log", db =>
        {
            foreach (var (value, baseVersion) in saves)
                SaveDraft(db, identityId, value, Guid.NewGuid().ToString(), baseVersion, audiences);
            foreach (var (id, baseVersion) in deletes)
                DeleteDraft(db, identityId, id, Guid.NewGuid().ToString(), baseVersion);
            FinishSave(db, identityId, movie, editorDraftKey);
        });

    private void FinishSave(SQLiteConnection db, string identityId, Movie movie, string? editorDraftKey)
    {
        CacheMovie(db, identityId, movie, Now());
        db.Delete<WishlistRow>(Key(identityId, movie.Id.ToString()));
        if (editorDraftKey is not null) db.Delete<DraftRow>(Key(identityId, editorDraftKey));
    }

    private PutViewing SaveDraft(SQLiteConnection db, string identityId, Viewing value, string mutationId,
        string? baseVersion, IReadOnlyList<VisitAudience>? audiences)
    {
        var row = db.Find<ViewingRow>(Key(identityId, value.Id));
        if (audiences is not null && value.GroupId is not null)
        {
            var directory = Scope(db, identityId).Directory;
            var existing = row is null ? null : Read(row.ValueJson, ClientJson.Default.Viewing);
            var group = directory.Groups.FirstOrDefault(value.IsShared);
            var audience = audiences.FirstOrDefault(a => a.GroupId == value.GroupId && a.MembershipId == value.MembershipId);
            // A new share must have been reviewed against the current circle revision and roster.
            if (Account(db).ActiveIdentityId != identityId || group is null || audience is null ||
                (existing?.IsShared(group) == true ? -1 : directory.Revision) != audience.Revision ||
                audience.Roster is not null && audience.Roster != DiaryMath.SharingSignature(group))
                throw new InvalidOperationException("The audience changed. Review sharing before saving.");
        }
        var server = row?.ServerJson is null ? null : Read(row.ServerJson, ClientJson.Default.Viewing);
        if (server?.Deleted == true)
            throw new InvalidOperationException("This visit was deleted. Log a new visit instead.");
        if (row is not null && row.Deleted)
            throw new InvalidOperationException("This visit is being deleted and can no longer be edited.");
        var pending = HasPending(db, identityId, value.Id);
        var expected = pending ? null : NonEmpty(baseVersion) ?? NonEmpty(server?.Version);
        var draft = value with { Version = server?.Version ?? "" };
        var write = WriteFor(draft, mutationId) with { ExpectedVersion = expected };
        if (row is null)
        {
            row = new ViewingRow { Key = Key(identityId, value.Id), IdentityId = identityId, ViewingId = value.Id };
            SetValue(row, draft);
            db.Insert(row);
        }
        else
        {
            SetValue(row, draft);
            db.Update(row);
        }
        InsertMutation(db, identityId, draft, write, isDelete: false, Now());
        return write;
    }

    /// <summary>
    /// Deletes a visit. One that never reached the server is removed locally with its unsent work; otherwise a
    /// tombstone and a delete mutation are committed. Returns true when a server delete was queued.
    /// </summary>
    public Task<bool> DeleteDraftAsync(string identityId, string viewingId, string mutationId) =>
        ReadWriteAsync("delete-draft", db => DeleteDraft(db, identityId, viewingId, mutationId));

    /// <summary>Deletes every copy of one log together. Returns true when any server delete was queued.</summary>
    public Task<bool> DeleteDraftsAsync(string identityId, IReadOnlyList<string> viewingIds,
        IReadOnlyDictionary<string, string?>? copyBaseVersions = null) => ReadWriteAsync("delete-drafts", db =>
    {
        var queued = false;
        foreach (var id in viewingIds)
            queued |= DeleteDraft(db, identityId, id, Guid.NewGuid().ToString(), copyBaseVersions?.GetValueOrDefault(id));
        return queued;
    });

    private bool DeleteDraft(SQLiteConnection db, string identityId, string viewingId, string mutationId, string? baseVersion = null)
    {
        var row = db.Find<ViewingRow>(Key(identityId, viewingId));
        if (row is null || row.Deleted) return false;
        var mutations = db.Table<OutboxRow>().Where(r => r.IdentityId == identityId && r.ViewingId == viewingId).ToList();
        if (row.ServerJson is null && mutations.All(m => !m.Prepared))
        {
            db.Execute("DELETE FROM outbox WHERE IdentityId = ? AND ViewingId = ?", identityId, viewingId);
            db.Delete<ViewingRow>(row.Key);
            return false;
        }
        if (mutations.Any(m => m.Status != "queued"))
            throw new InvalidOperationException("Resolve this visit's sync problem before deleting it.");
        var server = row.ServerJson is null ? null : Read(row.ServerJson, ClientJson.Default.Viewing);
        var tombstone = Read(row.ValueJson, ClientJson.Default.Viewing) with { Deleted = true, UpdatedAt = clock.GetUtcNow() };
        var expected = mutations.Count > 0 ? null : NonEmpty(baseVersion) ?? NonEmpty(server?.Version);
        SetValue(row, tombstone);
        db.Update(row);
        InsertMutation(db, identityId, tombstone, WriteFor(tombstone, mutationId) with { ExpectedVersion = expected }, isDelete: true, Now());
        return true;
    }

    /// <summary>Completes a delete that can never have reached the server without sending it.</summary>
    public Task ForgetUnsentAsync(string identityId, string mutationId) => WriteAsync("forget-unsent", db =>
    {
        var mutation = db.Find<OutboxRow>(mutationId);
        if (mutation is null || mutation.IdentityId != identityId) return;
        db.Delete<OutboxRow>(mutationId);
        var row = db.Find<ViewingRow>(Key(identityId, mutation.ViewingId));
        if (row is not null && row.ServerJson is null && !HasPending(db, identityId, mutation.ViewingId))
            db.Delete<ViewingRow>(row.Key);
    });

    public Task UpdateMutationAsync(string identityId, OutboxItem item) => WriteAsync("update-mutation", db =>
    {
        var row = db.Find<OutboxRow>(item.MutationId);
        if (row is null || row.IdentityId != identityId) return;
        if (row.Prepared && item.Write != Read(row.PayloadJson, ClientJson.Default.PutViewing))
            throw new InvalidOperationException("A prepared mutation is immutable.");
        row.PayloadJson = Json(item.Write, ClientJson.Default.PutViewing);
        row.Prepared = item.Prepared;
        row.Status = StatusText(item.Status);
        row.Attempts = item.Attempts;
        row.NextAttemptAt = item.NextAttemptAt.ToUnixTimeMilliseconds();
        row.LastAttemptAt = item.LastAttemptAt?.ToUnixTimeMilliseconds();
        row.Error = item.Error;
        db.Update(row);
    });

    /// <summary>Commits a server result, updates unprepared successors and removes the acknowledged mutation.</summary>
    public Task AcknowledgeAsync(string identityId, string mutationId, Viewing result) => WriteAsync("acknowledge", db =>
    {
        var mutation = db.Find<OutboxRow>(mutationId);
        if (mutation is null || mutation.IdentityId != identityId) return;
        var row = db.Find<ViewingRow>(Key(identityId, mutation.ViewingId));
        if (row is null)
        {
            row = new ViewingRow { Key = Key(identityId, result.Id), IdentityId = identityId, ViewingId = result.Id };
            SetValue(row, result);
            db.Insert(row);
        }
        row.ServerJson = Json(result, ClientJson.Default.Viewing);
        var successors = db.Table<OutboxRow>()
            .Where(r => r.IdentityId == identityId && r.ViewingId == mutation.ViewingId && r.MutationId != mutationId).ToList();
        if (successors.Count == 0) SetValue(row, result);
        db.Update(row);
        foreach (var next in successors.Where(r => !r.Prepared))
        {
            var write = Read(next.PayloadJson, ClientJson.Default.PutViewing) with { ExpectedVersion = result.Version };
            next.PayloadJson = Json(write, ClientJson.Default.PutViewing);
            db.Update(next);
        }
        db.Delete<OutboxRow>(mutationId);
        PruneMovies(db, identityId);
    });

    /// <summary>
    /// Applies one sync page and its cursor atomically. Remote snapshots never overwrite pending local intent;
    /// a remote deletion is never resurrected.
    /// </summary>
    public Task ApplySyncPageAsync(string identityId, SyncPage page) => WriteAsync("apply-sync", db =>
    {
        foreach (var remote in page.Items)
        {
            var row = db.Find<ViewingRow>(Key(identityId, remote.Id));
            var pending = db.Table<OutboxRow>().Where(r => r.IdentityId == identityId && r.ViewingId == remote.Id).ToList();
            if (row is null)
            {
                row = new ViewingRow { Key = Key(identityId, remote.Id), IdentityId = identityId, ViewingId = remote.Id };
                SetValue(row, remote);
                row.ServerJson = Json(remote, ClientJson.Default.Viewing);
                db.Insert(row);
                continue;
            }
            var local = Read(row.ValueJson, ClientJson.Default.Viewing);
            row.ServerJson = Json(remote, ClientJson.Default.Viewing);
            if (remote.Deleted && pending.Count > 0)
            {
                if (pending.All(p => p.IsDelete))
                {
                    // The local intent was also deletion; the remote tombstone satisfies it.
                    foreach (var p in pending) db.Delete<OutboxRow>(p.MutationId);
                    SetValue(row, remote);
                }
                else
                {
                    foreach (var p in pending)
                    {
                        p.Status = "conflict";
                        p.Error = DeletedElsewhere;
                        db.Update(p);
                    }
                    SetValue(row, local with { Deleted = true });
                }
            }
            else if (remote.Deleted || (!local.Deleted && pending.Count == 0))
            {
                SetValue(row, remote);
            }
            db.Update(row);
        }
        var scope = db.Find<ScopeRow>(identityId) ?? new ScopeRow { IdentityId = identityId };
        scope.SyncCursor = page.NextCursor;
        db.InsertOrReplace(scope);
        PruneMovies(db, identityId);
    });

    /// <summary>Resolves every pending mutation for one visit by an explicit user decision.</summary>
    public Task ResolveAsync(string identityId, string viewingId, bool keepLocal) => WriteAsync("resolve", db =>
    {
        var row = db.Find<ViewingRow>(Key(identityId, viewingId))
            ?? throw new InvalidOperationException("This visit is no longer on this device.");
        var local = Read(row.ValueJson, ClientJson.Default.Viewing);
        var remote = row.ServerJson is null ? null : Read(row.ServerJson, ClientJson.Default.Viewing);
        db.Execute("DELETE FROM outbox WHERE IdentityId = ? AND ViewingId = ?", identityId, viewingId);
        var now = Now();
        if (keepLocal)
        {
            var draft = local with { GroupId = null, MembershipId = null, ShareSetId = null, UpdatedAt = clock.GetUtcNow() };
            if (remote?.Deleted == true)
            {
                draft = draft with { Id = Guid.NewGuid().ToString(), Version = "", Deleted = false };
                var added = new ViewingRow { Key = Key(identityId, draft.Id), IdentityId = identityId, ViewingId = draft.Id };
                SetValue(added, draft);
                db.Insert(added);
                SetValue(row, remote);
                db.Update(row);
            }
            else
            {
                draft = draft with { Version = remote?.Version ?? "" };
                SetValue(row, draft);
                db.Update(row);
            }
            InsertMutation(db, identityId, draft, WriteFor(draft, Guid.NewGuid().ToString()), draft.Deleted, now);
        }
        else if (remote is not null)
        {
            SetValue(row, remote);
            db.Update(row);
        }
        else
        {
            db.Delete<ViewingRow>(row.Key);
        }
        PruneMovies(db, identityId);
    });

    /// <summary>Makes every queued mutation eligible now (manual retry).</summary>
    public Task ResetBackoffAsync(string identityId) => WriteAsync("reset-backoff", db =>
        db.Execute("UPDATE outbox SET NextAttemptAt = ? WHERE IdentityId = ? AND Status = 'queued'", Now(), identityId));

    public static PutViewing WriteFor(Viewing viewing, string mutationId) => new(viewing.MovieId, viewing.SeenDate,
        viewing.RatingHalfStars, viewing.Reaction, viewing.Review, viewing.Location, viewing.GroupId, viewing.MembershipId,
        string.IsNullOrEmpty(viewing.Version) ? null : viewing.Version, mutationId, viewing.ShareSetId);

    // ----- Movie metadata -----

    public Task CacheMoviesAsync(string identityId, IEnumerable<Movie> movies) => WriteAsync("cache-movies", db =>
    {
        var now = Now();
        foreach (var movie in movies) CacheMovie(db, identityId, movie, now);
        PruneMovies(db, identityId);
    });

    /// <summary>Records a permanent miss (404) so hydration does not retry it until the cache entry expires.</summary>
    public Task MarkUnavailableAsync(string identityId, int movieId) => WriteAsync("movie-unavailable", db =>
    {
        var now = Now();
        var row = db.Find<MovieRow>(Key(identityId, movieId.ToString()))
            ?? new MovieRow { Key = Key(identityId, movieId.ToString()), IdentityId = identityId, MovieId = movieId, TitleKey = "" };
        row.Unavailable = true;
        row.FetchedAt = now;
        row.ExpiresAt = now + (long)MetadataLifetime.TotalMilliseconds;
        row.LastAccessAt = now;
        db.InsertOrReplace(row);
    });

    public Task<CachedMovie?> MovieAsync(string identityId, int movieId) => ReadAsync(db =>
        db.Find<MovieRow>(Key(identityId, movieId.ToString())) is { } row
            ? new CachedMovie(row.Json is null ? null : Read(row.Json, ClientJson.Default.Movie), row.Unavailable,
                DateTimeOffset.FromUnixTimeMilliseconds(row.FetchedAt), DateTimeOffset.FromUnixTimeMilliseconds(row.ExpiresAt))
            : null);

    /// <summary>Movies referenced by local work whose metadata is missing or stale, most recently seen first.</summary>
    public Task<IReadOnlyList<int>> MoviesNeedingMetadataAsync(string identityId) => ReadAsync(db =>
    {
        var now = Now();
        var fresh = db.Table<MovieRow>().Where(r => r.IdentityId == identityId && r.ExpiresAt > now).ToList()
            .Select(r => r.MovieId).ToHashSet();
        var referenced = db.Table<ViewingRow>().Where(r => r.IdentityId == identityId && !r.Deleted)
            .OrderByDescending(r => r.SeenAt).ToList().Select(r => r.MovieId)
            .Concat(db.Table<WishlistRow>().Where(r => r.IdentityId == identityId).ToList().Select(r => r.MovieId))
            .Concat(db.Table<OutboxRow>().Where(r => r.IdentityId == identityId).ToList().Select(r => r.MovieId));
        return (IReadOnlyList<int>)referenced.Where(id => id > 0 && !fresh.Contains(id)).Distinct().ToList();
    });

    public Task<IReadOnlyList<Movie>> SearchCachedAsync(string identityId, string query, int limit = 20) => ReadAsync(db =>
    {
        var key = TitleKey(query);
        if (key.Length == 0) return (IReadOnlyList<Movie>)[];
        var pattern = "%" + key.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        return db.Query<MovieRow>(
                "SELECT * FROM movies WHERE IdentityId = ? AND Json IS NOT NULL AND TitleKey LIKE ? ESCAPE '\\' ORDER BY LastAccessAt DESC LIMIT ?",
                identityId, pattern, limit)
            .Select(r => Read(r.Json!, ClientJson.Default.Movie)).ToList();
    });

    public Task RememberResultsAsync(string identityId, IReadOnlyList<Movie> movies) => WriteAsync("remember-results", db =>
    {
        var now = Now();
        for (var i = 0; i < movies.Count; i++)
        {
            CacheMovie(db, identityId, movies[i], now);
            db.InsertOrReplace(new RecentRow
            {
                Key = Key(identityId, movies[i].Id.ToString()), IdentityId = identityId, MovieId = movies[i].Id,
                ViewedAt = now - i
            });
        }
        var stale = db.Table<RecentRow>().Where(r => r.IdentityId == identityId).OrderByDescending(r => r.ViewedAt)
            .Skip(RecentResultLimit).ToList();
        foreach (var row in stale) db.Delete<RecentRow>(row.Key);
        PruneMovies(db, identityId);
    });

    public Task SetWishlistAsync(string identityId, Movie movie, bool saved) => WriteAsync("wishlist", db =>
    {
        var key = Key(identityId, movie.Id.ToString());
        if (saved)
        {
            CacheMovie(db, identityId, movie, Now());
            db.InsertOrReplace(new WishlistRow { Key = key, IdentityId = identityId, MovieId = movie.Id, AddedAt = Now() });
        }
        else
        {
            db.Delete<WishlistRow>(key);
            PruneMovies(db, identityId);
        }
    });

    public Task SetFavoriteAsync(string identityId, int movieId, bool favorite, Movie? metadata = null) => WriteAsync("favorite", db =>
    {
        var key = Key(identityId, movieId.ToString());
        if (favorite)
        {
            // Favorites can be browsed without a diary entry, so keep the movie's metadata like the wishlist does.
            if (metadata?.Id == movieId) CacheMovie(db, identityId, metadata, Now());
            db.InsertOrReplace(new FavoriteRow { Key = key, IdentityId = identityId, MovieId = movieId });
        }
        else
        {
            db.Delete<FavoriteRow>(key);
            PruneMovies(db, identityId);
        }
    });

    // ----- Circle feed -----

    public Task StoreFeedAsync(string identityId, string signature, IReadOnlyList<FeedItem> items, string? cursor, bool append,
        long? revision = null) =>
        WriteAsync("feed", db =>
        {
            var now = Now();
            var directory = Scope(db, identityId).Directory;
            if (directory.Active is not { } group || DiaryMath.SharingSignature(group) != signature ||
                revision.HasValue && revision != directory.Revision) throw new OperationCanceledException("Circle changed.");
            if (!append) db.Execute("DELETE FROM feed WHERE IdentityId = ? AND Signature = ?", identityId, signature);
            var position = append
                ? db.ExecuteScalar<int>("SELECT COALESCE(MAX(Position), -1) FROM feed WHERE IdentityId = ? AND Signature = ?", identityId, signature) + 1 : 0;
            foreach (var item in items)
            {
                var key = FeedKey(identityId, signature, item.IdentityId, item.Id);
                if (db.Find<FeedRow>(key) is not null) continue;
                db.Insert(new FeedRow
                {
                    Key = key, IdentityId = identityId, Signature = signature, ItemId = item.Id, Position = position++,
                    UpdatedAt = item.UpdatedAt.ToUnixTimeMilliseconds(), Json = Json(item, ClientJson.Default.FeedItem)
                });
                CacheMovie(db, identityId, item.Movie, now);
            }
            directory.Cursors[group.MembershipId] = cursor;
            SaveDirectory(db, identityId, directory);
            PruneMovies(db, identityId);
        });

    /// <summary>Replaces the cached reactions of one feed item, if it is still cached.</summary>
    internal Task UpdateFeedReactionsAsync(string identityId, string signature, long revision, string ownerId, string itemId, IReadOnlyList<FeedReaction> reactions) =>
        WriteAsync("feed-reactions", db =>
        {
            if (Scope(db, identityId).Directory.Revision != revision) throw new OperationCanceledException("Circle changed.");
            if (db.Find<FeedRow>(FeedKey(identityId, signature, ownerId, itemId)) is not { } row) return;
            var item = Read(row.Json, ClientJson.Default.FeedItem);
            if (item.IdentityId != ownerId) return;
            row.Json = Json(item with { Reactions = reactions }, ClientJson.Default.FeedItem);
            db.Update(row);
        });

    /// <summary>Rewrites the cached replies of one feed item, if it is still cached, from its current replies.</summary>
    internal Task UpdateFeedCommentsAsync(string identityId, string signature, long revision, string ownerId, string itemId,
        IReadOnlyList<FeedComment> comments) =>
        WriteAsync("feed-comments", db =>
        {
            if (Scope(db, identityId).Directory.Revision != revision) throw new OperationCanceledException("Circle changed.");
            if (db.Find<FeedRow>(FeedKey(identityId, signature, ownerId, itemId)) is not { } row) return;
            var item = Read(row.Json, ClientJson.Default.FeedItem);
            if (item.IdentityId != ownerId) return;
            row.Json = Json(item with { Comments = comments }, ClientJson.Default.FeedItem);
            db.Update(row);
        });

    // ----- Editor drafts -----

    public Task SaveEditorDraftAsync(string identityId, string draftKey, EditorDraft draft) => WriteAsync("editor-draft", db =>
        db.InsertOrReplace(new DraftRow
        {
            Key = Key(identityId, draftKey), IdentityId = identityId, MovieId = draft.MovieId,
            Json = Json(draft, ClientJson.Default.EditorDraft), UpdatedAt = Now()
        }));

    public Task<EditorDraft?> EditorDraftAsync(string identityId, string draftKey) => ReadAsync(db =>
        db.Find<DraftRow>(Key(identityId, draftKey)) is { } row ? Read(row.Json, ClientJson.Default.EditorDraft) : null);

    public Task DeleteEditorDraftAsync(string identityId, string draftKey) =>
        WriteAsync("delete-editor-draft", db => db.Delete<DraftRow>(Key(identityId, draftKey)));

    // ----- Infrastructure -----

    private async Task<T> ReadAsync<T>(Func<SQLiteConnection, T> read)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                EnsureInitialized();
                return read(connection);
            }).ConfigureAwait(false);
        }
        catch (Exception error) when (IsStorageFailure(error))
        {
            throw Translate(error);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task WriteAsync(string operation, Action<SQLiteConnection> write)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                EnsureInitialized();
                connection.RunInTransaction(() =>
                {
                    write(connection);
                    BeforeCommit?.Invoke(operation);
                });
            }).ConfigureAwait(false);
        }
        catch (Exception error) when (IsStorageFailure(error))
        {
            throw Translate(error);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<T> ReadWriteAsync<T>(string operation, Func<SQLiteConnection, T> write)
    {
        T result = default!;
        await WriteAsync(operation, db => result = write(db)).ConfigureAwait(false);
        return result;
    }

    private void EnsureInitialized()
    {
        if (initialized) return;
        connection.CreateTable<MetaRow>();
        var version = int.TryParse(connection.Find<MetaRow>("schema")?.Value, out var stored) ? stored : 0;
        if (version > CurrentSchemaVersion)
            throw new StorageException("This diary was created by a newer TheaterLog. Update the app to open it.");
        // Future schema changes add explicit, transactional upgrade steps here keyed by the stored version.
        if (version < CurrentSchemaVersion)
        {
            connection.RunInTransaction(() =>
            {
                CreateSchema(connection);
                if (version < 4) UpgradeCircles(connection);
                connection.InsertOrReplace(new MetaRow { Key = "schema", Value = CurrentSchemaVersion.ToString() });
                BeforeCommit?.Invoke("create-schema");
            });
        }
        SchemaVersion = CurrentSchemaVersion;
        connection.RunInTransaction(() => PruneExpiredDetails(connection));
        initialized = true;
    }

    private static void CreateSchema(SQLiteConnection db)
    {
        db.CreateTable<AccountRow>();
        db.CreateTable<ScopeRow>();
        db.CreateTable<ViewingRow>();
        db.CreateTable<OutboxRow>();
        db.CreateTable<MovieRow>();
        db.CreateTable<MovieDetailsRow>();
        db.CreateTable<FeedRow>();
        db.CreateTable<WishlistRow>();
        db.CreateTable<FavoriteRow>();
        db.CreateTable<RecentRow>();
        db.CreateTable<DraftRow>();
        db.CreateTable<SharedWishlistRow>();
        db.CreateTable<CircleWishlistRow>();
    }

    private static IdentityScope Scope(SQLiteConnection db, string identityId)
    {
        var row = db.Find<ScopeRow>(identityId);
        return new IdentityScope(identityId, row?.DirectoryJson is null ? CircleDirectory.Empty :
            Read(row.DirectoryJson, ClientJson.Default.CircleDirectory), row?.SyncCursor);
    }

    private static AccountRow Account(SQLiteConnection db) =>
        db.Find<AccountRow>(AccountRow.ActiveKey) ?? new AccountRow { Key = AccountRow.ActiveKey };

    private static List<OutboxItem> Outbox(SQLiteConnection db, string identityId) =>
        db.Table<OutboxRow>().Where(r => r.IdentityId == identityId).OrderBy(r => r.Sequence).ToList().Select(ToItem).ToList();

    private static OutboxItem ToItem(OutboxRow row) => new(row.MutationId, row.ViewingId, row.MovieId, row.IsDelete,
        Read(row.PayloadJson, ClientJson.Default.PutViewing), row.Prepared, row.Status switch
        {
            "conflict" => MutationStatus.Conflict,
            "blocked" => MutationStatus.Blocked,
            _ => MutationStatus.Queued
        }, row.Attempts, DateTimeOffset.FromUnixTimeMilliseconds(row.NextAttemptAt),
        DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAt),
        row.LastAttemptAt is { } last ? DateTimeOffset.FromUnixTimeMilliseconds(last) : null, row.Error, row.Sequence);

    private static string StatusText(MutationStatus status) => status switch
    {
        MutationStatus.Conflict => "conflict",
        MutationStatus.Blocked => "blocked",
        _ => "queued"
    };

    private static bool HasPending(SQLiteConnection db, string identityId, string viewingId) =>
        db.Table<OutboxRow>().Where(r => r.IdentityId == identityId && r.ViewingId == viewingId).Count() > 0;

    private static string? NonEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;

    private static void InsertMutation(SQLiteConnection db, string identityId, Viewing value, PutViewing write, bool isDelete, long now) =>
        db.Insert(new OutboxRow
        {
            MutationId = write.MutationId, IdentityId = identityId, ViewingId = value.Id, MovieId = value.MovieId,
            Sequence = NextSequence(db), IsDelete = isDelete, PayloadJson = Json(write, ClientJson.Default.PutViewing),
            Status = "queued", CreatedAt = now, NextAttemptAt = now
        });

    private static long NextSequence(SQLiteConnection db) =>
        db.ExecuteScalar<long>("SELECT COALESCE(MAX(Sequence), 0) FROM outbox") + 1;

    private static void SetValue(ViewingRow row, Viewing value)
    {
        row.MovieId = value.MovieId;
        row.SeenAt = value.SeenDate.ToUnixTimeMilliseconds();
        row.Deleted = value.Deleted;
        row.ValueJson = Json(value, ClientJson.Default.Viewing);
    }

    private static void CacheMovie(SQLiteConnection db, string identityId, Movie movie, long now)
    {
        // A placeholder carries no metadata; caching it as fresh would hide the movie from hydration.
        if (movie.Id <= 0 || movie.IsPlaceholder()) return;
        var key = Key(identityId, movie.Id.ToString());
        var existing = db.Find<MovieRow>(key);
        var lifetime = (long)MetadataLifetime.TotalMilliseconds;
        if (existing?.Json is not null && existing.HasDetails && !movie.HasDetails())
        {
            // A search/feed summary must never replace richer details.
            existing.LastAccessAt = now;
            db.Update(existing);
            return;
        }
        db.InsertOrReplace(new MovieRow
        {
            Key = key, IdentityId = identityId, MovieId = movie.Id, TitleKey = TitleKey(movie.Title),
            Json = Json(movie, ClientJson.Default.Movie), HasDetails = movie.HasDetails(), Unavailable = false,
            FetchedAt = now, ExpiresAt = now + lifetime, LastAccessAt = now
        });
    }

    /// <summary>Bounds replaceable metadata. Movies referenced by diary, pending work, wishlist, favorites or recents are protected.</summary>
    private void PruneMovies(SQLiteConnection db, string identityId)
    {
        var protectedIds = db.Query<MovieRef>(
            "SELECT MovieId FROM viewings WHERE IdentityId = ? UNION SELECT MovieId FROM outbox WHERE IdentityId = ? " +
            "UNION SELECT MovieId FROM wishlist WHERE IdentityId = ? UNION SELECT MovieId FROM favorites WHERE IdentityId = ? " +
            "UNION SELECT MovieId FROM recent_results WHERE IdentityId = ? UNION SELECT MovieId FROM drafts WHERE IdentityId = ?",
            identityId, identityId, identityId, identityId, identityId, identityId).Select(r => r.MovieId).ToHashSet();
        var candidates = db.Query<MovieRow>("SELECT Key, MovieId, LastAccessAt FROM movies WHERE IdentityId = ? ORDER BY LastAccessAt DESC, MovieId", identityId)
            .Where(r => !protectedIds.Contains(r.MovieId)).Skip(MetadataCacheLimit).ToList();
        foreach (var row in candidates) db.Delete<MovieRow>(row.Key);
        PruneDetails(db, identityId);
    }

    private long Now() => clock.GetUtcNow().ToUnixTimeMilliseconds();

    internal static string Key(string identityId, string id) => identityId + "/" + id;

    internal static string TitleKey(string? title) =>
        string.Join(' ', (title ?? "").Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Json<T>(T value, JsonTypeInfo<T> type) => JsonSerializer.Serialize(value, type);

    private static T Read<T>(string json, JsonTypeInfo<T> type)
    {
        try { return JsonSerializer.Deserialize(json, type) ?? throw new StorageException(Unreadable); }
        catch (JsonException error) { throw new StorageException(Unreadable, error); }
    }

    private static bool IsStorageFailure(Exception error) =>
        error is SQLiteException or IOException or UnauthorizedAccessException or JsonException or InvalidDataException or StorageException;

    private static StorageException Translate(Exception error) => error as StorageException ?? new StorageException(error switch
    {
        SQLiteException { Result: SQLite3.Result.Full } or IOException =>
            "TheaterLog could not save because the device storage is full or unavailable. Nothing was changed.",
        SQLiteException { Result: SQLite3.Result.Corrupt or SQLite3.Result.NonDBFile } => Unreadable,
        _ => "TheaterLog could not update its local diary. Nothing was changed; try again."
    }, error);

    private sealed class IdentityCount
    {
        public string IdentityId { get; set; } = "";
        public int Count { get; set; }
    }

    private sealed class MovieRef
    {
        public int MovieId { get; set; }
    }
}

[Table("meta")]
internal sealed class MetaRow
{
    [PrimaryKey] public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

[Table("account")]
internal sealed class AccountRow
{
    public const string ActiveKey = "active";
    [PrimaryKey] public string Key { get; set; } = ActiveKey;
    public string? ActiveIdentityId { get; set; }
    public string? PendingAdoptionId { get; set; }
    public bool Revoked { get; set; }
    public string? PendingDeletionId { get; set; }
}

[Table("identity_scope")]
internal sealed class ScopeRow
{
    [PrimaryKey] public string IdentityId { get; set; } = "";
    public string? GroupJson { get; set; }
    public string? DirectoryJson { get; set; }
    public string? SyncCursor { get; set; }
    public string? FeedCursor { get; set; }
}

[Table("viewings")]
internal sealed class ViewingRow
{
    [PrimaryKey] public string Key { get; set; } = "";
    [Indexed(Name = "ix_viewings_seen", Order = 1), Indexed(Name = "ix_viewings_movie", Order = 1)]
    public string IdentityId { get; set; } = "";
    public string ViewingId { get; set; } = "";
    [Indexed(Name = "ix_viewings_movie", Order = 2)] public int MovieId { get; set; }
    [Indexed(Name = "ix_viewings_seen", Order = 2)] public long SeenAt { get; set; }
    public bool Deleted { get; set; }
    public string ValueJson { get; set; } = "";
    public string? ServerJson { get; set; }
}

[Table("outbox")]
internal sealed class OutboxRow
{
    [PrimaryKey] public string MutationId { get; set; } = "";
    [Indexed(Name = "ix_outbox_order", Order = 1)] public string IdentityId { get; set; } = "";
    [Indexed] public string ViewingId { get; set; } = "";
    public int MovieId { get; set; }
    [Indexed(Name = "ix_outbox_order", Order = 2)] public long Sequence { get; set; }
    public bool IsDelete { get; set; }
    public string PayloadJson { get; set; } = "";
    public bool Prepared { get; set; }
    public string Status { get; set; } = "queued";
    public int Attempts { get; set; }
    public long NextAttemptAt { get; set; }
    public long CreatedAt { get; set; }
    public long? LastAttemptAt { get; set; }
    public string? Error { get; set; }
}

[Table("movies")]
internal sealed class MovieRow
{
    [PrimaryKey] public string Key { get; set; } = "";
    [Indexed] public string IdentityId { get; set; } = "";
    public int MovieId { get; set; }
    public string TitleKey { get; set; } = "";
    public string? Json { get; set; }
    public bool HasDetails { get; set; }
    public bool Unavailable { get; set; }
    public long FetchedAt { get; set; }
    public long ExpiresAt { get; set; }
    public long LastAccessAt { get; set; }
}

[Table("feed")]
internal sealed class FeedRow
{
    [PrimaryKey] public string Key { get; set; } = "";
    [Indexed(Name = "ix_feed_scope", Order = 1)] public string IdentityId { get; set; } = "";
    [Indexed(Name = "ix_feed_scope", Order = 2)] public string Signature { get; set; } = "";
    public string ItemId { get; set; } = "";
    public int Position { get; set; }
    public long UpdatedAt { get; set; }
    public string Json { get; set; } = "";
}

[Table("wishlist")]
internal sealed class WishlistRow
{
    [PrimaryKey] public string Key { get; set; } = "";
    [Indexed] public string IdentityId { get; set; } = "";
    public int MovieId { get; set; }
    public long AddedAt { get; set; }
}

[Table("favorites")]
internal sealed class FavoriteRow
{
    [PrimaryKey] public string Key { get; set; } = "";
    [Indexed] public string IdentityId { get; set; } = "";
    public int MovieId { get; set; }
}

[Table("recent_results")]
internal sealed class RecentRow
{
    [PrimaryKey] public string Key { get; set; } = "";
    [Indexed] public string IdentityId { get; set; } = "";
    public int MovieId { get; set; }
    public long ViewedAt { get; set; }
}

[Table("drafts")]
internal sealed class DraftRow
{
    [PrimaryKey] public string Key { get; set; } = "";
    [Indexed] public string IdentityId { get; set; } = "";
    public int MovieId { get; set; }
    public string Json { get; set; } = "";
    public long UpdatedAt { get; set; }
}
