using System.Net;
using System.Text.Json;
using System.Collections.Concurrent;

namespace TheaterLog.Client;

public interface IIdentityVault
{
    Task<IdentityResult?> LoadAsync();
    Task SaveAsync(IdentityResult identity);
    Task ClearAsync();
}

/// <summary>A process-lifetime vault for demo mode and tests. Nothing is persisted.</summary>
public sealed class MemoryVault(IdentityResult? identity = null) : IIdentityVault
{
    public IdentityResult? Identity { get; private set; } = identity;
    public Task<IdentityResult?> LoadAsync() => Task.FromResult(Identity);
    public Task SaveAsync(IdentityResult identity) { Identity = identity; return Task.CompletedTask; }
    public Task ClearAsync() { Identity = null; return Task.CompletedTask; }
}

/// <summary>
/// The app-scoped diary session. Local SQLite is the source of truth: every user change commits locally first, then a
/// coalesced background sync drains the outbox. <see cref="State"/> is an immutable snapshot republished after every commit.
/// </summary>
public sealed partial class ClientSession : IAsyncDisposable
{
    private readonly ApiClient api;
    private readonly IIdentityVault vault;
    private readonly LocalStore store;
    private readonly TimeProvider clock;
    private readonly DemoBackend? demo;
    private readonly SemaphoreSlim operation = new(1, 1);
    private readonly SemaphoreSlim publishing = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private IdentityResult? identity;
    private AccountStatus status = AccountStatus.Onboarding;
    private string? scopeIdentityId;
    private string? pendingDeletionId;
    private SyncStatus sync = SyncStatus.Initial;
    private long generation;
    private SessionState state = SessionState.Empty;
    private string? publishedWishlist;
    private IReadOnlyList<string> publishedFeed = [];
    private bool hadPreview;
    private readonly ConcurrentDictionary<PreviewKey, Func<FeedItem, FeedItem>> previews = new();

    public ClientSession(ApiClient api, IIdentityVault vault, LocalStore store, TimeProvider? clock = null)
        : this(api, vault, store, clock, null) { }

    private ClientSession(ApiClient api, IIdentityVault vault, LocalStore store, TimeProvider? clock, DemoBackend? demo)
    {
        this.api = api;
        this.vault = vault;
        this.store = store;
        this.clock = clock ?? TimeProvider.System;
        this.demo = demo;
    }

    /// <summary>
    /// Creates an isolated demo session: an in-memory database, an in-memory credential and the in-process
    /// <see cref="DemoBackend"/>. The real diary, secure storage and network are never touched; data resets on launch.
    /// </summary>
    public static async Task<ClientSession> CreateDemoAsync(TimeProvider? clock = null, bool automaticSync = true)
    {
        var backend = new DemoBackend(clock);
        var api = new ApiClient(new HttpClient(backend), DemoBackend.Endpoint, clock, movieBucketLimit: 600);
        var session = new ClientSession(api, new MemoryVault(DemoBackend.Identity), new LocalStore(":memory:", clock), clock, backend)
        {
            AutomaticSync = automaticSync
        };
        await session.InitializeAsync();
        await session.store.UpdateCircleAsync(DemoCatalog.IdentityId, DemoCatalog.Group, activate: true);
        await session.store.SetFavoriteAsync(DemoCatalog.IdentityId, 329865, true);
        await session.store.SetFavoriteAsync(DemoCatalog.IdentityId, 129, true);
        await session.PublishAsync();
        await session.SyncAsync();
        return session;
    }

    public event EventHandler<SessionState>? StateChanged;

    public SessionState State => Volatile.Read(ref state);

    public bool IsDemo => demo is not null;

    public bool IsTestEnvironment { get; init; }

    /// <summary>The adopted credential, including the recovery code the user may reveal in Settings.</summary>
    public IdentityResult? Identity => identity;

    /// <summary>When false, callers drive <see cref="SyncAsync"/> explicitly (tests).</summary>
    public bool AutomaticSync { get; set; } = true;

