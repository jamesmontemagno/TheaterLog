namespace TheaterLog;

public sealed class DirectoryService(IStore store, Throttle throttle, InviteCodes invites)
{
    public const int MemberLimit = 20;
    public const int CircleLimit = 5;
    private const string Partition = "directory";

    public Task<IdentityResult> CreateIdentity() => CreateIdentity(automatedTest: false);

    internal async Task<IdentityResult> CreateIdentity(bool automatedTest)
    {
        await throttle.Check("identity", "global", 30);
        var id = Security.Id();
        var result = Credentials(id);
        await store.Commit(Partition, [Write.Put("i_" + id,
            new IdentityState(id, Security.Hash(result.Credential), Security.Hash(result.RecoveryCode), null, [])
            {
                AutomatedTest = automatedTest
            })]);
        return result;
    }

    public async Task<IdentityResult> Recover(string recoveryCode)
    {
        await throttle.Check("recover", "global", 60);
        var id = Security.TokenId(recoveryCode);
        var row = await store.Get(Partition, "i_" + id);
        if (row is null || !Security.Verify(recoveryCode, row.As<IdentityState>().RecoveryHash)) throw ApiException.Unauthorized();
        var result = Credentials(id);
        var updated = row.As<IdentityState>() with { CredentialHash = Security.Hash(result.Credential), RecoveryHash = Security.Hash(result.RecoveryCode) };
        await store.Commit(Partition, [Write.Put(row.Key, updated, row.ETag)]);
        return result;
    }

    public async Task<IdentityState> Authenticate(string? authorization)
    {
        if (authorization is null || !authorization.StartsWith("Bearer ", StringComparison.Ordinal)) throw ApiException.Unauthorized();
        var token = authorization[7..];
        var id = Security.TokenId(token);
        var state = (await store.Get(Partition, "i_" + id))?.As<IdentityState>();
        if (state is null || !Security.Verify(token, state.CredentialHash)) throw ApiException.Unauthorized();
        return state;
    }

    public async Task<Me> Me(string id)
    {
        var identity = await IdentityRow(id);
        var state = identity.As<IdentityState>();
        var groups = new List<Group>();
        foreach (var groupId in GroupIds(state))
        {
            var group = (await store.Get(Partition, "g_" + groupId))?.As<GroupState>();
            if (group is null || group.Id != groupId || !IsMember(state, group)) throw ApiException.Conflict();
            groups.Add(View(group, id));
        }
        // Never return a partial list that a client could interpret as revocations.
        if ((await IdentityRow(id)).ETag != identity.ETag) throw ApiException.Conflict();
        return new Me(id, groups.FirstOrDefault(), groups);
    }

