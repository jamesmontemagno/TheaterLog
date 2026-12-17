using TheaterLog;
using Xunit;

namespace TheaterLog.Tests;

public sealed class CommentTests
{
    private sealed record Circle(Fixture F, IdentityResult Owner, IdentityResult Friend, IdentityResult Other, Group Group, Viewing Log);

    private static async Task<Circle> Setup(MemoryStore? store = null)
    {
        var f = new Fixture(store);
        var owner = await f.Directory.CreateIdentity();
        var friend = await f.Directory.CreateIdentity();
        var other = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Cinema", "Owner");
        await f.Directory.JoinGroup(friend.IdentityId, group.JoinCode!, "Friend");
        await f.Directory.JoinGroup(other.IdentityId, group.JoinCode!, "Other");
        var log = await f.Diary.Put(owner.IdentityId, Security.Id(), f.Input(group));
        return new(f, owner, friend, other, group, log);
    }

    private static Task<CommentsResult> Reply(Circle c, IdentityResult author, string text, string? id = null) =>
        c.F.Groups.Comment(author.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, id ?? Security.Id(), text);

    private static async Task<IReadOnlyList<FeedComment>> FeedComments(Circle c, string viewer) =>
        (await c.F.Groups.Feed(viewer, c.Group.Id, null, 10)).Items.Single(i => i.Id == c.Log.Id).Comments;

    private static Task<IReadOnlyList<Stored>> StoredComments(Circle c) => c.F.Store.Query(c.Owner.IdentityId, "c_", "c`", 100);

