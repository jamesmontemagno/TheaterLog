using System.Net;

namespace TheaterLog.Client;

public sealed partial class ClientSession
{
    public const int MaxReviewLength = 4000;
    public const int MaxLocationLength = 160;
    private const string MembershipChanged = "Your circle membership changed. Keep this visit privately or discard the change.";
    private static readonly TimeSpan IdleSyncInterval = TimeSpan.FromSeconds(30);
    private readonly Lock loopGate = new();
    private Task? syncLoop;
    private TaskCompletionSource wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int syncRequested;
    private bool foreground = true;
    private long lastPullGeneration = -1;

    /// <summary>
    /// Commits a visit locally with a queued mutation and requests a background sync. Returns the visit ID.
    /// Nothing is sent before the local commit succeeds.
    /// </summary>
    public async Task<string> SaveViewingAsync(ViewingInput input, string? editorDraftKey = null)
    {
        var identityId = RequireActive();
        var movie = input.Movie;
        if (movie.Id <= 0 || input.SeenDate.Year < 1900 || input.SeenDate > clock.GetUtcNow().AddDays(1))
            throw new ArgumentException("Choose a valid movie and viewing date.");
        if (input.RatingHalfStars is < 1 or > 10) throw new ArgumentException("Choose a rating between half a star and five stars.");
        if (input.Reaction is not null && !DiaryMath.Reactions.Contains(input.Reaction))
            throw new ArgumentException("Choose a valid reaction.");
        if (input.Review?.Length > MaxReviewLength || input.Location?.Length > MaxLocationLength)
            throw new ArgumentException("Reviews can contain 4,000 characters and venues 160 characters.");
        var current = State;
        var log = current.LogFor(input.ViewingId);
        var existing = log?.Copies.FirstOrDefault(c => c.Id == input.ViewingId);
        IReadOnlyList<VisitAudience> targets;
        if (input.Audiences is { } chosen)
        {
            targets = chosen.DistinctBy(a => (a.GroupId, a.MembershipId)).ToList();
            foreach (var displayed in targets)
            {
                var group = current.Groups.FirstOrDefault(g => g.Id == displayed.GroupId && g.MembershipId == displayed.MembershipId);
                if (displayed.IdentityId != identityId || group is null || displayed != current.AudienceFor(group, log))
                    throw new InvalidOperationException("The audience changed. Review sharing before saving.");
            }
        }
        else
        {
            var audience = current.AudienceFor(existing?.Value);
            if (input.Audience is { } displayed && (displayed.IdentityId != identityId || input.Share && displayed != audience))
                throw new InvalidOperationException("The audience changed. Review sharing before saving.");
            if (input.Share && audience.GroupId is null) throw new InvalidOperationException("Choose a circle before sharing.");
            var destinations = current.Destinations(log);
            targets = !input.Share ? [] : destinations.Count > 1 ? destinations.Select(g => current.AudienceFor(g, log)).ToList() : [audience];
        }
        var copies = log?.Copies ?? [];
        CheckCopySet(copies, input.CopyBaseVersions);
        var plan = PlanCopies(input.ViewingId ?? Guid.NewGuid().ToString(), copies.Select(c => c.Value).ToList(), targets);
        var shareSetId = log?.Copies.Select(c => c.Value.ShareSetId).FirstOrDefault(s => s is not null) ??
            (plan.Saves.Count > 1 ? Guid.NewGuid().ToString() : null);
        string? BaseFor(string id) => input.CopyBaseVersions is { } versions ? versions.GetValueOrDefault(id) :
            id == input.ViewingId ? input.BaseVersion : null;
        var saves = plan.Saves.Select(save => (new Viewing(save.Id, movie.Id, input.SeenDate.ToUniversalTime(),
            input.RatingHalfStars, input.Reaction, Clean(input.Review), Clean(input.Location), save.Target?.GroupId,
            save.Target?.MembershipId, "", clock.GetUtcNow(), false, shareSetId), BaseFor(save.Id))).ToList();
        await store.SaveLogAsync(identityId, saves, plan.Deletes.Select(id => (id, BaseFor(id))).ToList(), movie, targets, editorDraftKey);
        await PublishAsync();
        RequestSync();
        return plan.PrimaryId;
    }

    private static void CheckCopySet(IReadOnlyList<DiaryEntry> copies, IReadOnlyDictionary<string, string?>? baseVersions)
    {
        if (baseVersions is not null && (copies.Count != baseVersions.Count || copies.Any(c => !baseVersions.ContainsKey(c.Id))))
            throw new InvalidOperationException("The copies of this visit changed. Reopen it before making further changes.");
    }

    internal sealed record CopyPlan(string PrimaryId, IReadOnlyList<(string Id, VisitAudience? Target)> Saves, IReadOnlyList<string> Deletes);

