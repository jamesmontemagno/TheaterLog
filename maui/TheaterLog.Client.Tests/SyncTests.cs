using System.Net;
using System.Text.Json;

namespace TheaterLog.Client.Tests;

public sealed class SyncTests
{
    [Fact]
    public async Task TransientFailureBacksOffUntilRetryNow()
    {
        await using var harness = await Harness.CreateAsync();
        var id = await harness.Session.SaveViewingAsync(TestData.Visit());
        harness.Server.Intercept = r => r.Method == HttpMethod.Put ? TestData.Error(HttpStatusCode.ServiceUnavailable) : null;

        await Assert.ThrowsAsync<ApiException>(() => harness.Session.SyncAsync());
        var queued = Assert.Single(harness.State.Outbox);
        Assert.Equal(1, queued.Attempts);
        Assert.Equal(TestData.Start.AddSeconds(2), queued.NextAttemptAt);
        Assert.Equal(EntryStatus.Pending, harness.Entry(id).Status);
        harness.Server.Intercept = null;

        await harness.Session.SyncAsync();
        Assert.Single(harness.Server.Requests(HttpMethod.Put, "viewings/"));
        Assert.Single(harness.State.Outbox);

        await harness.Session.RetryNowAsync();
        Assert.Equal(2, harness.Server.Requests(HttpMethod.Put, "viewings/").Count());
        Assert.Empty(harness.State.Outbox);
        Assert.Equal(EntryStatus.Synced, harness.Entry(id).Status);
    }

    [Fact]
    public async Task LostResponseReplaysTheIdenticalMutationAfterRestart()
    {
        await using var harness = await Harness.CreateAsync();
        var id = await harness.Session.SaveViewingAsync(TestData.Visit());
        harness.Server.LoseResponse = r => r.Method == HttpMethod.Put;

        await Assert.ThrowsAsync<HttpRequestException>(() => harness.Session.SyncAsync());
        Assert.False(harness.State.Sync.IsOnline);
        harness.Server.LoseResponse = null;
        await harness.RestartAsync();
        await harness.Session.RetryNowAsync();

        var puts = harness.Server.Requests(HttpMethod.Put, "viewings/").ToList();
        Assert.Equal(2, puts.Count);
        Assert.Equal(puts[0].Body, puts[1].Body);
        Assert.Single(harness.Server.Viewings);
        Assert.Equal(EntryStatus.Synced, harness.Entry(id).Status);
        Assert.True(harness.State.Sync.IsOnline);
    }

    [Fact]
    public async Task CreateEditDeleteWhileOfflineNeverReachesTheServer()
    {
        await using var harness = await Harness.CreateAsync();
        var id = await harness.Session.SaveViewingAsync(TestData.Visit());
        await harness.Session.SaveViewingAsync(TestData.Visit(id: id, review: "Edited"));
        Assert.Equal("Edited", harness.Entry(id).Value.Review);
        Assert.Equal(2, harness.State.PendingCount);

        await harness.Session.DeleteViewingAsync(id);
        await harness.Session.SyncAsync();

        Assert.Empty(harness.State.Diary);
        Assert.Empty(harness.State.Outbox);
        Assert.Empty(harness.Server.Requests(HttpMethod.Put, "viewings/"));
        Assert.Empty(harness.Server.Requests(HttpMethod.Delete, "viewings/"));
    }

    [Fact]
    public async Task QueuedEditThenDeleteChainVersionsAfterAcknowledgement()
    {
        await using var harness = await Harness.CreateAsync();
        var id = await harness.Session.SaveViewingAsync(TestData.Visit());
        await harness.Session.SyncAsync();
        var synced = harness.Entry(id).Value;

        await harness.Session.SaveViewingAsync(TestData.Visit(id: id, review: "Edited", baseVersion: synced.Version));
        await harness.Session.DeleteViewingAsync(id);
        Assert.Empty(harness.State.Diary);
        await harness.Session.SyncAsync();

        var put = harness.Server.Requests(HttpMethod.Put, "viewings/").Last();
        var delete = Assert.Single(harness.Server.Requests(HttpMethod.Delete, "viewings/"));
        Assert.Equal("v1", JsonSerializer.Deserialize(put.Body, ClientJson.Default.PutViewing)!.ExpectedVersion);
        Assert.Equal("v2", JsonSerializer.Deserialize(delete.Body, ClientJson.Default.DeleteViewing)!.ExpectedVersion);
        Assert.True(harness.Server.Viewings[id].Deleted);
        Assert.Empty(harness.State.Outbox);
        Assert.Empty(harness.State.Diary);
    }