    [Fact]
    public async Task MembersAndTheAuthorReplyInOrderAndRetriesReplay()
    {
        var c = await Setup();
        var first = Security.Id();
        var result = await Reply(c, c.Friend, "  Loved the score!  ", first);
        Assert.Equal([new FeedComment(first, c.Friend.IdentityId, "Friend", "Loved the score!", c.F.Clock.Now)], result.Comments);
        c.F.Clock.Now = c.F.Clock.Now.AddMinutes(1);
        await Reply(c, c.Owner, "Right? Second viewing next week.");
        c.F.Clock.Now = c.F.Clock.Now.AddMinutes(1);
        result = await Reply(c, c.Other, "Count me in");

        Assert.Equal(["Friend", "Owner", "Other"], result.Comments.Select(r => r.DisplayName));
        Assert.Equal(3, (await Reply(c, c.Friend, "Loved the score!", first)).Comments.Count);
        Assert.Equal(3, (await StoredComments(c)).Count);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => Reply(c, c.Friend, "Edited", first))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() => Reply(c, c.Other, "Loved the score!", first))).Status);
        Assert.Equal(result.Comments.ToArray(), (await FeedComments(c, c.Owner.IdentityId)).ToArray());
        Assert.Equal(result.Comments.ToArray(), (await FeedComments(c, c.Other.IdentityId)).ToArray());
        Assert.Equal(3, (await c.F.Groups.Stats(c.Friend.IdentityId, c.Group.Id, c.Log.MovieId)).Reviews.Single().Comments.Count);
        // Replies never enter the owner's private change feed.
        Assert.Single((await c.F.Diary.Sync(c.Owner.IdentityId, null, 10)).Items);
    }

    [Fact]
    public async Task RepliesAreValidatedAndAuthorized()
    {
        var c = await Setup();
        var outsider = await c.F.Directory.CreateIdentity();
        async Task<int> Status(string author, string owner, string logId, string? text = "Nice", string? commentId = null) =>
            (await Assert.ThrowsAsync<ApiException>(() =>
                c.F.Groups.Comment(author, c.Group.Id, owner, logId, commentId ?? Security.Id(), text))).Status;
        Assert.Equal(400, await Status(c.Friend.IdentityId, c.Owner.IdentityId, c.Log.Id, "   "));
        Assert.Equal(400, await Status(c.Friend.IdentityId, c.Owner.IdentityId, c.Log.Id, null));
        Assert.Equal(400, await Status(c.Friend.IdentityId, c.Owner.IdentityId, c.Log.Id, new string('a', CommentLimits.MaxLength + 1)));
        Assert.Equal(400, await Status(c.Friend.IdentityId, c.Owner.IdentityId, c.Log.Id, commentId: "NOT-A-UUID"));
        Assert.Equal(400, await Status(c.Friend.IdentityId, c.Owner.IdentityId, "not-a-uuid"));
        Assert.Equal(403, await Status(outsider.IdentityId, c.Owner.IdentityId, c.Log.Id));
        Assert.Equal(404, await Status(c.Friend.IdentityId, c.Owner.IdentityId, Security.Id()));
        Assert.Equal(404, await Status(c.Friend.IdentityId, outsider.IdentityId, c.Log.Id));
        var privateLog = await c.F.Diary.Put(c.Owner.IdentityId, Security.Id(), c.F.Input());
        Assert.Equal(404, await Status(c.Friend.IdentityId, c.Owner.IdentityId, privateLog.Id));
        Assert.Single((await Reply(c, c.Friend, new string('a', CommentLimits.MaxLength))).Comments);
    }

    [Fact]
    public async Task OnlyTheReplyAuthorOrLogAuthorCanDeleteAReply()
    {
        var c = await Setup();
        var friendReply = Security.Id();
        var otherReply = Security.Id();
        await Reply(c, c.Friend, "First", friendReply);
        await Reply(c, c.Other, "Second", otherReply);
        Task<CommentsResult> Delete(IdentityResult who, string id) =>
            c.F.Groups.DeleteComment(who.IdentityId, c.Group.Id, c.Owner.IdentityId, c.Log.Id, id);

        Assert.Equal(403, (await Assert.ThrowsAsync<ApiException>(() => Delete(c.Other, friendReply))).Status);
        Assert.Equal(["Second"], (await Delete(c.Friend, friendReply)).Comments.Select(r => r.Text));
        Assert.Empty((await Delete(c.Owner, otherReply)).Comments);
        Assert.Empty((await Delete(c.Friend, friendReply)).Comments);
        Assert.Empty(await StoredComments(c));
    }

    [Fact]
    public async Task LeavingHidesRepliesAndUnsharingOrDeletingRemovesThem()
    {
        var c = await Setup();
        await Reply(c, c.Friend, "See you there");
        await c.F.Directory.Leave(c.Friend.IdentityId, c.Group.Id);
        Assert.Empty(await FeedComments(c, c.Owner.IdentityId));
        await c.F.Directory.JoinGroup(c.Friend.IdentityId, c.Group.JoinCode!, "Friend");
        Assert.Empty(await FeedComments(c, c.Owner.IdentityId));

        await Reply(c, c.Friend, "Back again");
        var edited = await c.F.Diary.Put(c.Owner.IdentityId, c.Log.Id, c.F.Input(c.Group, rating: 4, version: c.Log.Version));
        Assert.Equal("Back again", Assert.Single(await FeedComments(c, c.Other.IdentityId)).Text);
        var unshared = await c.F.Diary.Put(c.Owner.IdentityId, c.Log.Id, c.F.Input(version: edited.Version));
        Assert.Empty(await StoredComments(c));
        var reshared = await c.F.Diary.Put(c.Owner.IdentityId, c.Log.Id, c.F.Input(c.Group, version: unshared.Version));
        Assert.Empty(await FeedComments(c, c.Friend.IdentityId));
        await Reply(c, c.Friend, "Shared again");
        await c.F.Diary.Delete(c.Owner.IdentityId, c.Log.Id, new DeleteViewing(reshared.Version, Security.Id()));
        Assert.Empty(await StoredComments(c));
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiException>(() => Reply(c, c.Friend, "Too late"))).Status);
    }

    [Fact]
    public async Task OwnerUnshareAllHidesTheThread()
    {
        var c = await Setup();
        await Reply(c, c.Friend, "Great pick");
        await c.F.Directory.UnshareAll(c.Owner.IdentityId, c.Group.Id);
        Assert.Empty((await c.F.Groups.Feed(c.Friend.IdentityId, c.Group.Id, null, 10)).Items);
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiException>(() => Reply(c, c.Friend, "Hello?"))).Status);
    }

    [Fact]
    public async Task ThreadsAreCappedAndHiddenRepliesFreeTheirSlots()
    {
        var c = await Setup();
        await Reply(c, c.Friend, "From a member who will leave");
        for (var i = 1; i < CommentLimits.MaxPerLog; i++) await Reply(c, c.Other, "Reply " + i);
        var full = await Assert.ThrowsAsync<ApiException>(() => Reply(c, c.Other, "One too many"));
        Assert.Equal((409, "comment_limit"), (full.Status, full.Code));

        await c.F.Directory.Leave(c.Friend.IdentityId, c.Group.Id);
        var result = await Reply(c, c.Other, "Room again");
        Assert.Equal(CommentLimits.MaxPerLog, result.Comments.Count);
        Assert.Equal(CommentLimits.MaxPerLog, (await StoredComments(c)).Count);
        Assert.DoesNotContain(result.Comments, r => r.IdentityId == c.Friend.IdentityId);

        // Unsharing drops a full thread in the same transaction as the log change.
        var unshared = await c.F.Diary.Put(c.Owner.IdentityId, c.Log.Id, c.F.Input(version: c.Log.Version));
        Assert.Null(unshared.GroupId);
        Assert.Empty(await StoredComments(c));
    }

    [Fact]
    public async Task PruningManyRetiredRepliesKeepsCommentTransactionsWithinTheTableLimit()
    {
        var store = new MemoryStore();
        var c = await Setup(store);
        await Reply(c, c.Other, "An existing live reply", "ffffffff-ffff-ffff-ffff-ffffffffffff");
        var retired = await c.F.Directory.GetGroup(c.Friend.IdentityId, c.Group.Id);
        await c.F.Directory.Leave(c.Friend.IdentityId, c.Group.Id);
        var staleRows = Enumerable.Range(0, 105).Select(i =>
        {
            var id = Guid.Parse($"00000000-0000-0000-0000-{i:x12}").ToString();
            return Write.Put(DiaryService.CommentPrefix(c.Log.Id) + id,
                new LogComment(id, c.Friend.IdentityId, retired.MembershipId, c.Group.Id,
                    c.Group.MembershipId, "Retired reply", c.F.Clock.Now));
        }).ToArray();
        foreach (var batch in staleRows.Chunk(100)) await store.Commit(c.Owner.IdentityId, batch);
        Assert.Equal("An existing live reply", Assert.Single(await FeedComments(c, c.Owner.IdentityId)).Text);

        var transactionSizes = new List<int>();
        store.BeforeCommit = (partition, writes) =>
        {
            if (partition == c.Owner.IdentityId) transactionSizes.Add(writes.Count);
            return Task.CompletedTask;
        };
        c.F.Clock.Now = c.F.Clock.Now.AddSeconds(1);
        var result = await Reply(c, c.Other, "A fresh reply");

        Assert.Equal(["An existing live reply", "A fresh reply"], result.Comments.Select(reply => reply.Text));
        Assert.Equal(2, (await StoredComments(c)).Count);
        Assert.Contains(98, transactionSizes);
        Assert.All(transactionSizes, size => Assert.InRange(size, 1, 100));
    }

    [Fact]
    public async Task RetiringAMembershipErasesItsReplyTextInTheBackground()
    {
        var c = await Setup();
        var logs = new List<string> { c.Log.Id };
        for (var i = 0; i < 3; i++) logs.Add((await c.F.Diary.Put(c.Owner.IdentityId, Security.Id(), c.F.Input(c.Group))).Id);
        // 120 rows spans two cleanup pages, with the departing member's replies spread across both.
        foreach (var log in logs)
        {
            await c.F.Groups.Comment(c.Friend.IdentityId, c.Group.Id, c.Owner.IdentityId, log, Security.Id(), "Leaving soon");
            for (var i = 1; i < CommentLimits.MaxPerLog; i++)
                await c.F.Groups.Comment(c.Other.IdentityId, c.Group.Id, c.Owner.IdentityId, log, Security.Id(), "Reply " + i);
        }
        var friendLog = await c.F.Diary.Put(c.Friend.IdentityId, Security.Id(),
            c.F.Input(await c.F.Directory.GetGroup(c.Friend.IdentityId, c.Group.Id)));
        await c.F.Groups.Comment(c.Other.IdentityId, c.Group.Id, c.Friend.IdentityId, friendLog.Id, Security.Id(), "On the leaver's visit");
        Task<IReadOnlyList<Stored>> Rows(string partition) => c.F.Store.Query(partition, "c_", "c`", 1000);

        await c.F.Directory.Leave(c.Friend.IdentityId, c.Group.Id);
        Assert.Equal(120, (await Rows(c.Owner.IdentityId)).Count);
        await c.F.Groups.CleanupComments();
        var remaining = (await Rows(c.Owner.IdentityId)).Select(r => r.As<LogComment>()).ToList();
        Assert.Equal(116, remaining.Count);
        Assert.All(remaining, r => Assert.Equal(c.Other.IdentityId, r.AuthorIdentityId));
        Assert.Empty(await Rows(c.Friend.IdentityId));
        Assert.Empty(await c.F.Store.Query("directory", "cc_", "cc`", 10));

        await c.F.Directory.DeleteIdentity(c.Other.IdentityId);
        await c.F.Groups.CleanupComments();
        Assert.Empty(await Rows(c.Owner.IdentityId));
        Assert.Empty(await c.F.Store.Query("directory", "cc_", "cc`", 10));
    }

    [Fact]
    public async Task ReplyRacingAnUnshareCannotLandOnTheOldShare()
    {
        var store = new MemoryStore();
        var c = await Setup(store);
        var raced = false;
        store.BeforeCommit = async (partition, writes) =>
        {
            if (raced || partition != c.Owner.IdentityId || !writes.Any(w => w.Key.StartsWith("c_", StringComparison.Ordinal))) return;
            raced = true;
            await c.F.Diary.Put(c.Owner.IdentityId, c.Log.Id, c.F.Input(version: c.Log.Version));
        };
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiException>(() => Reply(c, c.Friend, "Racing"))).Status);
        Assert.True(raced);
        Assert.Empty(await StoredComments(c));
    }
}