    /// <summary>
    /// Maps the chosen circles onto a log's copies: copies already shared with a chosen circle keep it, leftover copies
    /// (primary first) are reused for newly chosen circles, extra circles get new copies and unused copies are deleted.
    /// With no circles chosen, one copy stays as a private visit.
    /// </summary>
    internal static CopyPlan PlanCopies(string primaryId, IReadOnlyList<Viewing> copies, IReadOnlyList<VisitAudience> targets)
    {
        var remaining = copies.OrderBy(c => c.Id == primaryId ? 0 : 1).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
        var saves = new List<(string Id, VisitAudience? Target)>();
        var unassigned = new List<VisitAudience>();
        foreach (var target in targets)
        {
            var match = remaining.FirstOrDefault(c => c.GroupId == target.GroupId && c.MembershipId == target.MembershipId);
            if (match is null) { unassigned.Add(target); continue; }
            saves.Add((match.Id, target));
            remaining.Remove(match);
        }
        var primaryFree = copies.Count == 0;
        foreach (var target in unassigned)
        {
            string id;
            if (remaining.Count > 0) { id = remaining[0].Id; remaining.RemoveAt(0); }
            else if (primaryFree) { id = primaryId; primaryFree = false; }
            else id = Guid.NewGuid().ToString();
            saves.Add((id, target));
        }
        if (saves.Count == 0)
        {
            var keep = remaining.Count > 0 ? remaining[0].Id : primaryId;
            remaining.RemoveAll(c => c.Id == keep);
            saves.Add((keep, null));
        }
        var primary = saves.Any(s => s.Id == primaryId) ? primaryId : saves[0].Id;
        return new(primary, saves, remaining.Select(c => c.Id).ToList());
    }

    /// <summary>Deletes a visit and every linked copy shared with other circles. Unsent copies disappear locally; synced ones queue a server delete.</summary>
    public async Task DeleteViewingAsync(string viewingId, IReadOnlyDictionary<string, string?>? copyBaseVersions = null)
    {
        var identityId = RequireActive();
        var log = State.LogFor(viewingId)?.Copies ?? [];
        CheckCopySet(log, copyBaseVersions);
        var copies = log.Select(c => c.Id).ToList();
        if (!copies.Contains(viewingId)) copies.Add(viewingId);
        var queued = await store.DeleteDraftsAsync(identityId, copies, copyBaseVersions);
        await PublishAsync();
        if (queued) RequestSync();
    }

    /// <summary>
    /// Resolves a conflicted or blocked visit. Keeping local changes saves them privately (a visit deleted elsewhere is kept
    /// as a new private visit); discarding restores the server copy.
    /// </summary>
    public async Task ResolveAsync(string viewingId, bool keepLocal)
    {
        var identityId = RequireActive();
        await operation.WaitAsync();
        try
        {
            var entry = await store.EntryAsync(identityId, viewingId);
            var prepared = (await store.OutboxAsync(identityId)).Any(m => m.ViewingId == viewingId && m.Prepared);
            var confirmedAbsent = Interlocked.Read(ref lastPullGeneration) == Interlocked.Read(ref generation);
            // A prepared request may have reached the server; only a completed pull can prove it did not.
            if (keepLocal && entry is { Server: null } && prepared && !confirmedAbsent)
                throw new InvalidOperationException("Reconnect and sync first to check whether this request reached the server.");
            await store.ResolveAsync(identityId, viewingId, keepLocal);
        }
        finally
        {
            operation.Release();
        }
        await PublishAsync();
        RequestSync();
    }

    /// <summary>Clears retry backoff and syncs now.</summary>
    public async Task RetryNowAsync(CancellationToken cancellation = default)
    {
        var identityId = RequireActive();
        await store.ResetBackoffAsync(identityId);
        await SyncAsync(cancellation);
    }

