using System.Text;
using Microsoft.Azure.Functions.Worker;

namespace TheaterLog;

public sealed class PushWorker(IStore store, IPushSender sender, PushService devices, TimeProvider clock, IMovies movies,
    IAppEvents? events = null)
{
    private sealed record Source(int MovieId, string ActorName, string? OwnerName = null, string? ReactionEmoji = null);

    [Function("DeliverCircleNotifications")]
    public async Task Run([TimerTrigger("0 */5 * * * *")] TimerInfo timer)
    {
        await devices.CleanupDeletedDevices();
        var cursor = await store.Get("maintenance", "pushCursor");
        var after = cursor?.As<string>() ?? "";
        var identities = await store.Query("directory", after.Length == 0 ? "i_" : after + "!", "i`", 25);
        var remaining = 20;
        foreach (var identity in identities)
        {
            var id = identity.As<IdentityState>().Id;
            await devices.CleanupDevices(id);
            remaining -= await Deliver(id, remaining);
            after = identity.Key;
            if (remaining == 0) break;
        }
        if (identities.Count == 0) after = "";
        try { await store.Commit("maintenance", [Write.Put("pushCursor", after, cursor?.ETag)]); }
        catch (ApiException e) when (e.Status == 409) { }
    }

    public async Task<int> Deliver(string identityId, int maxSends = 20)
    {
        var sends = 0;
        foreach (var candidate in await store.Query(identityId, "pn_", "pn`", 5))
        {
            if (sends >= maxSends) break;
            var pending = candidate.As<PushEvent>();
            var now = clock.GetUtcNow();
            if (pending.NextAttempt > now || pending.LeaseUntil > now) continue;
            var row = candidate;
            if (pending.CreatedAt.AddHours(24) <= now || await ReadLiveSource(identityId, pending) is null)
            {
                await Remove(identityId, row);
                events?.Request("notifications.delivery", 410);
                continue;
            }
            if (!sender.Enabled) continue;
            pending = pending with { LeaseUntil = now.AddMinutes(3) };
            try { await store.Commit(identityId, [Write.Put(row.Key, pending, row.ETag)]); }
            catch (ApiException e) when (e.Status == 409) { continue; }
            row = await store.Get(identityId, row.Key);
            if (row is null) continue; // Identity deletion also removes its outbox.
            var retry = false;
            var exhausted = false;
            (int Id, string Title)? movie = null;
            foreach (var recipient in pending.Recipients)
            {
                foreach (var deviceRow in await store.Query("directory", PushService.DevicePrefix(recipient.IdentityId),
                    PushService.DevicePrefix(recipient.IdentityId) + "~", 5))
                {
                    if (pending.Completed.Contains(deviceRow.Key)) continue;
                    var (source, registrationChanged) = await EligibleSource(identityId, pending, recipient, deviceRow);
                    retry |= registrationChanged;
                    if (source is null) continue;
                    if (sends == maxSends) { exhausted = true; break; }
                    if (movie is not { } resolved || resolved.Id != source.MovieId)
                    {
                        movie = resolved = (source.MovieId, await LookupTitle(source.MovieId));
                        // Metadata lookup can outlast consent or the shared activity.
                        (source, registrationChanged) = await EligibleSource(identityId, pending, recipient, deviceRow);
                        retry |= registrationChanged;
                        if (source is null) continue;
                        if (source.MovieId != resolved.Id) { retry = true; continue; }
                    }
                    var movieTitle = resolved.Title;
                    var body = pending.Kind switch
                    {
                        "log" => $"{source.ActorName} just logged {movieTitle}.",
                        "wishlist" => $"{source.ActorName} added {movieTitle} to your circle wishlist.",
                        "reaction" => $"{source.ActorName} reacted {source.ReactionEmoji} to your log for {movieTitle}.",
                        "reply" when recipient.IdentityId == pending.SourceOwnerId =>
                            $"{source.ActorName} replied to your log for {movieTitle}.",
                        "reply" => $"{source.ActorName} replied to {source.OwnerName}'s log for {movieTitle}.",
                        _ => throw new InvalidOperationException("Unknown notification kind.")
                    };
                    sends++;
                    try
                    {
                        var target = deviceRow.As<PushDevice>().Input with
                            { GroupId = pending.GroupId, MembershipId = recipient.MembershipId };
                        await sender.Send(target, pending, body);
                        events?.Request("notifications.delivery", 202);
                    }
                    catch (Exception e) when (e is PushDeliveryException or HttpRequestException or TaskCanceledException)
                    {
                        // Never emit provider responses/exceptions: they can contain tokens and credentials.
                        events?.Request("notifications.delivery", 503);
                        retry = true;
                        continue;
                    }
                    pending = pending with { Completed = pending.Completed.Append(deviceRow.Key).ToArray() };
                    await store.Commit(identityId, [Write.Put(row.Key, pending, row.ETag)]);
                    row = await store.Get(identityId, row.Key);
                    if (row is null) return sends;
                }
                if (exhausted) break;
            }
            if (!retry && !exhausted)
            {
                await Remove(identityId, row);
                events?.Request("notifications.delivery", 204);
            }
            else
            {
                pending = pending with
                {
                    Attempts = pending.Attempts + 1,
                    NextAttempt = clock.GetUtcNow().AddMinutes(exhausted ? 1 : Math.Min(60, Math.Pow(2, Math.Min(pending.Attempts, 6)))),
                    LeaseUntil = DateTimeOffset.MinValue
                };
                await store.Commit(identityId, [Write.Put(row.Key, pending, row.ETag)]);
            }
        }
        return sends;
    }

    private async Task<string> LookupTitle(int movieId)
    {
        try
        {
            var title = (await movies.Get(movieId)).Title.Trim();
            if (title.Length == 0)
            {
                events?.Request("notifications.movie_metadata", 503);
                return "a movie";
            }
            const int maxTitleRunes = 140;
            var runes = title.EnumerateRunes().Take(maxTitleRunes + 1).ToArray();
            return runes.Length <= maxTitleRunes
                ? title
                : string.Concat(runes.Take(maxTitleRunes).Select(rune => rune.ToString())) + "...";
        }
        catch (ApiException e) when (e.Status is 404 or 429 or 503)
        {
            events?.Request("notifications.movie_metadata", e.Status);
            return "a movie";
        }
    }

    private async Task<(Source? Source, bool RegistrationChanged)> EligibleSource(
        string partitionIdentityId, PushEvent pending, PushMember recipient, Stored row)
    {
        var device = row.As<PushDevice>();
        var consent = device.ActiveConsents().FirstOrDefault(c =>
            c.GroupId == pending.GroupId && c.MembershipId == recipient.MembershipId);
        if (consent is null) return (null, false);
        var since = pending.Kind switch
        {
            "log" => consent.LogsSince,
            "wishlist" => consent.WishlistSince,
            "reply" => consent.RepliesSince,
            "reaction" => consent.ReactionsSince,
            _ => null
        };
        if (since is null || since > pending.CreatedAt || device.ExpiresAt <= clock.GetUtcNow()) return (null, false);
        var identity = (await store.Get("directory", "i_" + recipient.IdentityId))?.As<IdentityState>();
        if (identity?.HasMembership(pending.GroupId, recipient.MembershipId) != true ||
            identity.CredentialHash != device.CredentialHash) return (null, false);
        if ((await store.Get("directory", PushService.ClaimKey(device.Input)))?.As<string>() != row.Key) return (null, false);
        var source = await ReadLiveSource(partitionIdentityId, pending, recipient);
        if (source is null) return (null, false);
        // A refresh can change the row without revoking consent. Retry with a fresh registration, never the stale one.
        var current = await store.Get("directory", row.Key);
        if (current is null || pending.CreatedAt.AddHours(24) <= clock.GetUtcNow()) return (null, false);
        if (current.ETag != row.ETag) return (null, true);
        return device.ExpiresAt > clock.GetUtcNow() ? (source, false) : (null, false);
    }

    private async Task<Source?> ReadLiveSource(string partitionIdentityId, PushEvent pending, PushMember? recipient = null)
    {
        var actorId = pending.ActorIdentityId ?? partitionIdentityId;
        var identity = (await store.Get("directory", "i_" + actorId))?.As<IdentityState>();
        if (identity?.HasMembership(pending.GroupId, pending.MembershipId) != true) return null;
        var group = (await store.Get("directory", "g_" + pending.GroupId))?.As<GroupState>();
        if (group is null || (recipient is not null &&
            !group.Members.Any(m => m.IdentityId == recipient.IdentityId && m.MembershipId == recipient.MembershipId))) return null;
        var actor = group.Members.FirstOrDefault(m => m.IdentityId == actorId && m.MembershipId == pending.MembershipId);
        if (actor is null) return null;
        if (pending.Kind == "log")
        {
            var viewing = (await store.Get(actorId, "v_" + pending.SourceId))?.As<Viewing>();
            return viewing is { Deleted: false } && viewing.GroupId == pending.GroupId && viewing.MembershipId == pending.MembershipId
                ? new(viewing.MovieId, actor.DisplayName) : null;
        }
        if (pending.Kind == "wishlist")
        {
            var state = (await store.Get(actorId, WishlistService.Prefix(pending.GroupId, pending.MembershipId) +
                "s_" + pending.SourceId))?.As<WishlistState>();
            return state?.Shared == true && (await store.Get(actorId,
                WishlistService.Prefix(pending.GroupId, pending.MembershipId) + "n_" + pending.SourceId))?.As<string>() == pending.SourceVersion
                ? new(state.MovieId, actor.DisplayName) : null;
        }
        if (pending.Kind is not ("reply" or "reaction") || pending.SourceVersion is null ||
            pending.SourceOwnerId != partitionIdentityId) return null;
        var owner = group.Members.FirstOrDefault(m => m.IdentityId == partitionIdentityId);
        var ownerViewing = (await store.Get(partitionIdentityId, "v_" + pending.SourceId))?.As<Viewing>();
        if (owner is null || ownerViewing is not { Deleted: false } || ownerViewing.GroupId != pending.GroupId ||
            ownerViewing.MembershipId != owner.MembershipId) return null;
        if (pending.Kind == "reaction")
        {
            if (recipient is not null && recipient.IdentityId != owner.IdentityId) return null;
            var reaction = (await store.Get(partitionIdentityId,
                DiaryService.ReactionPrefix(pending.SourceId) + actorId))?.As<LogReaction>();
            return reaction is not null && reaction.InstanceId == pending.SourceVersion &&
                reaction.ReactorIdentityId == actorId && reaction.ReactorMembershipId == pending.MembershipId &&
                reaction.GroupId == pending.GroupId && reaction.OwnerMembershipId == owner.MembershipId &&
                ReactionKinds.All.Contains(reaction.Kind)
                ? new(ownerViewing.MovieId, actor.DisplayName, ReactionEmoji: ReactionKinds.Emoji(reaction.Kind)) : null;
        }
        var comment = (await store.Get(partitionIdentityId,
            DiaryService.CommentPrefix(pending.SourceId) + pending.SourceVersion))?.As<LogComment>();
        return comment is not null && comment.AuthorIdentityId == actorId &&
            comment.AuthorMembershipId == pending.MembershipId && comment.GroupId == pending.GroupId &&
            comment.OwnerMembershipId == owner.MembershipId
            ? new(ownerViewing.MovieId, actor.DisplayName, owner.DisplayName) : null;
    }

    private async Task Remove(string identityId, Stored row)
    {
        try { await store.Commit(identityId, [Write.Delete(row)]); }
        catch (ApiException e) when (e.Status == 409) { }
    }
}