    public LocalStore Store => store;

    /// <summary>
    /// Restores the account: finishes or cancels an interrupted adoption, switches to the vault identity (other
    /// identities' rows stay quarantined) and never erases a diary whose credential is missing.
    /// </summary>
    public async Task InitializeAsync()
    {
        await operation.WaitAsync();
        try
        {
            var account = await store.LoadAccountAsync();
            var saved = await LoadVaultAsync();
            if (account.PendingDeletionId is { } deleting && (saved?.IdentityId != deleting || account.Revoked))
            {
                // Cleanup was interrupted after the credential was cleared, or the server rejected the credential after
                // deletion was requested: finish removing the identity from this device.
                if (saved?.IdentityId == deleting)
                {
                    try { await vault.ClearAsync(); }
                    catch (Exception error) when (error is not StorageException)
                    {
                        throw new StorageException("TheaterLog could not finish deleting your identity. Nothing else was changed; try again.", error);
                    }
                    saved = null;
                }
                await store.DeleteIdentityDataAsync(deleting);
                account = await store.LoadAccountAsync();
            }
            pendingDeletionId = account.PendingDeletionId;
            if (account.PendingAdoptionId is { } pending)
            {
                if (saved?.IdentityId == pending) await store.CompleteAdoptionAsync(pending);
                else await store.CancelAdoptionAsync();
                account = await store.LoadAccountAsync();
            }
            if (saved is not null)
            {
                if (account.ActiveIdentityId != saved.IdentityId)
                {
                    await store.CompleteAdoptionAsync(saved.IdentityId);
                    account = await store.LoadAccountAsync();
                }
                Adopt(saved, account.Revoked ? AccountStatus.Revoked : AccountStatus.Active);
            }
            else if (account.ActiveIdentityId is { } active && await store.HasDataAsync(active))
            {
                identity = null;
                api.Credential = null;
                scopeIdentityId = active;
                status = AccountStatus.MissingCredential;
            }
            else
            {
                identity = null;
                api.Credential = null;
                scopeIdentityId = null;
                status = AccountStatus.Onboarding;
            }
        }
        finally
        {
            operation.Release();
        }
        await PublishAsync();
        RequestSync();
    }

    /// <summary>
    /// Creates a new identity, or recovers one with a recovery code. The adoption marker is committed before the secure
    /// vault write, so an interruption at any point is completed or rolled back by the next <see cref="InitializeAsync"/>.
    /// </summary>
    public async Task<IdentityResult> AuthenticateAsync(string? recoveryCode = null, CancellationToken cancellation = default)
    {
        RequireNotDemo();
        if (recoveryCode is not null && string.IsNullOrWhiteSpace(recoveryCode))
            throw new ArgumentException("Enter your recovery code.");
        await operation.WaitAsync(cancellation);
        IdentityResult result;
        try
        {
            Interlocked.Increment(ref generation);
            try
            {
                result = recoveryCode is null
                    ? await api.PostAnonymousAsync("identity", new CreateIdentityInput(IsTestEnvironment), ClientJson.Default.CreateIdentityInput,
                        ClientJson.Default.IdentityResult, cancellation)
                    : await api.PostAnonymousAsync("identity/recover", new RecoverInput(recoveryCode.Trim()),
                        ClientJson.Default.RecoverInput, ClientJson.Default.IdentityResult, cancellation);
            }
            catch (ApiException error) when (recoveryCode is not null && error.Status == HttpStatusCode.Unauthorized)
            {
                throw new ArgumentException("That recovery code wasn't recognized. Check it and try again.", error);
            }
            await store.BeginAdoptionAsync(result.IdentityId);
            try
            {
                await vault.SaveAsync(result);
            }
            catch (Exception error)
            {
                try { await store.CancelAdoptionAsync(); } catch (StorageException) { /* Initialization cancels it. */ }
                throw new StorageException("TheaterLog could not save your credential securely. Nothing was changed.", error);
            }
            await store.CompleteAdoptionAsync(result.IdentityId);
            if (pendingDeletionId is not null)
            {
                // An explicit sign-in supersedes an unconfirmed deletion; the earlier diary stays under "Other diaries".
                await store.CancelDeletionAsync();
                pendingDeletionId = null;
            }
            Adopt(result, AccountStatus.Active);
            sync = SyncStatus.Initial with { IsOnline = sync.IsOnline };
        }
        finally
        {
            operation.Release();
        }
        await PublishAsync();
        RequestSync();
        return result;
    }