    public async Task<Group> CreateGroup(string id, string name, string displayName)
    {
        await throttle.Check("invite", id, 15);
        name = Security.Text(name, 80, true);
        displayName = Security.Text(displayName, 60, true);
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var identity = await IdentityRow(id);
            var groupId = Security.Id();
            var code = invites.Create();
            var member = new Membership(id, displayName, Security.Id());
            var update = await AddMembership(identity, groupId, member.MembershipId);
            var group = new GroupState(groupId, name, id, Security.Hash(code), code, [member]);
            try
            {
                await store.Commit(Partition, [Write.Put("g_" + groupId, group),
                    Write.Put("j_" + group.JoinCodeHash, new InviteLookup(groupId)),
                    update]);
                return View(group, id);
            }
            catch (ApiException e) when (e.Status == 409) { }
        }
        throw ApiException.Conflict();
    }

    public async Task<Group> JoinGroup(string id, string joinCode, string displayName)
    {
        await throttle.Check("invite", id, 15);
        await throttle.Check("inviteGlobal", "global", 120);
        joinCode = InviteCodes.Normalize(joinCode);
        var invite = await store.Get(Partition, "j_" + Security.Hash(joinCode));
        var groupId = invite?.As<InviteLookup>().GroupId;
        if (groupId is null) throw new ApiException(404, "invalid_invite", "The invite is invalid or disabled.");
        displayName = Security.Text(displayName, 60, true);
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var identity = await IdentityRow(id);
            var row = await store.Get(Partition, "g_" + groupId);
            var group = row?.As<GroupState>();
            if (group?.JoinCodeHash is null || !Security.Verify(joinCode, group.JoinCodeHash))
                throw new ApiException(404, "invalid_invite", "The invite is invalid or disabled.");
            if (group.Members.Any(m => m.IdentityId == id))
                throw ApiException.Conflict("You already belong to this circle.");
            if (group.Members.Count >= MemberLimit) throw ApiException.Conflict("The group is full.");
            var member = new Membership(id, displayName, Security.Id());
            var update = await AddMembership(identity, groupId, member.MembershipId);
            group.Members.Add(member);
            try
            {
                await store.Commit(Partition, [Write.Put(row!.Key, group, row.ETag), update]);
                return View(group, id);
            }
            catch (ApiException e) when (e.Status == 409) { }
        }
        throw ApiException.Conflict();
    }

    public async Task<GroupState> AuthorizeGroup(string id, string groupId) =>
        (await GroupRow(id, groupId)).As<GroupState>();
    public async Task<Group> GetGroup(string id, string groupId) => View(await AuthorizeGroup(id, groupId), id);

    public async Task Leave(string id, string groupId, string? memberId = null)
    {
        var target = memberId is null ? id : Security.Uuid(memberId);
        var row = await GroupRow(id, groupId);
        var group = row.As<GroupState>();
        if (target != id && group.OwnerId != id) throw ApiException.Forbidden();
        if (target == group.OwnerId) throw ApiException.Conflict("Transfer ownership or delete the group first.");
        if (!group.Members.Any(m => m.IdentityId == target)) throw ApiException.Missing();
        var identity = await IdentityRow(target);
        var retired = group.Members.Single(m => m.IdentityId == target);
        group.Members.RemoveAll(m => m.IdentityId == target);
        await store.Commit(Partition, [Write.Put(row.Key, group, row.ETag),
            WishlistService.Retire(retired, groupId), GroupQueries.RetireComments(retired, group.Members),
            RetireMembership(identity, groupId, retired)]);
    }

    public async Task<Group> Transfer(string id, string groupId, string nextOwner)
    {
        Security.Uuid(nextOwner);
        var row = await GroupRow(id, groupId);
        var group = row.As<GroupState>();
        Owner(group, id);
        if (!group.Members.Any(m => m.IdentityId == nextOwner)) throw ApiException.Bad("The new owner must be a member.");
        group = group with { OwnerId = nextOwner };
        await store.Commit(Partition, [Write.Put(row.Key, group, row.ETag)]);
        return View(group, id);
    }

    public async Task<Group> Rename(string id, string groupId, string name)
    {
        name = Security.Text(name, 80, true);
        var row = await GroupRow(id, groupId);
        var group = row.As<GroupState>();
        Owner(group, id);
        if (group.Name == name) return View(group, id);
        group = group with { Name = name };
        await store.Commit(Partition, [Write.Put(row.Key, group, row.ETag)]);
        return View(group, id);
    }

    public async Task<Group> Invite(string id, string groupId, bool enabled)
    {
        await throttle.Check("invite", id, 15);
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var row = await GroupRow(id, groupId);
            var group = row.As<GroupState>();
            Owner(group, id);
            var code = enabled ? invites.Create() : null;
            if (enabled && code == group.JoinCode) continue;
            var writes = new List<Write>();
            if (group.JoinCodeHash is not null)
            {
                var oldInvite = await store.Get(Partition, "j_" + group.JoinCodeHash);
                if (oldInvite is not null) writes.Add(Write.Delete(oldInvite));
            }
            group = group with { JoinCode = code, JoinCodeHash = code is null ? null : Security.Hash(code) };
            writes.Add(Write.Put(row.Key, group, row.ETag));
            if (code is not null) writes.Add(Write.Put("j_" + group.JoinCodeHash, new InviteLookup(groupId)));
            try { await store.Commit(Partition, writes); return View(group, id); }
            catch (ApiException e) when (e.Status == 409) { }
        }
        throw ApiException.Conflict();
    }

    // Rotating the incarnation invalidates every existing share in one atomic write,
    // including a concurrent diary write carrying the old incarnation.
    public async Task UnshareAll(string id, string groupId)
    {
        var row = await GroupRow(id, groupId);
        var group = row.As<GroupState>();
        var index = group.Members.FindIndex(m => m.IdentityId == id);
        var retired = group.Members[index];
        var identity = await IdentityRow(id);
        group.Members[index] = group.Members[index] with { MembershipId = Security.Id() };
        await store.Commit(Partition, [Write.Put(row.Key, group, row.ETag), WishlistService.Retire(retired, groupId),
            GroupQueries.RetireComments(retired, group.Members),
            RetireMembership(identity, groupId, retired, group.Members[index].MembershipId)]);
    }

    public async Task DeleteGroup(string id, string groupId)
    {
        var row = await GroupRow(id, groupId);
        var group = row.As<GroupState>();
        Owner(group, id);
        var writes = new List<Write> { Write.Delete(row) };
        if (group.JoinCodeHash is not null)
        {
            var invite = await store.Get(Partition, "j_" + group.JoinCodeHash);
            if (invite is not null) writes.Add(Write.Delete(invite));
        }
        foreach (var member in group.Members)
        {
            writes.Add(WishlistService.Retire(member, groupId));
            writes.Add(GroupQueries.RetireComments(member, group.Members));
            var identity = await IdentityRow(member.IdentityId);
            writes.Add(RetireMembership(identity, groupId, member));
        }
        await store.Commit(Partition, writes);
    }

    public async Task DeleteIdentity(string id)
    {
        var identity = await IdentityRow(id);
        var user = identity.As<IdentityState>();
        var writes = new List<Write> { Write.Delete(identity), Write.Put("z_" + id, new Head(0)), PushService.RetireIdentity(id) };
        foreach (var groupId in GroupIds(user))
        {
            var row = await GroupRow(user, groupId);
            var group = row.As<GroupState>();
            if (group.OwnerId == id) throw ApiException.Conflict("Transfer ownership or delete every circle you own first.");
            var retired = group.Members.Single(m => m.IdentityId == id);
            writes.Add(WishlistService.Retire(retired, groupId));
            writes.Add(GroupQueries.RetireComments(retired, group.Members));
            group.Members.RemoveAll(m => m.IdentityId == id);
            writes.Add(Write.Put(row.Key, group, row.ETag));
        }
        // Revoke authentication and membership before purging the private partition.
        await store.Commit(Partition, writes);
        await PurgeDeletedIdentity(id, 20);
    }

    public async Task CleanupDeletions()
    {
        foreach (var marker in await store.Query(Partition, "z_", "z`", 20))
            await PurgeDeletedIdentity(marker.Key[2..], 20);
    }

    private async Task PurgeDeletedIdentity(string id, int batches)
    {
        while (true)
        {
            var head = await store.Get(id, "h");
            try
            {
                await store.Commit(id, [Write.Put("h", new Head(head?.As<Head>().Sequence ?? 0, true), head?.ETag)]);
                break;
            }
            catch (ApiException e) when (e.Status == 409) { }
        }
        for (var batch = 0; batch < batches; batch++)
        {
            var rows = (await store.Query(id, "", "~", 100)).Where(r => r.Key != "h").ToList();
            if (rows.Count == 0)
            {
                var marker = await store.Get(Partition, "z_" + id);
                if (marker is not null)
                    try { await store.Commit(Partition, [Write.Delete(marker)]); }
                    catch (ApiException e) when (e.Status == 409) { }
                return;
            }
            try { await store.Commit(id, rows.Select(Write.Delete).ToList()); }
            catch (ApiException e) when (e.Status == 409) { }
        }
    }

    private async Task<Stored> IdentityRow(string id) =>
        await store.Get(Partition, "i_" + id) ?? throw ApiException.Unauthorized();

    private static IEnumerable<string> GroupIds(IdentityState user) =>
        user.Memberships?.Select(m => m.GroupId) ?? (user.GroupId is { } id ? [id] : []);

    private async Task<Write> AddMembership(Stored identity, string groupId, string membershipId)
    {
        var user = identity.As<IdentityState>();
        List<MembershipRef> memberships = user.Memberships?.ToList() ?? [];
        if (user.Memberships is null && user.GroupId is { } legacyId)
        {
            var legacy = (await GroupRow(user, legacyId)).As<GroupState>();
            memberships.Add(new(legacyId, legacy.Members.Single(m => m.IdentityId == user.Id).MembershipId));
        }
        if (memberships.Any(m => m.GroupId == groupId)) throw ApiException.Conflict("You already belong to this circle.");
        if (memberships.Count >= CircleLimit) throw ApiException.Conflict("You can belong to up to five circles.");
        memberships.Add(new(groupId, membershipId));
        return Write.Put(identity.Key, user with { GroupId = null, Memberships = memberships }, identity.ETag);
    }

    private static Write RetireMembership(Stored identity, string groupId, Membership retired, string? replacement = null)
    {
        var user = identity.As<IdentityState>();
        if (!user.HasMembership(groupId, retired.MembershipId)) throw ApiException.Conflict();
        var memberships = user.Memberships?.ToList() ?? [new MembershipRef(groupId, retired.MembershipId)];
        var index = memberships.FindIndex(m => m.GroupId == groupId);
        if (replacement is null) memberships.RemoveAt(index);
        else memberships[index] = new(groupId, replacement);
        return Write.Put(identity.Key, user with { GroupId = null, Memberships = memberships }, identity.ETag);
    }

    private static bool IsMember(IdentityState user, GroupState group) =>
        group.Members.Any(m => m.IdentityId == user.Id && user.HasMembership(group.Id, m.MembershipId));

    private async Task<Stored> GroupRow(string id, string groupId) =>
        await GroupRow((await IdentityRow(id)).As<IdentityState>(), groupId);

    private async Task<Stored> GroupRow(IdentityState user, string groupId)
    {
        Security.Uuid(groupId);
        if (!GroupIds(user).Contains(groupId)) throw ApiException.Forbidden();
        var row = await store.Get(Partition, "g_" + groupId) ?? throw ApiException.Forbidden();
        var group = row.As<GroupState>();
        if (group.Id != groupId || !IsMember(user, group)) throw ApiException.Forbidden();
        return row;
    }
    private Group View(GroupState group, string id) => new(group.Id, group.Name, group.OwnerId,
        group.OwnerId == id ? group.JoinCode : null,
        group.Members.Single(m => m.IdentityId == id).MembershipId,
        group.Members.Select(m => new Member(m.IdentityId, m.DisplayName)).ToArray());
    private static void Owner(GroupState group, string id) { if (group.OwnerId != id) throw ApiException.Forbidden(); }
    private static IdentityResult Credentials(string id) => new(id, id + "." + Security.Secret(), id + "." + Security.Secret());
}
