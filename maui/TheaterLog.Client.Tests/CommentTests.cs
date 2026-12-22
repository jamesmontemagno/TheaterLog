using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TheaterLog.Client.Tests;

public sealed class CommentTests
{
    private static readonly FeedComment PriyaReply = new("reply-1", "friend-2", "Priya", "So good", TestData.Start.AddMinutes(-5));

    private static FeedItem FriendVisit(IReadOnlyList<FeedComment>? comments = null) =>
        new("feed-1", "friend", "Sam", TestData.Film, TestData.Start, 8, "liked", "Great", null, TestData.Start)
        {
            Comments = comments ?? [PriyaReply]
        };

    private static async Task<Harness> CreateAsync(FeedItem item)
    {
        var harness = await Harness.CreateAsync();
        harness.Server.Group = TestData.Circle;
        harness.Server.Feed.Add(item);
        await harness.Session.SyncAsync();
        return harness;
    }

    [Fact]
    public async Task ReplyingAndDeletingGoThroughTheApiAndCache()
    {
        await using var harness = await CreateAsync(FriendVisit());

        var replied = await harness.Session.CommentAsync(harness.State.Feed.Single(), "  Same row next time?  ");

        Assert.Equal(["So good", "Same row next time?"], replied.Select(c => c.Text));
        Assert.Equal(replied, harness.State.Feed.Single().Comments);
        var mine = replied[1];
        Assert.True(Guid.TryParseExact(mine.Id, "D", out _));
        var put = Assert.Single(harness.Server.Requests(HttpMethod.Put, $"groups/group-a/viewings/friend/feed-1/comments/{mine.Id}"));
        Assert.Equal("{\"text\":\"Same row next time?\"}", put.Body);

        var remaining = await harness.Session.DeleteCommentAsync(harness.State.Feed.Single(), mine);

        Assert.Equal([PriyaReply], remaining);
        Assert.Single(harness.Server.Requests(HttpMethod.Delete, $"groups/group-a/viewings/friend/feed-1/comments/{mine.Id}"));
        var reopened = await harness.Session.Store.SnapshotAsync(TestData.User.IdentityId, DiaryMath.SharingSignature(TestData.Circle));
        Assert.Equal([PriyaReply], Assert.Single(reopened.Feed).Comments);
    }

    [Fact]
    public async Task OptimisticReplyIsPublishedBeforeTheServerAnswers()
    {
        await using var harness = await CreateAsync(FriendVisit());
        var seen = new List<IReadOnlyList<FeedComment>>();
        harness.Session.StateChanged += (_, state) => seen.Add(state.Feed.Single().Comments);

        await harness.Session.CommentAsync(harness.State.Feed.Single(), "On my way");

        Assert.Contains(seen[0], c => c.IdentityId == TestData.User.IdentityId && c.DisplayName == "Alex" && c.Text == "On my way");
    }

    [Fact]
    public async Task FailedReplyIsWithdrawnAndCanBeRetriedWithTheSameId()
    {
        await using var harness = await CreateAsync(FriendVisit());
        harness.Server.Offline = true;
        var id = Guid.NewGuid().ToString("D");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Session.CommentAsync(harness.State.Feed.Single(), "Lost reply", id));