    /// <summary>Restores the original sample data. Only available in demo mode.</summary>
    public async Task ResetDemoAsync()
    {
        if (demo is null) throw new InvalidOperationException("Reset is only available in demo mode.");
        await operation.WaitAsync();
        try
        {
            Interlocked.Increment(ref generation);
            demo.Reset();
            await store.DeleteIdentityDataAsync(DemoCatalog.IdentityId);
            await store.CompleteAdoptionAsync(DemoCatalog.IdentityId);
            await store.UpdateCircleAsync(DemoCatalog.IdentityId, DemoCatalog.Group, activate: true);
            Adopt(DemoBackend.Identity, AccountStatus.Active);
            await store.SetFavoriteAsync(DemoCatalog.IdentityId, 329865, true);
            await store.SetFavoriteAsync(DemoCatalog.IdentityId, 129, true);
            sync = SyncStatus.Initial;
        }
        finally
        {
            operation.Release();
        }
        await SyncAsync();
    }

    public void SetOnline(bool online)
    {
        if (sync.IsOnline == online) return;
        sync = sync with { IsOnline = online };
        _ = PublishSafelyAsync();
        if (online) RequestSync();
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync();
        try { await Task.WhenAll(detailsRequests.Values); }
        catch (Exception) { /* Each explicit details caller receives its own failure. */ }
        if (syncLoop is { } loop)
        {
            try { await loop; } catch (Exception) { /* The loop reports its own failures. */ }
        }
        store.Dispose();
        lifetime.Dispose();
    }

    /// <summary>Human-readable explanation for an exception raised by any session operation.</summary>
    public static string Describe(Exception error) => error switch
    {
        ApiException { Status: HttpStatusCode.Unauthorized } =>
            "This device's credential is no longer valid. Recover your log with your recovery code; local visits are kept.",
        ApiException api => api.Message,
        StorageException storage => storage.Message,
        HttpRequestException => "You're offline. Changes are saved on this device and will sync when you reconnect.",
        TaskCanceledException or TimeoutException => "The server took too long to respond. Your changes are saved on this device.",
        JsonException => "The server sent a response TheaterLog could not read.",
        ArgumentException or InvalidOperationException => error.Message,
        _ => "Something went wrong. Your saved visits are safe on this device."
    };

    private void Adopt(IdentityResult result, AccountStatus newStatus)
    {
        identity = result;
        api.Credential = result.Credential;
        scopeIdentityId = result.IdentityId;
        status = newStatus;
    }

    private async Task<IdentityResult?> LoadVaultAsync()
    {
        try { return await vault.LoadAsync(); }
        catch (Exception error) when (error is not StorageException)
        {
            throw new StorageException("TheaterLog could not read its secure credential. Nothing was erased; try again.", error);
        }
    }

    /// <summary>
    /// Handles a rejected credential. When this identity has a pending deletion the rejection means the server already
    /// deleted it, so the local deletion is finished instead. Returns true when the identity was deleted.
    /// </summary>
    private async Task<bool> RevokeAsync()
    {
        if (identity is { } current && pendingDeletionId == current.IdentityId)
        {
            try
            {
                await FinalizeDeletionAsync(current.IdentityId);
                return true;
            }
            catch (Exception)
            {
                /* The marker stays, so the next launch or 401 finishes the deletion. */
            }
        }
        status = AccountStatus.Revoked;
        try { await store.SetRevokedAsync(true); } catch (StorageException) { /* Re-detected on the next 401. */ }
        return false;
    }

