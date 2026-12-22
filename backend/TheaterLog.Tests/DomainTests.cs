using TheaterLog;
using Xunit;

namespace TheaterLog.Tests;

public sealed class DomainTests
{
    [Fact]
    public async Task RecoveryRevokesCredentialAndOldRecovery()
    {
        var f = new Fixture();
        var original = await f.Directory.CreateIdentity();
        var recovered = await f.Directory.Recover(original.RecoveryCode);
        Assert.Equal(original.IdentityId, recovered.IdentityId);
        Assert.Equal(401, (await Assert.ThrowsAsync<ApiException>(() => f.Directory.Authenticate("Bearer " + original.Credential))).Status);
        Assert.Equal(401, (await Assert.ThrowsAsync<ApiException>(() => f.Directory.Recover(original.RecoveryCode))).Status);
        Assert.Equal(original.IdentityId, (await f.Directory.Authenticate("Bearer " + recovered.Credential)).Id);
        var stored = await f.Store.Get("directory", "i_" + original.IdentityId);
        Assert.DoesNotContain(recovered.Credential, stored!.Value);
        Assert.DoesNotContain(recovered.RecoveryCode, stored.Value);
    }

    [Fact]
    public async Task OwnershipAndCrossGroupAccessAreEnforced()
    {
        var f = new Fixture();
        var owner = await f.Directory.CreateIdentity();
        var user = await f.Directory.CreateIdentity();
        var outsider = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Cinema", "Owner");
        await f.Directory.JoinGroup(user.IdentityId, group.JoinCode!, "Member");
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => f.Directory.GetGroup(outsider.IdentityId, group.Id))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => f.Directory.Leave(owner.IdentityId, group.Id))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => f.Directory.DeleteIdentity(owner.IdentityId))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => f.Directory.Invite(user.IdentityId, group.Id, false))).Status);
        await f.Directory.Transfer(owner.IdentityId, group.Id, user.IdentityId);
        await f.Directory.Leave(owner.IdentityId, group.Id);
        Assert.Equal(user.IdentityId, (await f.Directory.GetGroup(user.IdentityId, group.Id)).OwnerId);
        await f.Directory.DeleteGroup(user.IdentityId, group.Id);
        Assert.Null((await f.Directory.Me(user.IdentityId)).Group);
    }

    [Fact]
    public async Task OnlyOwnerCanRenameGroup()
    {
        var f = new Fixture();
        var owner = await f.Directory.CreateIdentity();
        var user = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Cinema", "Owner");
        await f.Directory.JoinGroup(user.IdentityId, group.JoinCode!, "Member");
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => f.Directory.Rename(user.IdentityId, group.Id, "Hijacked"))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => f.Directory.Rename(owner.IdentityId, group.Id, "   "))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => f.Directory.Rename(owner.IdentityId, group.Id, new string('x', 81)))).Status);
        var renamed = await f.Directory.Rename(owner.IdentityId, group.Id, "  Friday Crew ");
        Assert.Equal("Friday Crew", renamed.Name);
        Assert.Equal(group.JoinCode, renamed.JoinCode);
        Assert.Equal("Friday Crew", (await f.Directory.GetGroup(user.IdentityId, group.Id)).Name);
    }

    [Theory]
    [InlineData(0, false, 2)]
    [InlineData(4, false, 1)]
    [InlineData(0, true, 1)]
    public async Task ConcurrentJoinsPreserveEachSuccessAndEnforceLimits(int existing, bool duplicate, int successes)
    {
        var store = new MemoryStore();
        var f = new Fixture(store);
        var a = await f.Directory.CreateIdentity();
        var b = await f.Directory.CreateIdentity();
        var user = await f.Directory.CreateIdentity();
        var first = await f.Directory.CreateGroup(a.IdentityId, "A", "A");
        var second = duplicate ? first : await f.Directory.CreateGroup(b.IdentityId, "B", "B");
        for (var i = 0; i < existing; i++) await f.Directory.CreateGroup(user.IdentityId, $"Owned {i}", "Owner");
        var arrived = 0;
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.BeforeCommit = async (partition, writes) =>
        {
            if (partition == "directory" && writes.Any(w => w.Key == "i_" + user.IdentityId))
            {
                if (Interlocked.Increment(ref arrived) == 2) barrier.SetResult();
                await barrier.Task;
            }
        };
        var results = await Task.WhenAll(Attempt(first), Attempt(second));
        Assert.Equal(successes, results.Count(r => r));
        var state = await f.Directory.Me(user.IdentityId);
        Assert.Equal(existing + successes, state.Groups!.Count);
        foreach (var group in new[] { first, second })
        {
            var roster = (await f.Directory.GetGroup(group.OwnerId, group.Id)).Members;
            Assert.Equal(state.Groups.Count(g => g.Id == group.Id), roster.Count(m => m.IdentityId == user.IdentityId));
        }
        if (existing == 4)
            Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() =>
                f.Directory.CreateGroup(user.IdentityId, "Sixth", "Owner"))).Status);
        async Task<bool> Attempt(Group group)
        {
            try { await f.Directory.JoinGroup(user.IdentityId, group.JoinCode!, "User"); return true; }
            catch (ApiException e) when (e.Status == 409) { return false; }
        }
    }

    [Fact]
    public async Task FullCircleCannotBeJoinedAndAFreeSlotDoesNotAllowDuplicateMembership()
    {
        var f = new Fixture();
        var owner = (await f.Directory.CreateIdentity()).IdentityId;
        var group = await f.Directory.CreateGroup(owner, "Full house", "Owner");
        var first = (await f.Directory.CreateIdentity()).IdentityId;
        await f.Directory.JoinGroup(first, group.JoinCode!, "First");
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() =>
            f.Directory.JoinGroup(first, group.JoinCode!, "Duplicate"))).Status);
        for (var i = 2; i < 20; i++)
            await f.Directory.JoinGroup((await f.Directory.CreateIdentity()).IdentityId, group.JoinCode!, "Member");
        var last = (await f.Directory.CreateIdentity()).IdentityId;
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() =>
            f.Directory.JoinGroup(last, group.JoinCode!, "Last"))).Status);
        Assert.Empty((await f.Directory.Me(last)).Groups!);
        Assert.Equal(20, (await f.Directory.GetGroup(owner, group.Id)).Members.Count);
    }

    [Fact]
    public async Task LegacyIdentityRetainsItsIncarnationAndDiaryAcrossAddingAndRemovingOtherCircles()
    {
        var f = new Fixture();
        var me = (await f.Directory.CreateIdentity()).IdentityId;
        var other = (await f.Directory.CreateIdentity()).IdentityId;
        var original = await f.Directory.CreateGroup(me, "Original", "Me");
        var row = (await f.Store.Get("directory", "i_" + me))!;
        var user = row.As<IdentityState>();
        await f.Store.Commit("directory", [Write.Put(row.Key,
            new { user.Id, user.CredentialHash, user.RecoveryHash, GroupId = original.Id }, row.ETag)]);
        Assert.Equal(original.MembershipId, Assert.Single((await f.Directory.Me(me)).Groups!).MembershipId);
        var privateVisit = await f.Diary.Put(me, Security.Id(), f.Input());
        var first = await f.Diary.Put(me, Security.Id(), f.Input(original));
        var second = await f.Directory.CreateGroup(other, "Other", "Owner");
        var joined = await f.Directory.JoinGroup(me, second.JoinCode!, "Guest");
        await f.Diary.Put(me, Security.Id(), f.Input(joined));
        await f.Directory.UnshareAll(me, second.Id);
        Assert.Empty((await f.Groups.Feed(other, second.Id, null, 10)).Items);
        Assert.NotEqual(joined.MembershipId, (await f.Directory.GetGroup(me, second.Id)).MembershipId);
        await f.Directory.Leave(other, second.Id, me);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => f.Directory.GetGroup(me, second.Id))).Status);
        await f.Directory.JoinGroup(me, second.JoinCode!, "Me again");
        Assert.Empty((await f.Groups.Feed(other, second.Id, null, 10)).Items);
        await f.Directory.DeleteGroup(other, second.Id);
        Assert.Null(await f.Store.Get("directory", "j_" + Security.Hash(second.JoinCode!)));
        Assert.Equal(original.MembershipId, Assert.Single((await f.Directory.Me(me)).Groups!).MembershipId);
        Assert.Equal(first.Id, Assert.Single((await f.Groups.Feed(me, original.Id, null, 10)).Items).Id);
        var diary = (await f.Diary.Diary(me, null, 10)).Items;
        Assert.Equal(3, diary.Count);
        Assert.Contains(privateVisit, diary);
    }

    [Fact]
    public async Task MismatchedIdentityAndRosterIncarnationsCannotReadOrAdministerCircle()
    {
        var f = new Fixture();
        var me = (await f.Directory.CreateIdentity()).IdentityId;
        var group = await f.Directory.CreateGroup(me, "Crew", "Owner");
        var row = (await f.Store.Get("directory", "i_" + me))!;
        var user = row.As<IdentityState>() with { GroupId = group.Id, Memberships = [new(group.Id, Security.Id())] };
        await f.Store.Commit("directory", [Write.Put(row.Key, user, row.ETag)]);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => f.Directory.GetGroup(me, group.Id))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => f.Directory.DeleteGroup(me, group.Id))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => f.Directory.Me(me))).Status);
    }

    [Fact]
    public async Task RejoiningDoesNotExposeOldSharesAndUnsharePreservesDiary()
    {
        var f = new Fixture();
        var owner = await f.Directory.CreateIdentity();
        var user = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "A", "Owner");
        var joined = await f.Directory.JoinGroup(user.IdentityId, group.JoinCode!, "User");
        var entry = await f.Diary.Put(user.IdentityId, Security.Id(), f.Input(joined));
        Assert.Single((await f.Groups.Feed(owner.IdentityId, group.Id, null, 10)).Items);
        await f.Directory.Leave(owner.IdentityId, group.Id, user.IdentityId);
        Assert.Empty((await f.Groups.Feed(owner.IdentityId, group.Id, null, 10)).Items);
        var rejoined = await f.Directory.JoinGroup(user.IdentityId, group.JoinCode!, "User");
        Assert.NotEqual(joined.MembershipId, rejoined.MembershipId);
        Assert.Empty((await f.Groups.Feed(owner.IdentityId, group.Id, null, 10)).Items);
        await Assert.ThrowsAsync<ApiException>(() => f.Diary.Put(user.IdentityId, entry.Id, f.Input(joined, version: entry.Version)));
        await f.Diary.Put(user.IdentityId, entry.Id, f.Input(rejoined, version: entry.Version));
        await f.Directory.UnshareAll(user.IdentityId, group.Id);
        Assert.Empty((await f.Groups.Feed(owner.IdentityId, group.Id, null, 10)).Items);
        Assert.Single((await f.Diary.Diary(user.IdentityId, null, 10)).Items);
    }

    [Fact]
    public async Task MutationRetriesReturnOriginalResultEvenAfterUpdateAndDelete()
    {
        var f = new Fixture();
        var user = await f.Directory.CreateIdentity();
        var id = Security.Id();
        var firstInput = f.Input();
        var first = await f.Diary.Put(user.IdentityId, id, firstInput);
        var second = await f.Diary.Put(user.IdentityId, id, f.Input(version: first.Version));
        Assert.Equal(first, await f.Diary.Put(user.IdentityId, id, firstInput));
        await Assert.ThrowsAsync<ApiException>(() => f.Diary.Put(user.IdentityId, id, firstInput with { Review = "Changed" }));
        var deletion = new DeleteViewing(second.Version, Security.Id());
        var tombstone = await f.Diary.Delete(user.IdentityId, id, deletion);
        Assert.True(tombstone.Deleted);
        Assert.Equal(tombstone, await f.Diary.Delete(user.IdentityId, id, deletion));
        Assert.Equal(tombstone, await f.Diary.Put(user.IdentityId, id, firstInput));
        Assert.Empty((await f.Diary.Diary(user.IdentityId, null, 10)).Items);
        await Assert.ThrowsAsync<ApiException>(() => f.Diary.Put(user.IdentityId, id, f.Input(version: tombstone.Version)));
    }

    [Fact]
    public async Task ShareSetIdRoundTripsThroughDiaryAndSyncAndMustBeUuid()
    {
        var f = new Fixture();
        var user = await f.Directory.CreateIdentity();
        var set = Security.Id();
        var saved = await f.Diary.Put(user.IdentityId, Security.Id(), f.Input() with { ShareSetId = set });
        Assert.Equal(set, saved.ShareSetId);
        Assert.Equal(set, Assert.Single((await f.Diary.Diary(user.IdentityId, null, 10)).Items).ShareSetId);
        Assert.Equal(set, Assert.Single((await f.Diary.Sync(user.IdentityId, null, 10)).Items).ShareSetId);
        var error = await Assert.ThrowsAsync<ApiException>(() =>
            f.Diary.Put(user.IdentityId, Security.Id(), f.Input() with { ShareSetId = "not-a-uuid" }));
        Assert.Equal(400, error.Status);
    }

    [Fact]
    public async Task SyncPaginationIncludesConcurrentChangesAndTombstones()
    {
        var f = new Fixture();
        var user = await f.Directory.CreateIdentity();
        var initial = await f.Diary.Sync(user.IdentityId, null, 1);
        Assert.NotEmpty(initial.NextCursor);
        var first = await f.Diary.Put(user.IdentityId, Security.Id(), f.Input());
        var second = await f.Diary.Put(user.IdentityId, Security.Id(), f.Input());
        var page = await f.Diary.Sync(user.IdentityId, initial.NextCursor, 1);
        Assert.True(page.HasMore);
        var update = await f.Diary.Put(user.IdentityId, first.Id, f.Input(version: first.Version));
        var deleted = await f.Diary.Delete(user.IdentityId, second.Id, new(second.Version, Security.Id()));
        var remaining = await f.Diary.Sync(user.IdentityId, page.NextCursor, 100);
        Assert.Equal(new[] { deleted, update, deleted }, remaining.Items);
        Assert.False(remaining.HasMore);
        Assert.Empty((await f.Diary.Sync(user.IdentityId, remaining.NextCursor, 100)).Items);
        Assert.Equal(4, (await f.Diary.Sync(user.IdentityId, null, 100)).Items.Count);
    }

    [Fact]
    public async Task ConcurrentDiaryWritesHaveContiguousEvents()
    {
        var store = new MemoryStore();
        var f = new Fixture(store);
        var user = await f.Directory.CreateIdentity();
        var arrived = 0;
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.BeforeCommit = async (partition, writes) =>
        {
            if (partition == user.IdentityId && Interlocked.Increment(ref arrived) <= 2)
            {
                if (arrived == 2) barrier.TrySetResult();
                await barrier.Task;
            }
        };
        await Task.WhenAll(f.Diary.Put(user.IdentityId, Security.Id(), f.Input()), f.Diary.Put(user.IdentityId, Security.Id(), f.Input()));
        Assert.Equal(2, (await f.Diary.Sync(user.IdentityId, null, 10)).Items.Count);
        Assert.Equal(2, (await store.Get(user.IdentityId, "h"))!.As<Head>().Sequence);
    }

    [Fact]
    public async Task StatsUseLatestNonemptyRatingBySeenDateThenUpdate()
    {
        var f = new Fixture();
        var user = await f.Directory.CreateIdentity();
        var other = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(user.IdentityId, "A", "Owner");
        var joined = await f.Directory.JoinGroup(other.IdentityId, group.JoinCode!, "Other");
        await f.Diary.Put(user.IdentityId, Security.Id(), f.Input(group, 2) with { SeenDate = f.Clock.Now.AddDays(-5) });
        await f.Diary.Put(user.IdentityId, Security.Id(), f.Input(group, 10));
        f.Clock.Now = f.Clock.Now.AddSeconds(1);
        await f.Diary.Put(user.IdentityId, Security.Id(), f.Input(group, 6) with { SeenDate = f.Clock.Now.AddDays(-1).AddSeconds(-1) });
        await f.Diary.Put(user.IdentityId, Security.Id(), f.Input(group, null));
        await f.Diary.Put(other.IdentityId, Security.Id(), f.Input(joined, 8));
        var stats = await f.Groups.Stats(user.IdentityId, group.Id, 42);
        Assert.Equal(3.5, stats.AverageRating);
        Assert.Equal(2, stats.Seen.Count);
        Assert.Empty(stats.NotSeen);
        Assert.Equal(5, stats.Reviews.Count);
    }

    [Fact]
    public async Task DeleteIdentityPurgesPrivateDataAndBlocksLateWrites()
    {
        var f = new Fixture();
        var user = await f.Directory.CreateIdentity();
        await f.Diary.Put(user.IdentityId, Security.Id(), f.Input());
        await f.Directory.DeleteIdentity(user.IdentityId);
        Assert.Equal(401, (await Assert.ThrowsAsync<ApiException>(() => f.Directory.Authenticate("Bearer " + user.Credential))).Status);
        var rows = await f.Store.Query(user.IdentityId, "", "~", 100);
        Assert.Single(rows);
        Assert.True(rows[0].As<Head>().Disabled);
        await Assert.ThrowsAsync<ApiException>(() => f.Diary.Put(user.IdentityId, Security.Id(), f.Input()));
    }

    [Fact]
    public async Task DistributedThrottleAndInviteRotation()
    {
        var f = new Fixture();
        await f.Throttle.Check("test", "global", 1);
        var independent = new Throttle(f.Store, f.Clock);
        Assert.Equal(429, (await Assert.ThrowsAsync<ApiException>(() => independent.Check("test", "global", 1))).Status);
        var owner = await f.Directory.CreateIdentity();
        var user = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "A", "Owner");
        var rotated = await f.Directory.Invite(owner.IdentityId, group.Id, true);
        Assert.NotEqual(group.JoinCode, rotated.JoinCode);
        await Assert.ThrowsAsync<ApiException>(() => f.Directory.JoinGroup(user.IdentityId, group.JoinCode!, "User"));
        await f.Directory.Invite(owner.IdentityId, group.Id, false);
        await Assert.ThrowsAsync<ApiException>(() => f.Directory.JoinGroup(user.IdentityId, rotated.JoinCode!, "User"));
    }
}
