namespace TheaterLog;

public record PushDevice(PutPushDevice Input, string CredentialHash, DateTimeOffset? LogsSince,
    DateTimeOffset? WishlistSince, DateTimeOffset ExpiresAt, DateTimeOffset? RepliesSince = null,
    DateTimeOffset? ReactionsSince = null);
public record PushMember(string IdentityId, string MembershipId);
public record PushEvent(string Id, string GroupId, string MembershipId, string Kind, string SourceId,
    string? SourceVersion, DateTimeOffset CreatedAt, IReadOnlyList<PushMember> Recipients,
    IReadOnlyList<string> Completed, int Attempts, DateTimeOffset NextAttempt, DateTimeOffset LeaseUntil,
    string? ActorIdentityId = null, string? SourceOwnerId = null);

public static class PushEvents
{
    public static Write Enqueue(string identityId, string mutationId, GroupState group, string membershipId,
        string kind, string sourceId, string? sourceVersion, DateTimeOffset now) =>
        Create(mutationId, group, identityId, membershipId, kind, sourceId, sourceVersion, now);

    public static Write EnqueueReply(string ownerId, string actorId, string viewingId, string commentId,
        GroupState group, string membershipId, DateTimeOffset now)
    {
        var id = Security.Hash($"reply:{ownerId}:{viewingId}:{commentId}");
        return Create(id, group, actorId, membershipId, "reply", viewingId, commentId, now, ownerId);
    }

    public static Write EnqueueReaction(Membership owner, Membership actor, string viewingId, string reactionId,
        GroupState group, DateTimeOffset now) =>
        Create(reactionId, group, actor.IdentityId, actor.MembershipId, "reaction", viewingId, reactionId, now,
            owner.IdentityId, [new PushMember(owner.IdentityId, owner.MembershipId)]);

    private static Write Create(string id, GroupState group, string actorId, string membershipId,
        string kind, string sourceId, string? sourceVersion, DateTimeOffset now, string? sourceOwnerId = null,
        IReadOnlyList<PushMember>? recipients = null) =>
        Write.Put("pn_" + id, new PushEvent(id, group.Id, membershipId, kind, sourceId,
            sourceVersion, now, recipients ?? group.Members.Where(m => m.IdentityId != actorId)
                .Select(m => new PushMember(m.IdentityId, m.MembershipId)).ToArray(), [], 0, now, DateTimeOffset.MinValue,
            sourceOwnerId is null ? null : actorId, sourceOwnerId));
}

public sealed class PushService(IStore store, IPushSender sender, TimeProvider clock)
{
    public PushConfiguration Configuration() => new(sender.Enabled);
    public static string DevicePrefix(string identityId) => "pd_" + identityId + "_";
    public static string TokenHash(PutPushDevice input) => Security.Hash(input.Platform + ":" + input.Token);
    public static string ClaimKey(PutPushDevice input) => "pc_" + TokenHash(input);
    public static Write RetireIdentity(string identityId) => Write.Put("pr_" + identityId, true);