    /// <summary>
    /// Idempotently removes a server-deleted identity from this device: the credential first, then its rows and the
    /// deletion marker in one transaction, so an interruption is completed by the next <see cref="InitializeAsync"/>.
    /// </summary>
    private async Task FinalizeDeletionAsync(string identityId)
    {
        Interlocked.Increment(ref generation);
        await vault.ClearAsync();
        await store.DeleteIdentityDataAsync(identityId);
        pendingDeletionId = null;
        identity = null;
        api.Credential = null;
        scopeIdentityId = null;
        status = AccountStatus.Onboarding;
        sync = SyncStatus.Initial with { IsOnline = sync.IsOnline };
    }

    /// <summary>Republishes committed state. Serialized so a slower reload never replaces a newer snapshot.</summary>
    private async Task PublishAsync()
    {
        SessionState next;
        await publishing.WaitAsync();
        try
        {
            next = await BuildStateAsync();
            Volatile.Write(ref state, next);
        }
        finally
        {
            publishing.Release();
        }
        StateChanged?.Invoke(this, next);
    }

    private async Task PublishSafelyAsync()
    {
        try { await PublishAsync(); }
        catch (StorageException error) { sync = sync with { LastError = error.Message }; }
    }

    private async Task<SessionState> BuildStateAsync()
    {
        var id = scopeIdentityId;
        var currentSync = sync;
        if (id is null)
            return SessionState.Empty with { Status = status, Sync = currentSync, IsDemo = IsDemo };
        var snapshot = await store.SnapshotAsync(id);
        var directory = snapshot.Scope.Directory;
        if (State.IdentityId != id || State.CircleRevision != directory.Revision)
        {
            feedPaging = new();
            sync = currentSync = sync with { FeedError = null };
            wishlistError = null;
            wishlistLoading = false;
        }
        var byViewing = snapshot.Outbox.ToLookup(m => m.ViewingId);
        var all = snapshot.Entries.Select(entry =>
        {
            var mutations = byViewing[entry.Value.Id].ToList();
            var entryStatus = mutations.Any(m => m.Status == MutationStatus.Conflict) ? EntryStatus.Conflict
                : mutations.Any(m => m.Status == MutationStatus.Blocked) ? EntryStatus.Blocked
                : mutations.Count > 0 ? EntryStatus.Pending : EntryStatus.Synced;
            var message = mutations.Select(m => m.Error).FirstOrDefault(e => e is not null);
            return new DiaryEntry(entry.Value, entry.Server, entryStatus, message, mutations.FirstOrDefault()?.MutationId);
        }).ToList();
        var orphans = await store.OrphansAsync(id);
        // SQLite deserializes fresh lists on every publication. Reuse unchanged lists so a sync status
        // notification doesn't recycle cards, lose scroll position or replace a reply being edited.
        var previous = State;
        var sameScope = previous.IdentityId == id && previous.CircleRevision == directory.Revision && previous.Status == status;
        var shared = status == AccountStatus.Active ? snapshot.Shared : new();
        var wishlistJson = snapshot.WishlistJson;
        var feedJson = snapshot.FeedJson;
        // Optimistic social actions are presentation-only until confirmed. Never persist a
        // speculative reaction or roll a stale failure back over a newer feed page.
        IReadOnlyList<FeedItem> feed = snapshot.Feed;
        if (sameScope && !hadPreview && publishedFeed.Count <= feedJson.Count &&
            publishedFeed.SequenceEqual(feedJson.Take(publishedFeed.Count)))
        {
            feed = publishedFeed.Count == feedJson.Count ? previous.Feed
                : [.. previous.Feed, .. snapshot.Feed.Skip(publishedFeed.Count)];
        }
        hadPreview = false;
        foreach (var (key, preview) in previews)
        {
            if (key.Identity != id || key.Revision != directory.Revision) continue;
            feed = feed.Select(item => item.IdentityId == key.Owner && item.Id == key.Visit ? preview(item) : item).ToList();
            hadPreview = true;
        }
        var next = new SessionState
        {
            Status = status,
            IdentityId = id,
            Group = snapshot.Scope.Group,
            Groups = directory.Groups,
            SupportsCircles = directory.SupportsCircles,
            NeedsSelection = directory.NeedsSelection,
            CircleRevision = directory.Revision,
            FeedLoaded = directory.Selected is { } selected && directory.Cursors.ContainsKey(selected),
            PendingWishlistCount = snapshot.PendingWishlistCount,
            Diary = all.Where(e => !e.Value.Deleted)
                .GroupBy(e => e.Value.ShareSetId ?? "\0" + e.Id, StringComparer.Ordinal).Select(Collapse)
                .OrderByDescending(e => e.Value.SeenDate).ThenByDescending(e => e.Value.UpdatedAt).ThenBy(e => e.Id, StringComparer.Ordinal)
                .ToList(),
            Attention = all.Where(e => e.Status is EntryStatus.Conflict or EntryStatus.Blocked)
                .OrderByDescending(e => e.Value.UpdatedAt).ToList(),
            Outbox = snapshot.Outbox,
            Movies = snapshot.Movies,
            Feed = feed,
            FeedHasMore = snapshot.Scope.FeedCursor is not null,
            Wishlist = snapshot.Wishlist,
            SharedWishlist = sameScope && publishedWishlist == wishlistJson ? previous.SharedWishlist : shared,
            Favorites = snapshot.Favorites,
            RecentResults = snapshot.RecentResults,
            OrphanedDiaries = orphans,
            Sync = currentSync,
            IsDemo = IsDemo
        };
        publishedFeed = feedJson;
        publishedWishlist = wishlistJson;
        if (!ReferenceEquals(next.Feed, previous.Feed)) TagItems(next.Feed, next);
        return next;
    }

