using TheaterLog;
using Xunit;

namespace TheaterLog.Tests;

public sealed class ReactionTests
{
    private sealed record Circle(Fixture F, IdentityResult Owner, IdentityResult Friend, IdentityResult Other, Group Group, Group FriendGroup, Viewing Log);

    private static async Task<Circle> Setup()
    {
        var f = new Fixture();
        var owner = await f.Directory.CreateIdentity();
        var friend = await f.Directory.CreateIdentity();
        var other = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Cinema", "Owner");
        var friendGroup = await f.Directory.JoinGroup(friend.IdentityId, group.JoinCode!, "Friend");
        await f.Directory.JoinGroup(other.IdentityId, group.JoinCode!, "Other");
        var log = await f.Diary.Put(owner.IdentityId, Security.Id(), f.Input(group));
        return new(f, owner, friend, other, group, friendGroup, log);
    }

    private static async Task<IReadOnlyList<FeedReaction>> FeedReactions(Circle c, string viewer) =>
        (await c.F.Groups.Feed(viewer, c.Group.Id, null, 10)).Items.Single(i => i.Id == c.Log.Id).Reactions;

    [Fact]
    public async Task OneReactionPerMemberCanBeSwappedClearedAndRetried()
    {
        var c = await Setup();
        var result = await c.F.Groups.React(c.Friend.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, "popcorn");
        Assert.Equal([new FeedReaction(c.Friend.IdentityId, "Friend", "popcorn")], result.Reactions);
        await c.F.Groups.React(c.Friend.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, "popcorn");
        c.F.Clock.Now = c.F.Clock.Now.AddMinutes(1);
        await c.F.Groups.React(c.Other.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, "heart");
        result = await c.F.Groups.React(c.Friend.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, "clap");
        Assert.Equal(2, result.Reactions.Count);
        Assert.Contains(new FeedReaction(c.Friend.IdentityId, "Friend", "clap"), result.Reactions);
        Assert.Equal(result.Reactions.ToArray(), (await FeedReactions(c, c.Owner.IdentityId)).ToArray());
        Assert.Equal(result.Reactions.ToArray(), (await FeedReactions(c, c.Other.IdentityId)).ToArray());
        var stats = await c.F.Groups.Stats(c.Friend.IdentityId, c.Group.Id, c.Log.MovieId);
        Assert.Equal(2, stats.Reviews.Single().Reactions.Count);
        await c.F.Groups.React(c.Friend.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, null);
        result = await c.F.Groups.React(c.Friend.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, null);
        Assert.Equal([new FeedReaction(c.Other.IdentityId, "Other", "heart")], result.Reactions);
        // Reactions never enter the owner's private change feed.
        Assert.Single((await c.F.Diary.Sync(c.Owner.IdentityId, null, 10)).Items);
    }

    [Fact]
    public async Task ReactionsAreValidatedAndAuthorized()
    {
        var c = await Setup();
        var outsider = await c.F.Directory.CreateIdentity();
        async Task<int> Status(string reactor, string owner, string id, string? kind = "heart") =>
            (await Assert.ThrowsAsync<ApiException>(() => c.F.Groups.React(reactor, c.Group.Id, owner, id, kind))).Status;
        Assert.Equal(400, await Status(c.Friend.IdentityId, c.Owner.IdentityId, c.Log.Id, "skull"));
        Assert.Equal(400, await Status(c.Friend.IdentityId, c.Owner.IdentityId, "not-a-uuid"));
        Assert.Equal(403, await Status(c.Owner.IdentityId, c.Owner.IdentityId, c.Log.Id));
        Assert.Equal(403, await Status(outsider.IdentityId, c.Owner.IdentityId, c.Log.Id));
        Assert.Equal(404, await Status(c.Friend.IdentityId, c.Owner.IdentityId, Security.Id()));
        Assert.Equal(404, await Status(c.Friend.IdentityId, outsider.IdentityId, c.Log.Id));
        var privateLog = await c.F.Diary.Put(c.Owner.IdentityId, Security.Id(), c.F.Input());
        Assert.Equal(404, await Status(c.Friend.IdentityId, c.Owner.IdentityId, privateLog.Id));
    }

