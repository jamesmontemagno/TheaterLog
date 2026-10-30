using System.Net;

namespace TheaterLog.Client.Tests;

public sealed class ReactionTests
{
    private static FeedItem FriendVisit(IReadOnlyList<FeedReaction>? reactions = null) =>
        new("feed-1", "friend", "Sam", TestData.Film, TestData.Start, 8, "liked", "Great", null, TestData.Start)
        {
            Reactions = reactions ?? [new FeedReaction("friend-2", "Priya", ReactionKinds.Popcorn)]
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
    public async Task ReactingSetsSwapsAndClearsThroughTheApiAndCache()
    {
        await using var harness = await CreateAsync(FriendVisit());

        var set = await harness.Session.ReactAsync(harness.State.Feed.Single(), ReactionKinds.Heart);
        Assert.Contains(set, r => r.IdentityId == TestData.User.IdentityId && r.Kind == ReactionKinds.Heart);
        Assert.Equal(set, harness.State.Feed.Single().Reactions);
        var put = Assert.Single(harness.Server.Requests(HttpMethod.Put, "groups/group-a/viewings/friend/feed-1/reaction"));
        Assert.Contains("\"kind\":\"heart\"", put.Body);

        await harness.Session.ReactAsync(harness.State.Feed.Single(), ReactionKinds.Clap);
        Assert.Equal(ReactionKinds.Clap, ReactionPresentation.Mine(harness.State.Feed.Single().Reactions, TestData.User.IdentityId));

        var cleared = await harness.Session.ReactAsync(harness.State.Feed.Single(), ReactionKinds.Clap);
        Assert.DoesNotContain(cleared, r => r.IdentityId == TestData.User.IdentityId);
        Assert.Single(harness.Server.Requests(HttpMethod.Delete, "groups/group-a/viewings/friend/feed-1/reaction"));
        Assert.Equal("Priya", Assert.Single(harness.State.Feed.Single().Reactions).DisplayName);
    }

    [Fact]
    public async Task OptimisticReactionIsPublishedBeforeTheServerAnswers()
    {
        await using var harness = await CreateAsync(FriendVisit());
        var seen = new List<IReadOnlyList<FeedReaction>>();
        harness.Session.StateChanged += (_, state) => seen.Add(state.Feed.Single().Reactions);

        await harness.Session.ReactAsync(harness.State.Feed.Single(), ReactionKinds.Wow);

        Assert.Contains(seen[0], r => r.IdentityId == TestData.User.IdentityId && r.DisplayName == "Alex" && r.Kind == ReactionKinds.Wow);
    }

    [Fact]
    public async Task FailedReactionRevertsTheCachedFeed()
    {
        var original = FriendVisit();
        await using var harness = await CreateAsync(original);
        harness.Server.Offline = true;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Session.ReactAsync(harness.State.Feed.Single(), ReactionKinds.Laugh));

        Assert.Contains("connection", error.Message);
        Assert.Equal(original.Reactions, harness.State.Feed.Single().Reactions);
    }

    [Fact]
    public async Task MissingVisitIsReportedAndReverted()
    {
        await using var harness = await CreateAsync(FriendVisit());
        harness.Server.Intercept = r => r.Path.EndsWith("/reaction", StringComparison.Ordinal)
            ? TestData.Error(HttpStatusCode.NotFound, "not_found") : null;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Session.ReactAsync(harness.State.Feed.Single(), ReactionKinds.Sad));

        Assert.DoesNotContain(harness.State.Feed.Single().Reactions, r => r.IdentityId == TestData.User.IdentityId);
    }

    [Fact]
    public async Task OwnVisitsAndUnknownKindsAreRejectedLocally()
    {
        await using var harness = await CreateAsync(FriendVisit() with { IdentityId = TestData.User.IdentityId });

        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Session.ReactAsync(harness.State.Feed.Single(), ReactionKinds.Heart));
        await Assert.ThrowsAsync<ArgumentException>(() => harness.Session.ReactAsync(harness.State.Feed.Single(), "thumbs"));
        Assert.Empty(harness.Server.Requests(HttpMethod.Put, "groups/"));
    }

    [Fact]
    public async Task CachedFeedKeepsReactionsAcrossReload()
    {
        await using var harness = await CreateAsync(FriendVisit());

        var reopened = await harness.Session.Store.SnapshotAsync(TestData.User.IdentityId, DiaryMath.SharingSignature(TestData.Circle));

        Assert.Equal("Priya", Assert.Single(Assert.Single(reopened.Feed).Reactions).DisplayName);
    }

    [Fact]
    public void PresentationGroupsInFixedOrderAndIgnoresUnknownKinds()
    {
        IReadOnlyList<FeedReaction> reactions =
        [
            new("b", "Priya", ReactionKinds.Clap),
            new("me", "Alex", ReactionKinds.Popcorn),
            new("c", "Jordan", ReactionKinds.Popcorn),
            new("d", "Kai", "sparkles")
        ];

        var groups = ReactionPresentation.Group(reactions, "me");

        Assert.Equal([ReactionKinds.Popcorn, ReactionKinds.Clap], groups.Select(g => g.Kind));
        Assert.Equal(["You", "Jordan"], groups[0].Names);
        Assert.True(groups[0].Mine);
        Assert.Equal("🍿", groups[0].Emoji);
        Assert.Null(ReactionPresentation.Toggle(reactions, "me", ReactionKinds.Popcorn));
        Assert.Equal(ReactionKinds.Heart, ReactionPresentation.Toggle(reactions, "me", ReactionKinds.Heart));
        Assert.DoesNotContain(ReactionPresentation.Apply(reactions, "me", "Alex", null), r => r.IdentityId == "me");
    }

    [Fact]
    public async Task DemoCircleShowsSeededReactionsAndAcceptsYours()
    {
        await using var session = await ClientSession.CreateDemoAsync(new ManualClock(TestData.Start), automaticSync: false);
        var sam = session.State.Feed.Single(f => f.Id == "demo-sam-arrival");
        Assert.Equal(["Priya", "Jordan"], sam.Reactions.Select(r => r.DisplayName));

        var result = await session.ReactAsync(sam, ReactionKinds.Popcorn);

        Assert.Equal(3, result.Count);
        Assert.Equal(ReactionKinds.Popcorn, ReactionPresentation.Mine(session.State.Feed.Single(f => f.Id == sam.Id).Reactions, DemoCatalog.IdentityId));
        var own = session.State.Feed.First(f => f.IdentityId == DemoCatalog.IdentityId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ReactAsync(own, ReactionKinds.Heart));
    }
}