    /// <summary>Linked copies of one log show as a single diary entry carrying the most urgent copy status.</summary>
    private static DiaryEntry Collapse(IEnumerable<DiaryEntry> group)
    {
        var copies = group.OrderByDescending(e => e.Value.UpdatedAt).ThenBy(e => e.Id, StringComparer.Ordinal).ToList();
        if (copies.Count == 1) return copies[0];
        var urgent = copies.MaxBy(e => e.Status switch
        {
            EntryStatus.Conflict => 3, EntryStatus.Blocked => 2, EntryStatus.Pending => 1, _ => 0
        })!;
        return copies[0] with { Status = urgent.Status, Message = urgent.Message, Copies = copies };
    }

    private sealed record ItemScope(string? IdentityId, long Revision);
    private sealed record PreviewKey(string Identity, long Revision, string Owner, string Visit, bool Comment);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<FeedItem, ItemScope> itemScopes = new();

    private void TagItems(IEnumerable<FeedItem> items, SessionState source)
    {
        var tag = new ItemScope(source.IdentityId, source.CircleRevision);
        foreach (var item in items) itemScopes.AddOrUpdate(item, tag);
    }

    private SessionState CheckItem(FeedItem item)
    {
        var current = State;
        if (itemScopes.TryGetValue(item, out var tag) &&
            (tag.IdentityId != current.IdentityId || tag.Revision != current.CircleRevision))
            throw new InvalidOperationException("The circle changed. Open this visit again.");
        return current;
    }

    private string RequireActive()
    {
        if (status != AccountStatus.Active || identity is null)
            throw new InvalidOperationException(status switch
            {
                AccountStatus.Revoked => "Recover your log with your recovery code to keep syncing. Local visits are kept.",
                AccountStatus.MissingCredential => "This device lost its secure credential. Recover your log with your recovery code.",
                _ => "Create or recover your log first."
            });
        return identity.IdentityId;
    }

    private string RequireScope() => scopeIdentityId ?? throw new InvalidOperationException("Create or recover your log first.");

    private void RequireNotDemo()
    {
        if (demo is not null) throw new InvalidOperationException(DemoBackend.AdministrationMessage);
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