    [Fact]
    public async Task OneConflictDoesNotStopOtherVisitsFromSyncing()
    {
        await using var harness = await Harness.CreateAsync();
        var first = await harness.Session.SaveViewingAsync(TestData.Visit());
        await harness.Session.SyncAsync();
        harness.Server.RemoteSave(harness.Server.Viewings[first] with { Review = "From another phone" });

        await harness.Session.SaveViewingAsync(TestData.Visit(id: first, review: "Local edit", baseVersion: "v1"));
        var second = await harness.Session.SaveViewingAsync(TestData.Visit(TestData.SecondFilm));
        await harness.Session.SyncAsync();

        Assert.Equal(EntryStatus.Conflict, harness.Entry(first).Status);
        Assert.Equal("Local edit", harness.Entry(first).Value.Review);
        Assert.Equal("From another phone", harness.Entry(first).Server!.Review);
        Assert.Equal(EntryStatus.Synced, harness.Entry(second).Status);
        Assert.Equal(1, harness.State.AttentionCount);
        Assert.Equal(0, harness.State.PendingCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConflictCanKeepLocalOrTakeServerCopy(bool keepLocal)
    {
        await using var harness = await Harness.CreateAsync();
        var id = await harness.Session.SaveViewingAsync(TestData.Visit());
        await harness.Session.SyncAsync();
        harness.Server.RemoteSave(harness.Server.Viewings[id] with { Review = "Remote" });
        await harness.Session.SaveViewingAsync(TestData.Visit(id: id, review: "Local", baseVersion: "v1"));
        await harness.Session.SyncAsync();

        await harness.Session.ResolveAsync(id, keepLocal);
        await harness.Session.SyncAsync();

        var expected = keepLocal ? "Local" : "Remote";
        Assert.Equal(expected, harness.Entry(id).Value.Review);
        Assert.Equal(expected, harness.Server.Viewings[id].Review);
        Assert.Equal(EntryStatus.Synced, harness.Entry(id).Status);
        Assert.Empty(harness.State.Attention);
    }

    [Fact]
    public async Task KeepingAnEditDeletedElsewhereCreatesANewPrivateVisit()
    {
        await using var harness = await Harness.CreateAsync();
        var id = await harness.Session.SaveViewingAsync(TestData.Visit());
        await harness.Session.SyncAsync();
        await harness.Session.SaveViewingAsync(TestData.Visit(id: id, review: "Keep me", baseVersion: "v1"));
        harness.Server.RemoteDelete(id);

        await harness.Session.SyncAsync();
        var conflicted = Assert.Single(harness.State.Attention);
        Assert.Equal(EntryStatus.Conflict, conflicted.Status);
        Assert.True(conflicted.Server!.Deleted);

        await harness.Session.ResolveAsync(id, keepLocal: true);
        await harness.Session.SyncAsync();

        var kept = Assert.Single(harness.State.Diary);
        Assert.NotEqual(id, kept.Id);
        Assert.Equal("Keep me", kept.Value.Review);
        Assert.Null(kept.Value.GroupId);
        Assert.Equal(EntryStatus.Synced, kept.Status);
        Assert.False(harness.Server.Viewings[kept.Id].Deleted);
    }

    [Fact]
    public async Task ResolveRequiresAFreshPullAfterRestart()
    {
        await using var harness = await Harness.CreateAsync();
        var id = await harness.Session.SaveViewingAsync(TestData.Visit());
        harness.Server.Intercept = r => r.Method == HttpMethod.Put ? TestData.Error(HttpStatusCode.Conflict, "conflict") : null;
        await harness.Session.SyncAsync();
        harness.Server.Intercept = null;
        Assert.Equal(EntryStatus.Conflict, harness.Entry(id).Status);

        await harness.RestartAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Session.ResolveAsync(id, keepLocal: true));
        Assert.Contains("Reconnect and sync", error.Message);

        await harness.Session.SyncAsync();
        await harness.Session.ResolveAsync(id, keepLocal: false);

        Assert.Empty(harness.State.Diary);
        Assert.Empty(harness.State.Outbox);
    }

    [Fact]
    public async Task StorageFailureBeforeSendingLeavesNothingOnTheWire()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Session.SaveViewingAsync(TestData.Visit());
        harness.Session.Store.BeforeCommit = op => { if (op == "update-mutation") throw new IOException("Disk full."); };

        await Assert.ThrowsAsync<StorageException>(() => harness.Session.SyncAsync());

        Assert.Empty(harness.Server.Requests(HttpMethod.Put, "viewings/"));
        Assert.Single(harness.State.Outbox);
    }

    [Fact]
    public async Task StorageFailureAfterSendingReplaysSafely()
    {
        await using var harness = await Harness.CreateAsync();
        var id = await harness.Session.SaveViewingAsync(TestData.Visit());
        harness.Session.Store.BeforeCommit = op => { if (op == "acknowledge") throw new IOException("Disk full."); };

        await Assert.ThrowsAsync<StorageException>(() => harness.Session.SyncAsync());
        harness.Session.Store.BeforeCommit = null;
        await harness.RestartAsync();
        await harness.Session.RetryNowAsync();

        var puts = harness.Server.Requests(HttpMethod.Put, "viewings/").ToList();
        Assert.Equal(2, puts.Count);
        Assert.Equal(puts[0].Body, puts[1].Body);
        Assert.Equal(EntryStatus.Synced, harness.Entry(id).Status);
        Assert.Equal("v1", harness.Entry(id).Value.Version);
    }

