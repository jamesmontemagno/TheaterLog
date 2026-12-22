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
        for (var i = 0; i < 51; i++)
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
        Assert.Equal(51, h.State.Feed.Count);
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
    public async Task TapsRequireExactLiveRecipientAndRecheckAfterConfirmation()
    {
        await using var h = await Open();
        await h.Session.SelectGroupAsync(A);
        Assert.True(await h.Session.OpenNotificationAsync(A.MembershipId, _ => throw new Exception()));
        Assert.False(await h.Session.OpenNotificationAsync(null, _ => throw new Exception()));
        Assert.False(await h.Session.OpenNotificationAsync("retired", _ => throw new Exception()));
        Assert.False(await h.Session.OpenNotificationAsync(B.MembershipId, name =>
        {
            Assert.Equal(B.Name, name);
            return Task.FromResult(false);
        }));
        Assert.Equal(A.Id, h.State.Group!.Id);
        h.Server.Offline = true;
        Assert.False(await h.Session.OpenNotificationAsync(B.MembershipId, _ => throw new Exception()));
        h.Server.Offline = false;
        Assert.False(await h.Session.OpenNotificationAsync(B.MembershipId, _ =>
        {
            h.Server.Groups = [A];
            return Task.FromResult(true);
        }));
        Assert.Equal(A.Id, h.State.Group!.Id);
        var rejoin = B with { MembershipId = "rejoin" };
        h.Server.Groups = [A, rejoin];
        Assert.False(await h.Session.OpenNotificationAsync(B.MembershipId, _ => throw new Exception()));
        Assert.True(await h.Session.OpenNotificationAsync(rejoin.MembershipId, _ => Task.FromResult(true)));
        Assert.Equal(rejoin.MembershipId, h.State.Group!.MembershipId);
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
}