        Assert.Contains("connection", error.Message);
        Assert.Equal([PriyaReply], harness.State.Feed.Single().Comments);
        harness.Server.Offline = false;
        var retried = await harness.Session.CommentAsync(harness.State.Feed.Single(), "Lost reply", id);
        Assert.Equal(id, retried[^1].Id);
        Assert.Equal(2, harness.Server.Requests(HttpMethod.Put, $"groups/group-a/viewings/friend/feed-1/comments/{id}").Count());
    }

    [Fact]
    public async Task FailedDeleteRestoresTheReplyAndServerErrorsAreExplained()
    {
        await using var harness = await CreateAsync(FriendVisit() with { IdentityId = TestData.User.IdentityId });
        harness.Server.Intercept = r => r.Path.Contains("/comments/", StringComparison.Ordinal)
            ? r.Method == HttpMethod.Delete ? TestData.Error(HttpStatusCode.NotFound, "not_found")
            : TestData.Error(HttpStatusCode.Conflict, "comment_limit", "A visit can have at most 30 replies.") : null;

        // The author of a visit may delete anyone's reply on it.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Session.DeleteCommentAsync(harness.State.Feed.Single(), PriyaReply));
        Assert.Equal([PriyaReply], harness.State.Feed.Single().Comments);
        var full = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Session.CommentAsync(harness.State.Feed.Single(), "One more"));
        Assert.Equal("A visit can have at most 30 replies.", full.Message);
        Assert.Equal([PriyaReply], harness.State.Feed.Single().Comments);
    }

    [Fact]
    public async Task InvalidRepliesAndOthersRepliesOnFriendsVisitsAreRejectedLocally()
    {
        await using var harness = await CreateAsync(FriendVisit());

        await Assert.ThrowsAsync<ArgumentException>(() => harness.Session.CommentAsync(harness.State.Feed.Single(), "   "));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            harness.Session.CommentAsync(harness.State.Feed.Single(), new string('a', CommentLimits.MaxLength + 1)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Session.DeleteCommentAsync(harness.State.Feed.Single(), PriyaReply));
        Assert.DoesNotContain(harness.Server.Log, r => r.Path.Contains("/comments/", StringComparison.Ordinal));
    }

    [Fact]
    public void FeedItemsCachedBeforeRepliesOrReactionsReadAsEmptyThreads()
    {
        var json = JsonSerializer.Serialize(FriendVisit(), ClientJson.Default.FeedItem);
        var legacy = Regex.Replace(json, ",\"(reactions|comments)\":\\[[^\\]]*\\]", "");
        Assert.DoesNotContain("comments", legacy);

        var item = JsonSerializer.Deserialize(legacy, ClientJson.Default.FeedItem)!;

        Assert.Empty(item.Comments);
        Assert.Empty(item.Reactions);
        Assert.Empty(CommentPresentation.Visible(item.Comments, expanded: false));
    }

    [Fact]
    public void PresentationCollapsesLongThreadsAndFormatsAges()
    {
        var thread = Enumerable.Range(1, 5).Select(i => PriyaReply with { Id = $"r{i}", Text = $"Reply {i}" }).ToList();

        Assert.Equal(["Reply 3", "Reply 4", "Reply 5"], CommentPresentation.Visible(thread, expanded: false).Select(c => c.Text));
        Assert.Equal(5, CommentPresentation.Visible(thread, expanded: true).Count);
        Assert.Equal("You", CommentPresentation.Author(PriyaReply, "friend-2"));
        Assert.True(CommentPresentation.CanDelete(FriendVisit() with { IdentityId = "me" }, PriyaReply, "me"));
        Assert.False(CommentPresentation.CanDelete(FriendVisit(), PriyaReply, "me"));
        Assert.Equal("now", CommentPresentation.Age(TestData.Start, TestData.Start.AddSeconds(30)));
        Assert.Equal("5m", CommentPresentation.Age(TestData.Start, TestData.Start.AddMinutes(5)));
        Assert.Equal("3h", CommentPresentation.Age(TestData.Start, TestData.Start.AddHours(3)));
        Assert.Equal("2d", CommentPresentation.Age(TestData.Start, TestData.Start.AddDays(2)));
        Assert.Null(CommentPresentation.Normalize(" \n "));
    }

    [Fact]
    public void DraftsKeepOneIdPerUnchangedReplyUntilSent()
    {
        var drafts = new ReplyDrafts();

        var first = drafts.Prepare("feed-1", "Hello");
        Assert.Equal(first, drafts.Prepare("feed-1", "Hello"));
        Assert.Equal("Hello", drafts.Text("feed-1"));
        var edited = drafts.Prepare("feed-1", "Hello there");
        Assert.NotEqual(first, edited);

        drafts.Sent("feed-1", first);
        Assert.Equal("Hello there", drafts.Text("feed-1"));
        drafts.Sent("feed-1", edited);
        Assert.Equal("", drafts.Text("feed-1"));
    }

    [Fact]
    public async Task DemoCircleShowsSeededRepliesAndAcceptsYours()
    {
        await using var session = await ClientSession.CreateDemoAsync(new ManualClock(TestData.Start), automaticSync: false);
        var sam = session.State.Feed.Single(f => f.Id == "demo-sam-arrival");
        Assert.Equal(["Priya", "Jordan"], sam.Comments.Select(c => c.DisplayName));

        var replies = await session.CommentAsync(sam, "Count me in");
        Assert.Equal(3, replies.Count);
        Assert.Equal("Count me in", session.State.Feed.Single(f => f.Id == sam.Id).Comments[^1].Text);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.DeleteCommentAsync(sam, sam.Comments[0]));

        var own = session.State.Feed.Single(f => f.Id == "demo-alex-arrival-rewatch");
        Assert.Empty(await session.DeleteCommentAsync(own, Assert.Single(own.Comments)));
    }
}