    [Fact]
    public async Task MembershipChangeBlocksSharedVisitUntilKeptPrivately()
    {
        await using var harness = await Harness.CreateAsync();
        harness.Server.Group = TestData.Circle;
        await harness.Session.SyncAsync();
        var id = await harness.Session.SaveViewingAsync(TestData.Visit(share: true));
        harness.Server.Group = TestData.Circle with { MembershipId = "membership-rejoined" };

        await harness.Session.SyncAsync();

        Assert.Equal(EntryStatus.Blocked, harness.Entry(id).Status);
        Assert.Empty(harness.Server.Requests(HttpMethod.Put, "viewings/"));

        await harness.Session.ResolveAsync(id, keepLocal: true);
        await harness.Session.SyncAsync();

        var put = Assert.Single(harness.Server.Requests(HttpMethod.Put, "viewings/"));
        Assert.Contains("\"groupId\":null", put.Body);
        Assert.Equal(EntryStatus.Synced, harness.Entry(id).Status);
    }

    [Fact]
    public async Task SharedVisitCanStillBeDeletedAfterLeavingTheCircle()
    {
        await using var harness = await Harness.CreateAsync();
        harness.Server.Group = TestData.Circle;
        await harness.Session.SyncAsync();
        var id = await harness.Session.SaveViewingAsync(TestData.Visit(share: true));
        await harness.Session.SyncAsync();
        harness.Server.Group = null;
        await harness.Session.SyncAsync();

        await harness.Session.DeleteViewingAsync(id);
        await harness.Session.SyncAsync();

        Assert.Empty(harness.State.Attention);
        Assert.True(harness.Server.Viewings[id].Deleted);
    }

    [Fact]
    public async Task SyncPagesThroughLargeHistoryAndResumesFromPersistedCursor()
    {
        await using var harness = await Harness.CreateAsync();
        for (var i = 0; i < 250; i++)
            harness.Server.RemoteSave(new Viewing($"remote-{i:000}", TestData.Film.Id, TestData.Start, null, null, null, null,
                null, null, "", TestData.Start, false));

        await harness.Session.SyncAsync();
        Assert.Equal(3, harness.Server.Requests(HttpMethod.Get, "sync").Count());
        Assert.Equal(250, harness.State.Diary.Count);
        Assert.Equal("250", (await harness.Session.Store.ScopeAsync(TestData.User.IdentityId)).SyncCursor);

        await harness.RestartAsync();
        harness.Server.Log.Clear();
        await harness.Session.SyncAsync();

        var resumed = Assert.Single(harness.Server.Requests(HttpMethod.Get, "sync"));
        Assert.Contains("cursor=250", resumed.Query);
    }

    [Fact]
    public async Task StaleCursorRestartsFromTheBeginningOnce()
    {
        await using var harness = await Harness.CreateAsync();
        var id = await harness.Session.SaveViewingAsync(TestData.Visit());
        await harness.Session.SyncAsync();
        harness.Server.Events.Clear();
        harness.Server.Log.Clear();

        await harness.Session.SyncAsync();

        var pulls = harness.Server.Requests(HttpMethod.Get, "sync").ToList();
        Assert.Equal(2, pulls.Count);
        Assert.Contains("cursor=1", pulls[0].Query);
        Assert.DoesNotContain("cursor=", pulls[1].Query);
        Assert.Equal(EntryStatus.Synced, harness.Entry(id).Status);
    }

    [Fact]
    public async Task ValidationRejectsImpossibleVisits()
    {
        await using var harness = await Harness.CreateAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => harness.Session.SaveViewingAsync(TestData.Visit(rating: 11)));
        await Assert.ThrowsAsync<ArgumentException>(() => harness.Session.SaveViewingAsync(TestData.Visit() with { Reaction = "meh" }));
        await Assert.ThrowsAsync<ArgumentException>(() => harness.Session.SaveViewingAsync(TestData.Visit(review: new string('x', 4001))));
        await Assert.ThrowsAsync<ArgumentException>(() => harness.Session.SaveViewingAsync(TestData.Visit(location: new string('x', 161))));
        await Assert.ThrowsAsync<ArgumentException>(() => harness.Session.SaveViewingAsync(TestData.Visit() with { SeenDate = TestData.Start.AddDays(3) }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Session.SaveViewingAsync(TestData.Visit(share: true)));
        Assert.Empty(harness.State.Diary);
    }

    [Fact]
    public async Task FeedLoadsInPagesAndClearsWhenTheCircleIsGone()
    {
        await using var harness = await Harness.CreateAsync();
        harness.Server.Group = TestData.Circle;
        for (var i = 0; i < 60; i++)
            harness.Server.Feed.Add(new FeedItem($"feed-{i:00}", "friend", "Sam", TestData.Film, TestData.Start.AddDays(-i),
                8, "liked", null, null, TestData.Start));

        await harness.Session.SyncAsync();
        Assert.Equal(50, harness.State.Feed.Count);
        Assert.True(harness.State.FeedHasMore);

        await harness.Session.LoadMoreFeedAsync();
        Assert.Equal(60, harness.State.Feed.Count);
        Assert.False(harness.State.FeedHasMore);

        harness.Server.Group = null;
        await harness.Session.SyncAsync();
        Assert.Null(harness.State.Group);
        Assert.Empty(harness.State.Feed);
    }
}