    /// <summary>
    /// Runs one complete sync: identity check, group adoption, pull, ordered outbox drain, pull, then a best-effort feed
    /// refresh. Only an explicit Watched refresh replaces pages the user is reading.
    /// Throws on failure after recording it in <see cref="SyncStatus"/>.
    /// </summary>
    public async Task SyncAsync(CancellationToken cancellation = default, bool refreshWatched = false)
    {
        RequireActive();
        await operation.WaitAsync(cancellation);
        try
        {
            var identityId = RequireActive();
            var epoch = Interlocked.Read(ref generation);
            sync = sync with { IsSyncing = true };
            await PublishSafelyAsync();
            try
            {
                await RefreshDirectoryAsync(identityId, epoch, cancellation);
                if (pendingDeletionId == identityId)
                {
                    // The identity still authenticates, so the unconfirmed deletion never reached the server.
                    await store.CancelDeletionAsync();
                    pendingDeletionId = null;
                }
                foreach (var group in State.Groups)
                    await DrainWishlistAsync(identityId, group, epoch, cancellation);
                Interlocked.Exchange(ref lastPullGeneration, -1);
                await PullAsync(identityId, epoch, cancellation);
                Interlocked.Exchange(ref lastPullGeneration, epoch);
                if (await DrainAsync(identityId, epoch, cancellation))
                    await PullAsync(identityId, epoch, cancellation);
                sync = sync with { LastSyncedAt = clock.GetUtcNow(), LastError = null, IsOnline = true };
                await PublishAsync();
                var selection = State;
                if (selection.Group is { } active)
                {
                    try
                    {
                        var refreshed = await RefreshFeedCoreAsync(identityId, active, epoch, selection.CircleRevision, cancellation,
                            automatic: !refreshWatched);
                        if (!SameSelection(selection)) return;
                        await RefreshWishlistCoreAsync(identityId, active, epoch, selection.CircleRevision, false, cancellation);
                        if (!SameSelection(selection)) return;
                        if (refreshed) sync = sync with { FeedError = null };
                    }
                    catch (Exception error) when (error is not OperationCanceledException || !cancellation.IsCancellationRequested)
                    {
                        if (!SameSelection(selection) || error is OperationCanceledException) return;
                        if (error is ApiException { Status: HttpStatusCode.Unauthorized }) throw;
                        sync = sync with { FeedError = Describe(error) };
                    }
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !cancellation.IsCancellationRequested)
            {
                Interlocked.Exchange(ref lastPullGeneration, -1);
                // A rejected credential with a pending deletion completes that deletion; nothing is left to report.
                if (error is ApiException { Status: HttpStatusCode.Unauthorized } && await RevokeAsync()) return;
                sync = sync with
                {
                    LastError = Describe(error),
                    IsOnline = error is HttpRequestException ? false : sync.IsOnline
                };
                throw;
            }
            finally
            {
                sync = sync with { IsSyncing = false };
            }
        }
        finally
        {
            operation.Release();
            await PublishSafelyAsync();
        }
    }

    /// <summary>Requests a coalesced background sync. Safe to call from any thread at any time.</summary>
    public void RequestSync()
    {
        if (!AutomaticSync || status != AccountStatus.Active || lifetime.IsCancellationRequested) return;
        Interlocked.Exchange(ref syncRequested, 1);
        lock (loopGate)
        {
            if (syncLoop is null || syncLoop.IsCompleted) syncLoop = Task.Run(SyncLoopAsync);
            else wake.TrySetResult();
        }
    }

    /// <summary>Stops periodic sync while the app is in the background; resuming syncs immediately.</summary>
    public void SetForeground(bool isForeground)
    {
        foreground = isForeground;
        if (isForeground) RequestSync();
        else lock (loopGate) wake.TrySetResult();
    }

    private async Task SyncLoopAsync()
    {
        var failures = 0;
        while (!lifetime.IsCancellationRequested && foreground && status == AccountStatus.Active)
        {
            Interlocked.Exchange(ref syncRequested, 0);
            TimeSpan delay;
            try
            {
                await SyncAsync(lifetime.Token);
                failures = 0;
                await HydrateSafelyAsync(lifetime.Token);
                delay = NextQueuedDelay();
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                if (status != AccountStatus.Active) return;
                failures++;
                delay = OutboxItem.RetryDelay(failures);
                if (!sync.IsOnline) delay = IdleSyncInterval;
            }
            if (Volatile.Read(ref syncRequested) == 1) delay = TimeSpan.FromMilliseconds(300);
            Task signal;
            lock (loopGate)
            {
                if (wake.Task.IsCompleted) wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                signal = wake.Task;
            }
            if (Volatile.Read(ref syncRequested) == 1) delay = TimeSpan.Zero;
            try
            {
                await Task.WhenAny(Task.Delay(delay, clock, lifetime.Token), signal);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private TimeSpan NextQueuedDelay()
    {
        var now = clock.GetUtcNow();
        var next = State.Outbox.Where(m => m.Status == MutationStatus.Queued).Select(m => m.NextAttemptAt)
            .DefaultIfEmpty(now + IdleSyncInterval).Min();
        var delay = next - now;
        return delay < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : delay > IdleSyncInterval ? IdleSyncInterval : delay;
    }

    private async Task PullAsync(string identityId, long epoch, CancellationToken cancellation)
    {
        var cursor = (await store.ScopeAsync(identityId)).SyncCursor;
        var restarted = false;
        while (true)
        {
            var path = "sync?limit=100";
            if (cursor is not null) path += "&cursor=" + Uri.EscapeDataString(cursor);
            SyncPage page;
            try
            {
                page = await api.GetAsync(path, ClientJson.Default.SyncPage, cancellation);
            }
            catch (ApiException error) when (error.Status == HttpStatusCode.BadRequest && cursor is not null && !restarted)
            {
                // The server no longer recognizes the cursor (for example after a restore); replay from the beginning.
                cursor = null;
                restarted = true;
                continue;
            }
            Guard(epoch);
            await store.ApplySyncPageAsync(identityId, page);
            cursor = page.NextCursor;
            if (!page.HasMore) return;
        }
    }

    /// <summary>Sends queued mutations in order. Returns true when at least one was acknowledged.</summary>
    private async Task<bool> DrainAsync(string identityId, long epoch, CancellationToken cancellation)
    {
        var acknowledged = false;
        var waiting = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in await store.OutboxAsync(identityId))
        {
            if (waiting.Contains(item.ViewingId)) continue;
            var now = clock.GetUtcNow();
            if (item.Status != MutationStatus.Queued || item.NextAttemptAt > now)
            {
                waiting.Add(item.ViewingId);
                continue;
            }
            if (!item.Shares(null) && !State.Groups.Any(item.Shares))
            {
                await store.UpdateMutationAsync(identityId, item with { Status = MutationStatus.Blocked, Error = MembershipChanged });
                waiting.Add(item.ViewingId);
                continue;
            }
            var current = item;
            if (!item.Prepared)
            {
                var entry = await store.EntryAsync(identityId, item.ViewingId);
                var write = item.Write;
                if (write.ExpectedVersion is null && entry?.Server is { Version.Length: > 0 } server)
                    write = write with { ExpectedVersion = server.Version };
                current = item with { Write = write, Prepared = true };
                // The exact request is committed before it can reach the network, so a lost response replays identically.
                await store.UpdateMutationAsync(identityId, current);
            }
            if (current.IsDelete && current.Write.ExpectedVersion is null)
            {
                await store.ForgetUnsentAsync(identityId, current.MutationId);
                continue;
            }
            Guard(epoch);
            var path = "viewings/" + Uri.EscapeDataString(current.ViewingId);
            try
            {
                var result = current.IsDelete
                    ? await api.DeleteAsync(path, new DeleteViewing(current.Write.ExpectedVersion!, current.MutationId),
                        ClientJson.Default.DeleteViewing, ClientJson.Default.Viewing, cancellation)
                    : await api.PutAsync(path, current.Write, ClientJson.Default.PutViewing, ClientJson.Default.Viewing, cancellation);
                Guard(epoch);
                await store.AcknowledgeAsync(identityId, current.MutationId, result);
                acknowledged = true;
            }
            catch (ApiException error) when (error.Status == HttpStatusCode.Conflict)
            {
                await store.UpdateMutationAsync(identityId, current with { Status = MutationStatus.Conflict, Error = error.Message });
                waiting.Add(current.ViewingId);
            }
            catch (ApiException error) when (error.Status is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden
                or HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity)
            {
                var message = error.Status == HttpStatusCode.Forbidden ? MembershipChanged : error.Message;
                await store.UpdateMutationAsync(identityId, current with { Status = MutationStatus.Blocked, Error = message });
                if (error.Status == HttpStatusCode.Forbidden) await RefreshDirectoryAsync(identityId, epoch, cancellation);
                waiting.Add(current.ViewingId);
            }
            catch (Exception error) when (error is not OperationCanceledException && error is not ApiException { Status: HttpStatusCode.Unauthorized })
            {
                var attempts = current.Attempts + 1;
                await store.UpdateMutationAsync(identityId, current with
                {
                    Attempts = attempts, LastAttemptAt = now, NextAttemptAt = now + OutboxItem.RetryDelay(attempts),
                    Error = Describe(error)
                });
                throw;
            }
        }
        return acknowledged;
    }

    private void Guard(long epoch)
    {
        if (Interlocked.Read(ref generation) != epoch)
            throw new OperationCanceledException("The account changed while syncing.");
    }

    private readonly SemaphoreSlim directoryReads = new(1, 1);

    private async Task RefreshDirectoryAsync(string id, long epoch, CancellationToken cancellation)
    {
        await directoryReads.WaitAsync(cancellation);
        try
        {
            Guard(epoch);
            var me = await api.GetAsync("me", ClientJson.Default.Me, cancellation);
            Guard(epoch);
            if (id != me.IdentityId) throw new ApiException(HttpStatusCode.Unauthorized, "identity_changed", "Recover your diary to continue.");
            await store.ReconcileAsync(me);
            await PublishAsync();
        }
        finally { directoryReads.Release(); }
    }

    private bool SameSelection(SessionState expected) => expected.IdentityId == State.IdentityId &&
        expected.CircleRevision == State.CircleRevision && State.CanEdit;

    private void GuardSelection(SessionState expected)
    {
        if (!SameSelection(expected)) throw new OperationCanceledException("Your circle changed.");
    }
}
