using Microsoft.Azure.Functions.Worker;

namespace TheaterLog;

public sealed class PushWorker(IStore store, IPushSender sender, PushService devices, TimeProvider clock, IAppEvents? events = null)
{
    [Function("DeliverCircleNotifications")]
    public async Task Run([TimerTrigger("0 * * * * *")] TimerInfo timer)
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
            if (pending.CreatedAt.AddHours(24) <= now || !await SourceLive(identityId, pending))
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
            foreach (var recipient in pending.Recipients)
            {
                foreach (var deviceRow in await store.Query("directory", PushService.DevicePrefix(recipient.IdentityId),
                    PushService.DevicePrefix(recipient.IdentityId) + "~", 5))
                {
                    if (pending.Completed.Contains(deviceRow.Key)) continue;
                    if (!await Eligible(identityId, pending, recipient, deviceRow)) continue;
                    if (sends == maxSends) { exhausted = true; break; }
                    sends++;
                    try
                    {
                        await sender.Send(deviceRow.As<PushDevice>().Input, pending);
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

    private async Task<bool> Eligible(string partitionIdentityId, PushEvent pending, PushMember recipient, Stored row)
    {
        var device = row.As<PushDevice>();
        var since = pending.Kind switch
        {
            "log" => device.LogsSince,
            "wishlist" => device.WishlistSince,
            "reply" => device.RepliesSince,
            _ => null
        };
        if (since is null || since > pending.CreatedAt || device.ExpiresAt <= clock.GetUtcNow() ||
            device.Input.GroupId != pending.GroupId || device.Input.MembershipId != recipient.MembershipId) return false;
        var identity = (await store.Get("directory", "i_" + recipient.IdentityId))?.As<IdentityState>();
        if (identity?.GroupId != pending.GroupId || identity.CredentialHash != device.CredentialHash) return false;
        if ((await store.Get("directory", PushService.ClaimKey(device.Input)))?.As<string>() != row.Key) return false;
        // Re-read consent immediately before the send; stale query candidates never restore opt-out.
        if ((await store.Get("directory", row.Key))?.ETag != row.ETag) return false;
        var group = (await store.Get("directory", "g_" + pending.GroupId))?.As<GroupState>();
        var eventActorId = pending.ActorIdentityId ?? partitionIdentityId;
        return group?.Members.Any(m => m.IdentityId == recipient.IdentityId && m.MembershipId == recipient.MembershipId) == true &&
            group.Members.Any(m => m.IdentityId == eventActorId && m.MembershipId == pending.MembershipId) &&
            await SourceLive(partitionIdentityId, pending) && pending.CreatedAt.AddHours(24) > clock.GetUtcNow() &&
            device.ExpiresAt > clock.GetUtcNow();
    }

    private async Task<bool> SourceLive(string partitionIdentityId, PushEvent pending)
    {
        var actorId = pending.ActorIdentityId ?? partitionIdentityId;
        if ((await store.Get("directory", "i_" + actorId))?.As<IdentityState>().GroupId != pending.GroupId) return false;
        var group = (await store.Get("directory", "g_" + pending.GroupId))?.As<GroupState>();
        if (group?.Members.Any(m => m.IdentityId == actorId && m.MembershipId == pending.MembershipId) != true) return false;
        if (pending.Kind == "log")
        {
            var viewing = (await store.Get(actorId, "v_" + pending.SourceId))?.As<Viewing>();
            return viewing is { Deleted: false } && viewing.GroupId == pending.GroupId && viewing.MembershipId == pending.MembershipId;
        }
        if (pending.Kind == "wishlist")
        {
            var state = (await store.Get(actorId, WishlistService.Prefix(pending.GroupId, pending.MembershipId) +
                "s_" + pending.SourceId))?.As<WishlistState>();
            return state?.Shared == true && (await store.Get(actorId,
                WishlistService.Prefix(pending.GroupId, pending.MembershipId) + "n_" + pending.SourceId))?.As<string>() == pending.SourceVersion;
        }
        if (pending.Kind != "reply" || pending.SourceVersion is null ||
            pending.SourceOwnerId != partitionIdentityId) return false;
        var owner = group.Members.FirstOrDefault(m => m.IdentityId == partitionIdentityId);
        var ownerViewing = (await store.Get(partitionIdentityId, "v_" + pending.SourceId))?.As<Viewing>();
        if (owner is null || ownerViewing is not { Deleted: false } || ownerViewing.GroupId != pending.GroupId ||
            ownerViewing.MembershipId != owner.MembershipId) return false;
        var comment = (await store.Get(partitionIdentityId,
            DiaryService.CommentPrefix(pending.SourceId) + pending.SourceVersion))?.As<LogComment>();
        return comment is not null && comment.AuthorIdentityId == actorId &&
            comment.AuthorMembershipId == pending.MembershipId && comment.GroupId == pending.GroupId &&
            comment.OwnerMembershipId == owner.MembershipId;
    }

    private async Task Remove(string identityId, Stored row)
    {
        try { await store.Commit(identityId, [Write.Delete(row)]); }
        catch (ApiException e) when (e.Status == 409) { }
    }
}