    public async Task<PushConfiguration> Register(IdentityState user, PutPushDevice input)
    {
        Validate(input);
        if (input.Platform == "apple") input = input with { Token = input.Token.ToLowerInvariant() };
        var enabled = input.HasEnabledAlerts();
        if (enabled && !sender.Enabled)
            throw new ApiException(503, "push_unavailable", "Circle notifications are not configured on this server.");
        await CleanupDevices(user.Id);
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var identity = await store.Get("directory", "i_" + user.Id) ?? throw ApiException.Unauthorized();
            if (identity.As<IdentityState>().CredentialHash != user.CredentialHash) throw ApiException.Unauthorized();
            var writes = new List<Write> { Write.Put(identity.Key, identity.As<IdentityState>(), identity.ETag) };
            if (enabled)
            {
                var group = await store.Get("directory", "g_" + input.GroupId) ?? throw ApiException.Forbidden();
                if (identity.As<IdentityState>().GroupId != input.GroupId ||
                    !group.As<GroupState>().Members.Any(m => m.IdentityId == user.Id && m.MembershipId == input.MembershipId))
                    throw ApiException.Forbidden();
                writes.Add(Write.Put(group.Key, group.As<GroupState>(), group.ETag));
            }
            var key = DevicePrefix(user.Id) + TokenHash(input);
            var row = await store.Get("directory", key);
            var claim = await store.Get("directory", ClaimKey(input));
            if (enabled)
            {
                if (row is null && (await store.Query("directory", DevicePrefix(user.Id), DevicePrefix(user.Id) + "~", 5)).Count >= 5)
                    throw ApiException.Conflict("Five devices are already registered. Disable notifications on an earlier device first.");
                var old = row?.As<PushDevice>();
                var sameScope = old?.CredentialHash == user.CredentialHash && old.Input.GroupId == input.GroupId &&
                    old.Input.MembershipId == input.MembershipId && old.ExpiresAt > clock.GetUtcNow() && claim?.As<string>() == key;
                var now = clock.GetUtcNow();
                var device = new PushDevice(input, user.CredentialHash,
                    input.Logs ? sameScope ? old?.LogsSince ?? now : now : null,
                    input.Wishlist ? sameScope ? old?.WishlistSince ?? now : now : null, now.AddDays(30),
                    input.Replies ? sameScope ? old?.RepliesSince ?? now : now : null,
                    input.Reactions ? sameScope ? old?.ReactionsSince ?? now : now : null);
                writes.Add(Write.Put(key, device, row?.ETag));
                writes.Add(Write.Put(ClaimKey(input), key, claim?.ETag));
            }
            else
            {
                if (row is not null) writes.Add(Write.Delete(row));
                if (claim is not null) writes.Add(Write.Delete(claim));
            }
            try { await store.Commit("directory", writes); return Configuration(); }
            catch (ApiException e) when (e.Status == 409) { }
        }
        throw ApiException.Conflict();
    }

    public async Task CleanupDevices(string identityId)
    {
        var identity = (await store.Get("directory", "i_" + identityId))?.As<IdentityState>();
        var group = identity?.GroupId is { } id ? (await store.Get("directory", "g_" + id))?.As<GroupState>() : null;
        var membership = group?.Members.SingleOrDefault(m => m.IdentityId == identityId)?.MembershipId;
        foreach (var row in await store.Query("directory", DevicePrefix(identityId), DevicePrefix(identityId) + "~", 5))
        {
            var device = row.As<PushDevice>();
            var claim = await store.Get("directory", ClaimKey(device.Input));
            if (device.ExpiresAt > clock.GetUtcNow() && device.CredentialHash == identity?.CredentialHash &&
                device.Input.GroupId == identity?.GroupId && device.Input.MembershipId == membership &&
                claim?.As<string>() == row.Key) continue;
            var writes = new List<Write> { Write.Delete(row) };
            if (claim?.As<string>() == row.Key) writes.Add(Write.Delete(claim));
            try { await store.Commit("directory", writes); }
            catch (ApiException e) when (e.Status == 409) { }
        }
    }

    public async Task CleanupDeletedDevices()
    {
        foreach (var marker in await store.Query("directory", "pr_", "pr`", 20))
        {
            await CleanupDevices(marker.Key[3..]);
            if ((await store.Query("directory", DevicePrefix(marker.Key[3..]), DevicePrefix(marker.Key[3..]) + "~", 1)).Count != 0) continue;
            try { await store.Commit("directory", [Write.Delete(marker)]); }
            catch (ApiException e) when (e.Status == 409) { }
        }
    }

    private static void Validate(PutPushDevice input)
    {
        if (input.Platform is not ("apple" or "fcmV1")) throw ApiException.Bad("Unsupported push platform.");
        if (string.IsNullOrEmpty(input.Token) || input.Token.Length > 4096 ||
            input.Token.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or ':')))
            throw ApiException.Bad("Invalid push token.");
        if (input.Platform == "apple" && (input.Token.Length != 64 || input.Token.Any(c => !Uri.IsHexDigit(c))))
            throw ApiException.Bad("Invalid APNs token.");
        if (input.HasEnabledAlerts())
        {
            Security.Uuid(input.GroupId ?? "");
            Security.Uuid(input.MembershipId ?? "");
        }
        else if (input.GroupId is not null || input.MembershipId is not null)
            throw ApiException.Bad("Disabled notifications must omit circle membership.");
    }
}
