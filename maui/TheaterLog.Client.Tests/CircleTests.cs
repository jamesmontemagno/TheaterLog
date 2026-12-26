using System.Net;
using System.Text.Json;
using SQLite;

namespace TheaterLog.Client.Tests;

public sealed class CircleTests
{
    private static readonly Group A = TestData.Circle;
    private static readonly Group B = new("group-b", "Family", "lee", null, "member-b",
        [new("lee", "Lee"), new(TestData.User.IdentityId, "Al")]);

    private static async Task<Harness> Open()
    {
        var h = await Harness.CreateAsync();
        h.Server.Group = A;
        h.Server.Groups = [A, B];
        await h.Session.SyncAsync();
        return h;
    }

    [Fact]
    public async Task EmptyArrayOverridesLegacyAndLossRequiresPersistentChoiceEvenWithOneLeft()
    {
        await using var h = await Open();
        Assert.True(h.State.NeedsSelection);
        Assert.Null(h.State.Group);
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Session.SaveViewingAsync(TestData.Visit(share: true)));
        var visit = await h.Session.SaveViewingAsync(TestData.Visit());
        await h.Session.SelectGroupAsync(A);
        h.Server.Groups = [A];
        await h.Session.SyncAsync();
        Assert.Equal(A.Id, h.State.Group!.Id);
        h.Server.Groups = [B];
        await h.Session.SyncAsync();
        await h.RestartAsync();
        await h.Session.SyncAsync();
        Assert.True(h.State.NeedsSelection);
        Assert.Null(h.State.Group);
        Assert.Null(h.Entry(visit).Value.GroupId);
        await h.Session.SelectGroupAsync(B);
        await h.RestartAsync();
        Assert.Equal(B.Id, h.State.Group!.Id);
        h.Server.Groups = [];
        await h.Session.SyncAsync();
        Assert.True(h.State.SupportsCircles);
        Assert.Empty(h.State.Groups);
        Assert.Null(h.State.Group);
    }

    [Fact]
    public async Task LegacyUpgradeKeepsSelectionCursorDiaryAndExactWishlistIntent()
    {
        var id = TestData.User.IdentityId;
        var intent = new WishlistIntent(123, true, "mutation", new(A.MembershipId, true, "v1", "mutation"));
        await using var h = await Harness.CreateAsync(beforeOpen: h =>
        {
            using var db = new SQLiteConnection(h.DatabasePath);
            db.CreateTable<MetaRow>();
            db.Insert(new MetaRow { Key = "schema", Value = "3" });
            db.Execute("CREATE TABLE identity_scope (IdentityId TEXT PRIMARY KEY, GroupJson TEXT, SyncCursor TEXT, FeedCursor TEXT)");
            db.Execute("INSERT INTO identity_scope VALUES (?,?,?,?)", id, JsonSerializer.Serialize(A, ClientJson.Default.Group), "0", "next");
            db.CreateTable<SharedWishlistRow>();
            db.Insert(new SharedWishlistRow { IdentityId = id, Json = JsonSerializer.Serialize(
                new SharedWishlistData { GroupId = A.Id, MembershipId = A.MembershipId, Pending = [intent] },
                ClientJson.Default.SharedWishlistData) });
            db.CreateTable<FeedRow>();
            var item = new FeedItem("visit", "lee", "Lee", TestData.Film, TestData.Start, 8, null, null, null, TestData.Start);
            db.Insert(new FeedRow { Key = $"{id}/visit", ItemId = item.Id, IdentityId = id, Signature = DiaryMath.SharingSignature(A),
                Json = JsonSerializer.Serialize(item, ClientJson.Default.FeedItem) });
            return Task.CompletedTask;
        });
        Assert.Equal(A.Id, h.State.Group!.Id);
        Assert.False(h.State.SupportsCircles);
        Assert.False(h.State.CanAddCircle);
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Session.JoinGroupAsync("invite", "Alex"));
        var visit = await h.Session.SaveViewingAsync(TestData.Visit());
        await h.RestartAsync();
        Assert.Equal(intent, Assert.Single(h.State.SharedWishlist.Pending));
        Assert.Equal("next", (await h.Session.Store.ScopeAsync(id)).FeedCursor);
        Assert.Equal("visit", Assert.Single(h.State.Feed).Id);
        Assert.Equal(EntryStatus.Pending, h.Entry(visit).Status);
        await h.Session.Store.ReconcileAsync(new Me(id, B, [B, A]));
        await h.RestartAsync();
        Assert.True(h.State.SupportsCircles);
        Assert.Equal(A.Id, h.State.Group!.Id);
        Assert.Equal(intent, Assert.Single(h.State.SharedWishlist.Pending));
    }

    [Fact]
    public async Task LostPutReplaysToOriginalAudienceAfterRestartAndEditingDoesNotMoveIt()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        var draft = TestData.Visit(share: true) with { Audience = h.State.AudienceFor(null) };
        var id = await h.Session.SaveViewingAsync(draft);
        h.Server.LoseResponse = r => r.Path.StartsWith("viewings/", StringComparison.Ordinal);
        await Assert.ThrowsAsync<HttpRequestException>(() => h.Session.SyncAsync());
        await h.Session.SelectGroupAsync(B);
        Assert.Equal(1, h.State.PendingCount);
        Assert.Equal(A.Id, h.State.Destination(h.Entry(id).Value)?.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Session.SaveViewingAsync(draft));
        await h.RestartAsync();
        h.Server.LoseResponse = null;
        await h.Session.RetryNowAsync();
        var puts = h.Server.Requests(HttpMethod.Put, "viewings/").ToArray();
        Assert.Equal(2, puts.Length);
        Assert.Equal(puts[0].Body, puts[1].Body);
        var audience = h.State.AudienceFor(h.Entry(id).Value);
        Assert.Equal(A.Name, audience.Name);
        await h.Session.SaveViewingAsync(TestData.Visit(id: id, share: true, review: "Edited") with { Audience = audience });
        var newer = await h.Session.SaveViewingAsync(TestData.Visit(share: true));
        await h.Session.SyncAsync();
        Assert.True(h.Server.Viewings[id].IsShared(A));
        Assert.True(h.Server.Viewings[newer].IsShared(B));
        await h.Session.SaveViewingAsync(TestData.Visit(id: id));
        await h.Session.SyncAsync();
        Assert.Null(h.Server.Viewings[id].GroupId);
        Assert.True(h.Server.Viewings[newer].IsShared(B));
    }

    [Fact]
    public async Task DemoKeepsTwoIndependentWishlistMutationsAndFeeds()
    {
        await using var s = await ClientSession.CreateDemoAsync(automaticSync: false);
        Assert.Equal(2, s.State.Groups.Count);
        var movie = DemoCatalog.Movies.Last();
        var original = s.State.Feed.First();
        await s.ShareWishlistAsync(movie, true);
        await s.SelectGroupAsync(DemoCatalog.Family);
        Assert.Empty(s.State.Feed);
        Assert.Empty(s.State.SharedWishlist.Pending);
        Assert.True(s.State.HasUnsyncedWork);
        await s.ShareWishlistAsync(movie, true);
        Assert.Equal(2, s.State.PendingWishlistCount);
        await s.SyncAsync();
        Assert.Equal(0, s.State.PendingWishlistCount);
        Assert.True(s.State.SharedWishlist.Own[movie.Id].Shared);
        Assert.Equal("Lee", Assert.Single(s.State.Feed).DisplayName);
        await s.ShareWishlistAsync(movie, false);
        await s.SelectGroupAsync(DemoCatalog.Group);
        Assert.Equal(original.Id, s.State.Feed.First().Id);
        await s.SyncAsync();
        Assert.True(s.State.SharedWishlist.Own[movie.Id].Shared);
        await s.SelectGroupAsync(DemoCatalog.Family);
        Assert.False(s.State.SharedWishlist.Own[movie.Id].Shared);
        Assert.Empty(s.State.SharedWishlist.Pending);
    }

    [Theory]
    [InlineData("feed")]
    [InlineData("wishlist")]
    [InlineData("movies/123/stats")]
    public async Task DelayedReadCannotApplyAfterRoundTripToOtherCircle(string path)
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Server.AfterResponse = async r =>
        {
            if (r.Path != $"groups/{A.Id}/{path}") return;
            entered.TrySetResult();
            await resume.Task;
        };
        var draft = TestData.Visit(share: true) with { Audience = h.State.AudienceFor(null) };
        var read = path switch
        {
            "feed" => h.Session.RefreshFeedAsync(),
            "wishlist" => h.Session.RefreshWishlistAsync(),
            _ => h.Session.StatsAsync(123)
        };
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await h.Session.SelectGroupAsync(B);
            if (path == "feed")
            {
                h.Server.Group = B;
                await h.Session.SyncAsync().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(h.State.FeedLoaded);
            }
            await h.Session.SelectGroupAsync(A);
        }
        finally { resume.SetResult(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        Assert.False(h.State.FeedLoaded);
        Assert.False(h.State.SharedWishlist.Loaded);
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Session.SaveViewingAsync(draft));
        Assert.Empty(h.State.Outbox);
    }

    [Fact]
    public async Task InactiveManagementDoesNotSwitchOrDropUnrelatedSharesAndRejectsStaleTarget()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(B);
        var id = await h.Session.SaveViewingAsync(TestData.Visit(share: true));
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        await h.Session.RenameGroupAsync("Friday Crew", target: A);
        Assert.Equal(B.Id, h.State.Group!.Id);
        var renamed = h.State.Groups.Single(g => g.Id == A.Id);
        Assert.Equal("Friday Crew", renamed.Name);
        h.Server.Groups = [renamed, B];
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Session.LeaveGroupAsync(true, target: A));
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Session.SetInviteAsync(true, target: B));
        await h.Session.LeaveGroupAsync(true, target: renamed);
        Assert.Equal(B.Id, Assert.Single(h.State.Groups).Id);
        Assert.Equal(B.Id, h.State.Group!.Id);
        Assert.Equal(EntryStatus.Pending, h.Entry(id).Status);
        Assert.Single(h.State.SharedWishlist.Pending);
        Assert.Single(h.Server.Requests(HttpMethod.Delete, $"groups/{A.Id}"));
    }

    [Fact]
    public async Task RetiringOneCircleBlocksOnlyItsVisitsAndPurgesOnlyItsWishlist()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        var first = await h.Session.SaveViewingAsync(TestData.Visit(share: true));
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        await h.Session.SelectGroupAsync(B);
        var second = await h.Session.SaveViewingAsync(TestData.Visit(share: true));
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        var rotated = A with { MembershipId = "replacement" };
        await h.Session.Store.ReconcileAsync(new(TestData.User.IdentityId, rotated, [rotated, B]));
        await h.RestartAsync();
        Assert.Equal(B.Id, h.State.Group!.Id);
        Assert.Equal(EntryStatus.Blocked, h.Entry(first).Status);
        Assert.Equal(EntryStatus.Pending, h.Entry(second).Status);
        Assert.Equal(1, h.State.PendingWishlistCount);
        Assert.Single(h.State.SharedWishlist.Pending);
        await h.Session.SelectGroupAsync(rotated);
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.Null(h.State.Destination(h.Entry(first).Value));
    }

    [Fact]
    public async Task ConfirmedWithdrawalWaitsForReplacementAndDoesNotAffectOtherMemberships()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(B);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        await h.Session.SelectGroupAsync(A);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        var id = await h.Session.SaveViewingAsync(TestData.Visit(share: true));
        // DELETE succeeds, but the next read still projects the old incarnation.
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Session.WithdrawSharesAsync(target: A));
        Assert.Null(h.State.Group);
        Assert.Equal(EntryStatus.Blocked, h.Entry(id).Status);
        Assert.Equal(1, h.State.PendingWishlistCount);
        await h.RestartAsync();
        var replacement = A with { MembershipId = "fresh" };
        h.Server.Groups = [replacement, B];
        h.Server.Group = replacement;
        h.Server.Intercept = r => r.Path.StartsWith("groups/group-b/", StringComparison.Ordinal)
            ? TestData.Error(HttpStatusCode.ServiceUnavailable) : null;
        await h.Session.SyncAsync();
        Assert.Equal(replacement.MembershipId, h.State.Group?.MembershipId);
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.Null(h.State.Destination(h.Entry(id).Value));
        await h.Session.SelectGroupAsync(B);
        Assert.Single(h.State.SharedWishlist.Pending);
    }

    [Fact]
    public async Task ForbiddenFeedAndFailedDirectoryRefreshKeepEveryMembershipAndQueue()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        h.Server.Intercept = r => TestData.Error(r.Path == "me" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Forbidden);
        await Assert.ThrowsAsync<ApiException>(() => h.Session.RefreshFeedAsync());
        Assert.Equal(A.Id, h.State.Group?.Id);
        Assert.Equal(2, h.State.Groups.Count);
        Assert.Single(h.State.SharedWishlist.Pending);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable, AccountStatus.Active)]
    [InlineData(HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized, AccountStatus.Revoked)]
    public async Task RejectedJoinKeepsOriginalErrorWhenRecoveryRefreshFails(
        HttpStatusCode rejected, HttpStatusCode refresh, AccountStatus status)
    {
        await using var h = await Open();
        h.Server.Intercept = r => r.Path == "me" ? TestData.Error(refresh, "refresh_failed")
            : r.Path == "groups/join" ? TestData.Error(rejected, "invalid_invite") : null;
        var error = await Assert.ThrowsAsync<ApiException>(() => h.Session.JoinGroupAsync("bad", "Me"));
        Assert.Equal(rejected, error.Status);
        Assert.Equal("invalid_invite", error.Code);
        Assert.Equal(status, h.State.Status);
    }

    [Fact]
    public async Task CreatingAndJoiningActivateOnlyReturnedCircleAndKeepPreviousWork()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        var id = await h.Session.SaveViewingAsync(TestData.Visit(share: true));
        await h.Session.CreateGroupAsync("New", "Me");
        Assert.Equal("New", h.State.Group?.Name);
        var joined = B with { Name = "Friday Crew", Id = "joined", MembershipId = "joined-membership" };
        h.Server.Intercept = r => r.Path == "groups/join" ? TestData.Json(joined, ClientJson.Default.Group) : null;
        await h.Session.JoinGroupAsync("invite", "Me");
        Assert.Equal(joined.Id, h.State.Group?.Id);
        Assert.Equal(4, h.State.Groups.Count);
        Assert.Equal(EntryStatus.Pending, h.Entry(id).Status);
        Assert.True(h.Entry(id).Value.IsShared(A));
        Assert.Equal(1, h.State.PendingWishlistCount);
        await h.Session.SelectGroupAsync(A);
        Assert.Single(h.State.SharedWishlist.Pending);
    }

    [Fact]
    public async Task FeedPaginationAndDelayedSocialActionsStayInOriginalIncarnation()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        for (var i = 0; i < 16; i++)
            h.Server.Feed.Add(new($"log{i}", "friend", "Sam", TestData.Film, TestData.Start, 9, null, null, null, TestData.Start));
        await h.Session.SyncAsync();
        Assert.True(h.State.FeedHasMore);
        var original = h.State.Feed.First();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Server.AfterResponse = async r =>
        {
            if (!r.Path.EndsWith("/reaction", StringComparison.Ordinal)) return;
            started.TrySetResult();
            await release.Task;
        };
        var react = h.Session.ReactAsync(original, ReactionKinds.Heart);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await h.Session.SelectGroupAsync(B);
            Assert.False(h.State.FeedHasMore);
            Assert.Empty(h.State.Feed);
            await Assert.ThrowsAsync<InvalidOperationException>(() => h.Session.CommentAsync(original, "Wrong circle"));
            await h.Session.SelectGroupAsync(A);
        }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => react);
        await h.Session.LoadMoreFeedAsync();
        Assert.Equal(16, h.State.Feed.Count);
        Assert.False(h.State.FeedHasMore);
        Assert.Empty(h.Server.Requests(HttpMethod.Put, "groups/group-b"));
    }

    [Fact]
    public async Task FiveCombinedMembershipsPreventSetupAndDuplicateNamesHaveDistinctLabels()
    {
        await using var h = await Open();
        h.Server.Groups = Enumerable.Range(1, 5).Select(i => A with { Id = $"g{i}", MembershipId = $"m{i}" }).ToList();
        await h.Session.SyncAsync();
        Assert.False(h.State.CanAddCircle);
        Assert.Equal(5, h.State.Groups.Select(h.State.CircleLabel).Distinct().Count());
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Session.CreateGroupAsync("More", "Me"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Session.JoinGroupAsync("more", "Me"));
        Assert.Empty(h.Server.Requests(HttpMethod.Post, "groups"));
    }

    [Fact]
    public async Task TapsSwitchOnlyToTheExactLiveRecipientWithoutAsking()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        Opened(NotificationOutcome.AlreadyActive, A, await h.Session.OpenNotificationAsync(A.MembershipId));
        Assert.Equal(NotificationTarget.Unavailable, await h.Session.OpenNotificationAsync(null));
        Assert.Equal(NotificationTarget.Unavailable, await h.Session.OpenNotificationAsync("retired"));
        // A form is open: the circle is resolved but the switch waits.
        Opened(NotificationOutcome.Deferred, B, await h.Session.OpenNotificationAsync(B.MembershipId, () => false));
        Assert.Equal(A.Id, h.State.Group!.Id);
        h.Server.Offline = true;
        Assert.Equal(NotificationTarget.Unavailable, await h.Session.OpenNotificationAsync(B.MembershipId));
        h.Server.Offline = false;
        // The fresh directory read decides: a departed membership never becomes active.
        h.Server.Groups = [A];
        Assert.Equal(NotificationTarget.Unavailable, await h.Session.OpenNotificationAsync(B.MembershipId));
        Assert.Equal(A.Id, h.State.Group!.Id);
        var rejoin = B with { MembershipId = "rejoin" };
        h.Server.Groups = [A, rejoin];
        Assert.Equal(NotificationTarget.Unavailable, await h.Session.OpenNotificationAsync(B.MembershipId));
        Opened(NotificationOutcome.Switched, rejoin, await h.Session.OpenNotificationAsync(rejoin.MembershipId, () => true));
        Assert.Equal(rejoin.MembershipId, h.State.Group!.MembershipId);

        static void Opened(NotificationOutcome outcome, Group circle, NotificationTarget actual)
        {
            Assert.Equal(outcome, actual.Outcome);
            Assert.Equal(circle.MembershipId, actual.Circle?.MembershipId);
        }
    }

    [Fact]
    public async Task SwitchingRefreshesACircleOnlyWhenItsFeedIsStale()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        await h.Session.SyncAsync();
        Assert.False(h.Session.NeedsCircleRefresh(A));
        Assert.True(h.Session.NeedsCircleRefresh(B));
        await h.Session.SelectGroupAsync(B);
        h.Server.Group = B;
        var feeds = h.Server.Requests(HttpMethod.Get, "groups/group-b/feed").Count();
        h.Server.Feed.Add(new("fresh", "lee", "Lee", TestData.Film, TestData.Start, 8, null, null, null, TestData.Start));

        Assert.True(await h.Session.RefreshCircleIfStaleAsync());

        Assert.Equal(feeds + 1, h.Server.Requests(HttpMethod.Get, "groups/group-b/feed").Count());
        Assert.NotEmpty(h.Server.Requests(HttpMethod.Get, "groups/group-b/wishlist"));
        Assert.Equal("fresh", Assert.Single(h.State.Feed).Id);
        Assert.Null(h.State.Sync.RefreshingCircle);
        // Switching back within five minutes keeps the saved pages without another request.
        await h.Session.SelectGroupAsync(A);
        Assert.False(await h.Session.RefreshCircleIfStaleAsync());
        // A newcomer in Family clears its saved pages, so it refreshes on the next switch even within five minutes.
        h.Server.Group = A;
        h.Server.Groups = [A, B with { Members = [.. B.Members, new("kim", "Kim")] }];
        await h.Session.SyncAsync();
        Assert.False(h.Session.NeedsCircleRefresh(A));
        Assert.True(h.Session.NeedsCircleRefresh(h.State.Groups.Single(g => g.Id == B.Id)));
        h.Clock.Advance(ClientSession.CircleRefreshInterval);
        Assert.True(h.Session.NeedsCircleRefresh(A));
        h.Server.Group = A;
        h.Server.Intercept = r => r.Path.StartsWith("groups/group-a/feed", StringComparison.Ordinal)
            ? TestData.Error(HttpStatusCode.ServiceUnavailable, "storage_unavailable", "Storage is temporarily unavailable.") : null;
        Assert.True(await h.Session.RefreshCircleIfStaleAsync());
        Assert.Equal("Storage is temporarily unavailable.", h.State.Sync.FeedError);
        Assert.True(h.Session.NeedsCircleRefresh(A));
    }

    private static ViewingInput Visit(Harness h, string? id, string review, params Group[] circles) =>
        TestData.Visit(id: id, review: review) with
        {
            Audiences = circles.Select(g => h.State.AudienceFor(g, h.State.LogFor(id))).ToList()
        };

    [Fact]
    public async Task SharingWithSeveralCirclesSendsLinkedCopiesShownAsOneDiaryEntry()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        var stale = Visit(h, null, "Stale", A, B);
        await h.Session.SelectGroupAsync(B);
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Session.SaveViewingAsync(stale));
        var id = await h.Session.SaveViewingAsync(Visit(h, null, "Both", A, B));
        var log = Assert.Single(h.State.Diary);
        Assert.Equal(2, log.Copies.Count);
        Assert.Equal([A.Id, B.Id], h.State.Destinations(log).Select(g => g.Id));
        await h.Session.SyncAsync();
        await h.RestartAsync();
        var copies = h.Server.Viewings.Values.Where(v => !v.Deleted).ToList();
        Assert.Equal(2, copies.Count);
        Assert.Single(copies, c => c.IsShared(A));
        Assert.Single(copies, c => c.IsShared(B));
        Assert.NotNull(copies[0].ShareSetId);
        Assert.Equal(copies[0].ShareSetId, copies[1].ShareSetId);
        Assert.Equal(id, Assert.Single(h.State.Diary).Copies.Single(c => c.Value.IsShared(A)).Id);
        Assert.Equal(EntryStatus.Synced, h.State.Diary[0].Status);
    }

    [Fact]
    public async Task EditingCirclesAddsAndRemovesCopiesAndClearingThemKeepsOnePrivateVisit()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        var id = await h.Session.SaveViewingAsync(Visit(h, null, "First", A));
        await h.Session.SyncAsync();
        await h.Session.SaveViewingAsync(Visit(h, id, "Moved", B));
        await h.Session.SyncAsync();
        Assert.True(h.Server.Viewings[id].IsShared(B));
        await h.Session.SaveViewingAsync(Visit(h, id, "Both", A, B));
        await h.Session.SyncAsync();
        var live = h.Server.Viewings.Values.Where(v => !v.Deleted).ToList();
        Assert.Equal(2, live.Count);
        Assert.All(live, v => Assert.Equal("Both", v.Review));
        Assert.Equal(live[0].ShareSetId, live[1].ShareSetId);
        Assert.Equal(2, Assert.Single(h.State.Diary).Copies.Count);
        var other = live.Single(v => v.Id != id).Id;
        Assert.Equal(other, await h.Session.SaveViewingAsync(Visit(h, other, "Private")));
        await h.Session.SyncAsync();
        Assert.True(h.Server.Viewings[id].Deleted);
        Assert.Null(h.Server.Viewings[other].GroupId);
        Assert.Equal("Private", h.Server.Viewings[other].Review);
        Assert.Single(Assert.Single(h.State.Diary).Copies);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LinkedEditUsesOriginalVersionsForEveryCopyIncludingDeselectedOriginal(bool deselectOriginal)
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        var id = await h.Session.SaveViewingAsync(Visit(h, null, "Before", A, B));
        await h.Session.SyncAsync();
        var edit = Visit(h, id, "Editor changes", deselectOriginal ? [B] : [A, B]) with
        {
            CopyBaseVersions = h.State.LogFor(id)!.Copies.ToDictionary(c => c.Id, c => (string?)c.Value.Version)
        };
        await h.Session.SaveEditorDraftAsync(id, new EditorDraft(id, edit.Movie.Id, edit.SeenDate, edit.RatingHalfStars,
            edit.Reaction, edit.Review, false, edit.Location, true, h.Clock.GetUtcNow(), Audiences: edit.Audiences,
            CopyBaseVersions: edit.CopyBaseVersions));
        foreach (var copy in h.State.LogFor(id)!.Copies)
            h.Server.RemoteSave(copy.Value with { Review = "Remote changes" });
        await h.Session.SyncAsync();
        await h.RestartAsync();
        var restored = await h.Session.EditorDraftAsync(id);

        await h.Session.SaveViewingAsync(edit with { CopyBaseVersions = restored!.CopyBaseVersions }, id);
        Assert.Equal(2, h.State.Outbox.Count);
        Assert.All(h.State.Outbox, m => Assert.Equal(edit.CopyBaseVersions[m.ViewingId], m.Write.ExpectedVersion));
        Assert.Equal(deselectOriginal, h.State.Outbox.Single(m => m.ViewingId == id).IsDelete);
        await h.Session.SyncAsync();
        Assert.Equal(2, h.State.Attention.Count);
        Assert.All(h.Server.Viewings.Values, copy =>
        {
            Assert.False(copy.Deleted);
            Assert.Equal("Remote changes", copy.Review);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KeepingLinkedConflictPrivatelySeparatesItFromTheOtherCopy(bool remoteDeleted)
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        var id = await h.Session.SaveViewingAsync(Visit(h, null, "Both circles", A, B));
        await h.Session.SyncAsync();
        var original = h.Server.Viewings[id];
        var other = h.Server.Viewings.Values.Single(v => v.Id != id);
        await h.Session.SaveViewingAsync(Visit(h, id, "Local edit", A, B) with { BaseVersion = original.Version });
        if (remoteDeleted) h.Server.RemoteDelete(id);
        else h.Server.RemoteSave(original with { Review = "Remote edit" });
        await h.Session.SyncAsync();
        Assert.Equal(id, Assert.Single(h.State.Attention).Id);

        await h.Session.ResolveAsync(id, keepLocal: true);
        await h.Session.SyncAsync();

        Assert.Equal(2, h.State.Diary.Count);
        var kept = Assert.Single(h.State.Diary, e => e.Value.GroupId is null);
        Assert.Null(kept.Value.ShareSetId);
        Assert.Null(h.Server.Viewings[kept.Id].ShareSetId);
        Assert.Equal("Local edit", kept.Value.Review);
        Assert.Equal(remoteDeleted, kept.Id != id);
        Assert.Equal(original.ShareSetId, h.Entry(other.Id).Value.ShareSetId);
    }

    [Fact]
    public async Task DeletingASharedLogDeletesEveryCopy()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        var id = await h.Session.SaveViewingAsync(Visit(h, null, "Both", A, B));
        await h.Session.SyncAsync();
        await h.Session.DeleteViewingAsync(id);
        Assert.Empty(h.State.Diary);
        await h.Session.SyncAsync();
        Assert.Equal(2, h.Server.Viewings.Count);
        Assert.All(h.Server.Viewings.Values, v => Assert.True(v.Deleted));
    }

    [Fact]
    public async Task WishlistPickerSharesWithChosenCirclesAndRemovesFromOthers()
    {
        await using var s = await ClientSession.CreateDemoAsync(automaticSync: false);
        var movie = DemoCatalog.Movies.Last();
        IReadOnlyList<Group> circles = [.. s.State.Groups];
        await s.ShareWishlistAsync(movie, circles);
        Assert.Equal(2, s.State.PendingWishlistCount);
        Assert.All(await s.WishlistCirclesAsync(movie.Id), c => Assert.True(c.Shared));
        await s.SyncAsync();
        Assert.Equal(0, s.State.PendingWishlistCount);
        await s.ShareWishlistAsync(movie, circles);
        Assert.Equal(0, s.State.PendingWishlistCount);
        await s.ShareWishlistAsync(movie, [circles[1]]);
        Assert.Equal(1, s.State.PendingWishlistCount);
        await s.SyncAsync();
        Assert.Equal([false, true], (await s.WishlistCirclesAsync(movie.Id)).Select(c => c.Shared));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            s.ShareWishlistAsync(movie, [circles[0] with { MembershipId = "stale" }]));
    }

    [Fact]
    public async Task UncheckedWishlistCircleWithUnknownStateGetsAnExplicitRemoval()
    {
        await using var h = await Open();
        h.Server.Groups = [A];
        await h.Session.SelectGroupAsync(A);
        await h.Session.SyncAsync();
        var movie = TestData.Film;
        h.Server.OwnWishlist[movie.Id] = new(movie.Id, A.MembershipId, true, "remote");
        Assert.False(h.State.SharedWishlist.Own.ContainsKey(movie.Id));

        await h.Session.ShareWishlistAsync(movie, []);
        Assert.False(Assert.Single(h.State.SharedWishlist.Pending).Shared);
        await h.Session.SyncAsync();

        Assert.False(h.Server.OwnWishlist[movie.Id].Shared);
        Assert.Empty(h.State.SharedWishlist.Pending);
    }

    [Fact]
    public async Task WishlistSelectionQueuesDesiredStateOnceAndRollsBackWhenAnotherCircleConflicts()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        var movie = TestData.Film;
        await h.Session.LoadWishlistStateAsync(movie.Id);
        // The fake legacy endpoint rejects B, leaving a failed share in that circle.
        await h.Session.ShareWishlistAsync(movie, [B]);
        await h.Session.SyncAsync();
        Assert.True((await h.Session.WishlistCirclesAsync(movie.Id)).Single(c => c.Group.Id == B.Id).Conflict);

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Session.ShareWishlistAsync(movie, [A]));
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.Equal(1, h.State.PendingWishlistCount);

        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => h.Session.ShareWishlistAsync(movie, [A, B])));
        Assert.True(Assert.Single(h.State.SharedWishlist.Pending).Shared);
        Assert.Equal(2, h.State.PendingWishlistCount);
    }

    [Fact]
    public async Task WishlistShowsEachCircleFailureAndRetriesOnlyTheChosenCircle()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        var movie = TestData.Film;
        var aPath = $"groups/{A.Id}/wishlist/{movie.Id}";
        var bPath = $"groups/{B.Id}/wishlist/{movie.Id}";
        h.Server.Intercept = r => r.Method == HttpMethod.Put && r.Path == aPath
            ? TestData.Error(HttpStatusCode.Conflict) : null;
        await h.Session.ShareWishlistAsync(movie, [A, B]);
        await h.Session.SyncAsync();

        Assert.All(await h.Session.WishlistCirclesAsync(movie.Id), c =>
        {
            Assert.True(c.Conflict);
            Assert.NotNull(c.Error);
        });
        var aFailure = Assert.Single(h.State.SharedWishlist.Pending);
        var bOwn = new WishlistState(movie.Id, B.MembershipId, false, null);
        h.Server.Intercept = r =>
        {
            if (r.Path != bPath) return null;
            if (r.Method == HttpMethod.Put)
            {
                var write = JsonSerializer.Deserialize(r.Body, ClientJson.Default.PutWishlist)!;
                Assert.Equal(B.MembershipId, write.MembershipId);
                bOwn = bOwn with { Shared = write.Shared, Version = "b1" };
            }
            return TestData.Json(bOwn, ClientJson.Default.WishlistState);
        };
        h.Server.Log.Clear();
        await h.Session.RetryWishlistAsync(movie.Id, B);

        Assert.Equal(A.Id, h.State.Group!.Id);
        Assert.Equal(aFailure, Assert.Single(h.State.SharedWishlist.Pending));
        Assert.Empty(h.Server.Requests(HttpMethod.Put, aPath));
        Assert.Single(h.Server.Requests(HttpMethod.Put, bPath));
        Assert.True(bOwn.Shared);
        Assert.Null((await h.Session.WishlistCirclesAsync(movie.Id)).Single(c => c.Group.Id == B.Id).Error);
    }
}