    [Fact]
    public async Task LeavingOrRejoiningHidesTheReactorsOldReactions()
    {
        var c = await Setup();
        await c.F.Groups.React(c.Friend.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, "laugh");
        await c.F.Directory.Leave(c.Friend.IdentityId, c.Group.Id);
        Assert.Empty(await FeedReactions(c, c.Owner.IdentityId));
        await c.F.Directory.JoinGroup(c.Friend.IdentityId, c.Group.JoinCode!, "Friend");
        Assert.Empty(await FeedReactions(c, c.Owner.IdentityId));
        await c.F.Groups.React(c.Friend.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, "wow");
        Assert.Equal("wow", Assert.Single(await FeedReactions(c, c.Owner.IdentityId)).Kind);
        await c.F.Directory.UnshareAll(c.Friend.IdentityId, c.Group.Id);
        Assert.Empty(await FeedReactions(c, c.Owner.IdentityId));
    }

    [Fact]
    public async Task EditsKeepReactionsButUnsharingAndDeletingRemoveThem()
    {
        var c = await Setup();
        await c.F.Groups.React(c.Friend.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, "sad");
        var edited = await c.F.Diary.Put(c.Owner.IdentityId, c.Log.Id, c.F.Input(c.Group, rating: 4, version: c.Log.Version));
        Assert.Single(await FeedReactions(c, c.Friend.IdentityId));
        var unshared = await c.F.Diary.Put(c.Owner.IdentityId, c.Log.Id, c.F.Input(version: edited.Version));
        Assert.Empty(await c.F.Store.Query(c.Owner.IdentityId, "k_", "k`", 10));
        var reshared = await c.F.Diary.Put(c.Owner.IdentityId, c.Log.Id, c.F.Input(c.Group, version: unshared.Version));
        Assert.Empty(await FeedReactions(c, c.Friend.IdentityId));
        await c.F.Groups.React(c.Friend.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, "heart");
        await c.F.Diary.Delete(c.Owner.IdentityId, c.Log.Id, new DeleteViewing(reshared.Version, Security.Id()));
        Assert.Empty(await c.F.Store.Query(c.Owner.IdentityId, "k_", "k`", 10));
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiException>(() =>
            c.F.Groups.React(c.Friend.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, "heart"))).Status);
    }

    [Fact]
    public async Task OwnerUnshareAllHidesReactionsOnOldShares()
    {
        var c = await Setup();
        await c.F.Groups.React(c.Friend.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, "clap");
        await c.F.Directory.UnshareAll(c.Owner.IdentityId, c.Group.Id);
        Assert.Empty((await c.F.Groups.Feed(c.Friend.IdentityId, c.Group.Id, null, 10)).Items);
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiException>(() =>
            c.F.Groups.React(c.Friend.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, "clap"))).Status);
    }

    [Fact]
    public async Task ReactionRacingAnUnshareCannotLandOnTheOldShare()
    {
        var store = new MemoryStore();
        var f = new Fixture(store);
        var owner = await f.Directory.CreateIdentity();
        var friend = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Cinema", "Owner");
        await f.Directory.JoinGroup(friend.IdentityId, group.JoinCode!, "Friend");
        var log = await f.Diary.Put(owner.IdentityId, Security.Id(), f.Input(group));
        var raced = false;
        store.BeforeCommit = async (partition, writes) =>
        {
            if (raced || partition != owner.IdentityId || !writes.Any(w => w.Key.StartsWith("k_", StringComparison.Ordinal))) return;
            raced = true;
            await f.Diary.Put(owner.IdentityId, log.Id, f.Input(version: log.Version));
        };
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiException>(() =>
            f.Groups.React(friend.IdentityId, group.Id, owner.IdentityId, log.Id, "heart"))).Status);
        Assert.True(raced);
        Assert.Empty(await store.Query(owner.IdentityId, "k_", "k`", 10));
    }
}
