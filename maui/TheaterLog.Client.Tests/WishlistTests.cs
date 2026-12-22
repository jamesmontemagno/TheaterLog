using System.Net;
using System.Text.Json;

namespace TheaterLog.Client.Tests;

public sealed class WishlistTests
{
    private static Task<Harness> Open() => Harness.CreateAsync(beforeOpen: h =>
    {
        h.Server.Group = TestData.Circle;
        return Task.CompletedTask;
    });

    [Fact]
    public async Task PrivateSaveAndJoiningNeverShareOrCreateViewingPayload()
    {
        await using var h = await Open();
        await h.Session.ToggleWishlistAsync(TestData.Film);
        await h.Session.SyncAsync();
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.Empty(h.Server.Requests(HttpMethod.Put, "groups/"));
        Assert.Empty(h.State.Feed);
        Assert.Empty(h.State.Diary);
        Assert.Contains(TestData.Film.Id, h.State.Wishlist);
        Assert.Equal("Not shared with this circle", h.State.SharedWishlist.Status(TestData.Film.Id));
    }

    [Fact]
    public async Task ShareOfferSkipsSharedAndPendingShareAndNeverQueuesByItself()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        await h.Session.ToggleWishlistAsync(TestData.Film);
        Assert.True(h.State.SharedWishlist.ShouldOfferShare(TestData.Film.Id));
        Assert.Empty(h.State.SharedWishlist.Pending);
        h.Server.Offline = true;
        h.Session.SetOnline(false);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        Assert.False(h.State.SharedWishlist.ShouldOfferShare(TestData.Film.Id));
        await h.Session.ShareWishlistAsync(TestData.Film, false);
        Assert.True(h.State.SharedWishlist.ShouldOfferShare(TestData.Film.Id));
        h.Server.Offline = false;
        h.Session.SetOnline(true);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        await h.Session.SyncAsync();
        Assert.True(h.State.SharedWishlist.Own[TestData.Film.Id].Shared);
        Assert.False(h.State.SharedWishlist.ShouldOfferShare(TestData.Film.Id));
    }

    [Fact]
    public async Task OfflineAddThenRemovePersistsAndSerializesVersionsAfterRelaunch()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        await h.Session.ToggleWishlistAsync(TestData.Film);
        h.Server.Offline = true;
        h.Session.SetOnline(false);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        await h.Session.ShareWishlistAsync(TestData.Film, false);
        Assert.Equal("Waiting to remove", h.State.SharedWishlist.Status(TestData.Film.Id));
        Assert.All(h.State.SharedWishlist.Pending, p => Assert.Null(p.Prepared));
        await h.RestartAsync();
        Assert.Equal(2, h.State.SharedWishlist.Pending.Count);
        h.Server.Offline = false;
        await h.Session.SyncAsync();
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.False(h.State.SharedWishlist.Own[TestData.Film.Id].Shared);
        var writes = h.Server.Requests(HttpMethod.Put, "groups/group-a/wishlist/").ToList();
        Assert.Equal(2, writes.Count);
        var add = JsonSerializer.Deserialize(writes[0].Body, ClientJson.Default.PutWishlist)!;
        var remove = JsonSerializer.Deserialize(writes[1].Body, ClientJson.Default.PutWishlist)!;
        Assert.Null(add.ExpectedVersion);
        Assert.NotNull(remove.ExpectedVersion);
        Assert.NotEqual(add.MutationId, remove.MutationId);
        Assert.Contains(TestData.Film.Id, h.State.Wishlist);
        Assert.Empty(h.State.Outbox);
        Assert.Empty(h.State.Diary);
    }

    [Fact]
    public async Task LostResponseReplaysExactPreparedPayloadBeforeSuccessorRemoval()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        h.Server.LoseResponse = r => r.Method == HttpMethod.Put && r.Path.Contains("/wishlist/");
        await h.Session.SyncAsync();
        var pending = Assert.Single(h.State.SharedWishlist.Pending);
        Assert.NotNull(pending.Prepared);
        Assert.Contains("Waiting to share", h.State.SharedWishlist.Status(TestData.Film.Id));
        Assert.Contains("Failed", h.State.SharedWishlist.Status(TestData.Film.Id));
        await h.Session.ShareWishlistAsync(TestData.Film, false);
        await h.RestartAsync();
        Assert.Equal(pending.Prepared, h.State.SharedWishlist.Pending[0].Prepared);
        h.Server.LoseResponse = null;
        await h.Session.SyncAsync();
        Assert.False(h.Server.OwnWishlist[TestData.Film.Id].Shared);
        var writes = h.Server.Requests(HttpMethod.Put, "groups/group-a/wishlist/").ToList();
        Assert.Equal(writes[0].Body, writes[1].Body);
        Assert.Equal(3, writes.Count);
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.Empty(h.State.SharedWishlist.Items);
        // The server's original add replay is not the latest state and cannot resurrect the removal.
        Assert.False(h.State.SharedWishlist.Own[TestData.Film.Id].Shared);
    }

    [Fact]
    public async Task UnknownOwnStateIsFetchedBeforeFirstWriteAndPersisted()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        h.Server.OwnWishlist[TestData.Film.Id] = new(TestData.Film.Id, TestData.Circle.MembershipId, false, "remote");
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        await h.Session.SyncAsync();
        var request = Assert.Single(h.Server.Requests(HttpMethod.Put, "groups/group-a/wishlist/"));
        Assert.Equal("remote", JsonSerializer.Deserialize(request.Body, ClientJson.Default.PutWishlist)!.ExpectedVersion);
        Assert.True(h.State.SharedWishlist.Own[TestData.Film.Id].Shared);
        await h.RestartAsync();
        Assert.True(h.State.SharedWishlist.Own[TestData.Film.Id].Shared);
    }

    [Fact]
    public async Task SupersededAddReceiptRemainsConflictUntilExplicitRetry()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        h.Server.LoseResponse = r => r.Method == HttpMethod.Put && r.Path.Contains("/wishlist/");
        await h.Session.SyncAsync();
        var original = Assert.Single(h.State.SharedWishlist.Pending);
        h.Server.LoseResponse = null;
        h.Server.OwnWishlist[TestData.Film.Id] = new(TestData.Film.Id, TestData.Circle.MembershipId, false, "remote-remove");
        h.Server.Wishlist.Clear();
        await h.RestartAsync();
        await h.Session.SyncAsync();
        var failed = Assert.Single(h.State.SharedWishlist.Pending);
        Assert.True(failed.Conflict);
        Assert.Equal(original.Prepared, failed.Prepared);
        Assert.False(h.State.SharedWishlist.Own[TestData.Film.Id].Shared);
        Assert.Equal("remote-remove", h.State.SharedWishlist.Own[TestData.Film.Id].Version);
        Assert.Empty(h.State.SharedWishlist.Items);
        await h.Session.SyncAsync();
        var writes = h.Server.Requests(HttpMethod.Put, "groups/group-a/wishlist/").ToList();
        Assert.Equal(2, writes.Count);
        Assert.Equal(writes[0].Body, writes[1].Body);
        await h.Session.RetryWishlistAsync(TestData.Film.Id);
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.True(h.State.SharedWishlist.Own[TestData.Film.Id].Shared);
    }

    [Fact]
    public async Task LostConfirmationReadKeepsPreparedIntentForExactRetry()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        h.Server.AfterResponse = r =>
        {
            if (r.Method == HttpMethod.Put && r.Path.Contains("/wishlist/")) h.Server.Offline = true;
            return Task.CompletedTask;
        };
        await Assert.ThrowsAsync<HttpRequestException>(() => h.Session.SyncAsync());
        var pending = Assert.Single(h.State.SharedWishlist.Pending);
        Assert.NotNull(pending.Prepared);
        Assert.False(pending.Conflict);
        h.Server.AfterResponse = null;
        h.Server.Offline = false;
        await h.RestartAsync();
        await h.Session.SyncAsync();
        Assert.Empty(h.State.SharedWishlist.Pending);
        var writes = h.Server.Requests(HttpMethod.Put, "groups/group-a/wishlist/").ToList();
        Assert.Equal(2, writes.Count);
        Assert.Equal(writes[0].Body, writes[1].Body);
    }

    [Fact]
    public async Task VersionConflictRefreshesButRequiresExplicitRetry()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        await h.Session.LoadWishlistStateAsync(TestData.Film.Id);
        h.Server.OwnWishlist[TestData.Film.Id] = new(TestData.Film.Id, TestData.Circle.MembershipId, false, "other-device");
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        await h.Session.SyncAsync();
        Assert.True(Assert.Single(h.State.SharedWishlist.Pending).Conflict);
        Assert.Equal("other-device", h.State.SharedWishlist.Own[TestData.Film.Id].Version);
        await h.Session.SyncAsync();
        Assert.Single(h.Server.Requests(HttpMethod.Put, "groups/group-a/wishlist/"));
        await h.Session.RetryWishlistAsync(TestData.Film.Id);
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.True(h.State.SharedWishlist.Own[TestData.Film.Id].Shared);
        var writes = h.Server.Requests(HttpMethod.Put, "groups/group-a/wishlist/").ToList();
        var retry = JsonSerializer.Deserialize(writes[1].Body, ClientJson.Default.PutWishlist)!;
        Assert.Equal("other-device", retry.ExpectedVersion);
        Assert.NotEqual(JsonSerializer.Deserialize(writes[0].Body, ClientJson.Default.PutWishlist)!.MutationId, retry.MutationId);
    }

    [Fact]
    public async Task PagedCacheHasOneCardAndEveryMemberAndSurvivesOfflineRelaunch()
    {
        await using var h = await Open();
        var names = Enumerable.Range(1, 45).Select(i => new Member("friend" + i, "Friend " + i)).ToList();
        h.Server.Wishlist.AddRange(Enumerable.Range(1, 35).Select(i =>
            new WishlistItem(TestData.Film with { Id = i }, names)));
        await h.Session.SyncAsync();
        Assert.Equal(30, h.State.SharedWishlist.Items.Count);
        Assert.NotNull(h.State.SharedWishlist.Cursor);
        await h.RestartAsync();
        await h.Session.RefreshWishlistAsync(more: true);
        Assert.Equal(35, h.State.SharedWishlist.Items.Count);
        Assert.Null(h.State.SharedWishlist.Cursor);
        Assert.All(h.State.SharedWishlist.Items, i => Assert.Equal(45, i.Members.Count));
        h.Server.Offline = true;
        await h.RestartAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => h.Session.RefreshWishlistAsync());
        Assert.Equal(35, h.State.SharedWishlist.Items.Count);
        Assert.Empty(h.State.Feed);
    }

    [Fact]
    public async Task OverlappingPagesMergeAttributionWithoutDuplicateMovies()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        h.Server.Intercept = request => request.Path == "groups/group-a/wishlist"
            ? TestData.Json(new Page<WishlistItem>([new(TestData.Film,
                [new Member(request.Query.Contains("cursor=") ? "b" : "a", request.Query.Contains("cursor=") ? "Bea" : "Alex")])],
                request.Query.Contains("cursor=") ? null : "next"), ClientJson.Default.WishlistPage) : null;
        await h.Session.RefreshWishlistAsync();
        await h.Session.RefreshWishlistAsync(more: true);
        Assert.Equal(["Alex", "Bea"], Assert.Single(h.State.SharedWishlist.Items).Members.Select(m => m.DisplayName));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MembershipLossOrRejoinClearsSharedDataButNotPrivateWishlist(bool rejoin)
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        await h.Session.ToggleWishlistAsync(TestData.Film);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        h.Server.Group = rejoin ? TestData.Circle with { MembershipId = "new-incarnation" } : null;
        await h.Session.SyncAsync();
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.Empty(h.State.SharedWishlist.Own);
        Assert.Empty(h.State.SharedWishlist.Items);
        Assert.Contains(TestData.Film.Id, h.State.Wishlist);
        Assert.Empty(h.Server.Requests(HttpMethod.Put, "groups/group-a/wishlist/"));
    }

    [Fact]
    public async Task RevokedMembershipDuringPutRefreshesMeAndDiscardsOldIntent()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        h.Server.Intercept = r =>
        {
            if (r.Method != HttpMethod.Put || !r.Path.Contains("/wishlist/")) return null;
            h.Server.Group = null;
            return TestData.Error(HttpStatusCode.Forbidden);
        };
        await h.Session.SyncAsync();
        Assert.Null(h.State.Group);
        Assert.Empty(h.State.SharedWishlist.Pending);
    }

    [Fact]
    public async Task UnsharingKeepsOtherMembersAndDoesNotDeletePrivateSave()
    {
        await using var h = await Open();
        h.Server.Wishlist.Add(new(TestData.Film, [new Member("friend", "Bea")]));
        await h.Session.SyncAsync();
        await h.Session.ToggleWishlistAsync(TestData.Film);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        await h.Session.SyncAsync();
        Assert.Equal(2, Assert.Single(h.State.SharedWishlist.Items).Members.Count);
        await h.Session.ShareWishlistAsync(TestData.Film, false);
        await h.Session.SyncAsync();
        Assert.Equal("Bea", Assert.Single(Assert.Single(h.State.SharedWishlist.Items).Members).DisplayName);
        Assert.Contains(TestData.Film.Id, h.State.Wishlist);
    }

    [Fact]
    public async Task AcknowledgedRemovalKeepsOtherCachedAttributionWhenRefreshFails()
    {
        await using var h = await Open();
        h.Server.Wishlist.Add(new(TestData.Film, [new Member("friend", "Bea")]));
        await h.Session.SyncAsync();
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        await h.Session.SyncAsync();
        await h.Session.ShareWishlistAsync(TestData.Film, false);
        h.Server.Intercept = r => r.Path == "groups/group-a/wishlist"
            ? TestData.Error(HttpStatusCode.ServiceUnavailable) : null;
        await h.Session.SyncAsync();
        Assert.False(h.State.SharedWishlist.Own[TestData.Film.Id].Shared);
        Assert.Equal("Bea", Assert.Single(Assert.Single(h.State.SharedWishlist.Items).Members).DisplayName);
        Assert.NotNull(h.Session.WishlistError);
    }

    [Fact]
    public async Task WithdrawalClearsPendingAndCachePreservingPrivateWishlist()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        await h.Session.ToggleWishlistAsync(TestData.Film);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        await h.Session.WithdrawSharesAsync();
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.Empty(h.State.SharedWishlist.Items);
        Assert.Empty(h.State.SharedWishlist.Own);
        Assert.Contains(TestData.Film.Id, h.State.Wishlist);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedWithdrawalPreservesQueuedRemovalAcrossRelaunch(bool offline)
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        await h.Session.ToggleWishlistAsync(TestData.Film);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        await h.Session.SyncAsync();
        await h.Session.ShareWishlistAsync(TestData.Film, false);
        var removal = Assert.Single(h.State.SharedWishlist.Pending);
        h.Server.Offline = offline;
        h.Server.Intercept = r => r.Method == HttpMethod.Delete && r.Path.EndsWith("/shares")
            ? TestData.Error(HttpStatusCode.ServiceUnavailable) : null;
        await Assert.ThrowsAnyAsync<Exception>(() => h.Session.WithdrawSharesAsync());
        await h.RestartAsync();
        Assert.Equal(removal, Assert.Single(h.State.SharedWishlist.Pending));
        Assert.True(h.State.SharedWishlist.Own[TestData.Film.Id].Shared);
        Assert.NotEmpty(h.State.SharedWishlist.Items);
        Assert.Contains(TestData.Film.Id, h.State.Wishlist);
        h.Server.Offline = false;
        h.Server.Intercept = null;
        await h.Session.SyncAsync();
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.False(h.Server.OwnWishlist[TestData.Film.Id].Shared);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavingOrDeletingCircleClearsPendingButPreservesPrivateWishlist(bool delete)
    {
        await using var h = await Open();
        if (!delete) h.Server.Group = TestData.Circle with { OwnerId = "friend", JoinCode = null };
        await h.Session.SyncAsync();
        await h.Session.ToggleWishlistAsync(TestData.Film);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        await h.Session.LeaveGroupAsync(delete);
        Assert.Null(h.State.Group);
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.Contains(TestData.Film.Id, h.State.Wishlist);
    }

    [Fact]
    public async Task IdentityReplacementCannotAdoptOldSharedCacheOrPending()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        await h.Session.ToggleWishlistAsync(TestData.Film);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        h.Server.Identity = TestData.OtherUser;
        await h.Session.AuthenticateAsync();
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.Empty((await h.Session.Store.SharedWishlistAsync(TestData.User.IdentityId)).Pending);
        var snapshot = await h.Session.Store.SnapshotAsync(TestData.User.IdentityId, "");
        Assert.Contains(TestData.Film.Id, snapshot.Wishlist);
    }

    [Fact]
    public async Task DemoSupportsGroupedWishlistAndExplicitShareUnshare()
    {
        await using var session = await ClientSession.CreateDemoAsync(automaticSync: false);
        Assert.NotEmpty(session.State.SharedWishlist.Items);
        var movie = DemoCatalog.Movies.First();
        await session.ShareWishlistAsync(movie, true);
        await session.SyncAsync();
        Assert.True(session.State.SharedWishlist.Own[movie.Id].Shared);
        await session.ShareWishlistAsync(movie, false);
        await session.SyncAsync();
        Assert.False(session.State.SharedWishlist.Own[movie.Id].Shared);
        Assert.NotEmpty(Assert.Single(session.State.SharedWishlist.Items, i => i.Movie.Id == movie.Id).Members);
    }

    [Fact]
    public async Task StalePageCannotRepopulateCacheAfterMembershipLoss()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        h.Server.Wishlist.Add(new(TestData.Film, [new Member("friend", "Bea")]));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Server.AfterResponse = async r =>
        {
            if (r.Path != "groups/group-a/wishlist") return;
            entered.TrySetResult();
            await release.Task;
        };
        var refresh = h.Session.RefreshWishlistAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        h.Server.Group = null;
        await h.Session.RefreshFeedAsync();
        release.SetResult();
        await Assert.ThrowsAsync<OperationCanceledException>(() => refresh);
        Assert.Null(h.State.Group);
        Assert.Empty(h.State.SharedWishlist.Items);
        Assert.Empty((await h.Session.Store.SharedWishlistAsync(TestData.User.IdentityId)).Items);
    }

    [Fact]
    public async Task InFlightOldIdentityFinishesBeforeAdoptionAndCannotOverwriteNewIdentity()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        h.Server.Wishlist.Add(new(TestData.Film, [new Member("friend", "Bea")]));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Server.AfterResponse = async r =>
        {
            if (r.Path != "groups/group-a/wishlist") return;
            entered.TrySetResult();
            await release.Task;
        };
        var refresh = h.Session.RefreshWishlistAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        h.Server.Identity = TestData.OtherUser;
        var adopt = h.Session.AuthenticateAsync();
        Assert.False(adopt.IsCompleted);
        release.SetResult();
        await refresh;
        await adopt;
        Assert.Equal(TestData.OtherUser.IdentityId, h.State.IdentityId);
        Assert.Empty(h.State.SharedWishlist.Items);
        Assert.Empty((await h.Session.Store.SharedWishlistAsync(TestData.User.IdentityId)).Items);
    }

    [Fact]
    public async Task StalePageCannotRestoreRemovedMembersAttribution()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        h.Server.Wishlist.Add(new(TestData.Film, [new Member("removed", "Bea")]));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Server.AfterResponse = async r =>
        {
            if (r.Path != "groups/group-a/wishlist") return;
            entered.TrySetResult();
            await release.Task;
        };
        var refresh = h.Session.RefreshWishlistAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await h.Session.Store.AdoptGroupAsync(TestData.User.IdentityId, TestData.Circle with
        {
            Members = [new Member(TestData.User.IdentityId, "Renamed Alex")]
        });
        release.SetResult();
        await Assert.ThrowsAsync<OperationCanceledException>(() => refresh);
        Assert.Empty(h.State.SharedWishlist.Items);
    }

    [Fact]
    public async Task CredentialRevocationClearsSharedCacheAndPendingWithoutDeletingPrivateSave()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        await h.Session.ToggleWishlistAsync(TestData.Film);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        h.Server.ValidCredential = false;
        await Assert.ThrowsAsync<ApiException>(() => h.Session.SyncAsync());
        Assert.Equal(AccountStatus.Revoked, h.State.Status);
        Assert.Empty((await h.Session.Store.SharedWishlistAsync(TestData.User.IdentityId)).Pending);
        Assert.Contains(TestData.Film.Id, h.State.Wishlist);
    }

    [Fact]
    public async Task FailedStorageCommitDoesNotPublishOrSendSharingIntent()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        h.Session.Store.BeforeCommit = operation =>
        {
            if (operation == "shared-wishlist") throw new IOException("Disk full.");
        };
        await Assert.ThrowsAsync<StorageException>(() => h.Session.ShareWishlistAsync(TestData.Film, true));
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.Empty(h.Server.Requests(HttpMethod.Put, "groups/"));
    }

    [Fact]
    public async Task VersionOneDatabaseMigratesWithoutLosingPrivateWishlist()
    {
        await using var h = await Open();
        await h.Session.ToggleWishlistAsync(TestData.Film);
        await h.Session.DisposeAsync();
        using (var db = new SQLite.SQLiteConnection(h.DatabasePath))
        {
            db.Execute("UPDATE meta SET Value = '1' WHERE Key = 'schema'");
            db.Execute("DROP TABLE shared_wishlist");
        }
        await h.OpenAsync();
        Assert.Equal(LocalStore.CurrentSchemaVersion, h.Session.Store.SchemaVersion);
        Assert.Contains(TestData.Film.Id, h.State.Wishlist);
        Assert.Empty(h.State.SharedWishlist.Pending);
    }

    [Fact]
    public async Task OfflineIntentCommitsWithoutWaitingForInFlightNetworkRequest()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Server.AfterResponse = async r =>
        {
            if (r.Path != "groups/group-a/wishlist") return;
            entered.TrySetResult();
            await release.Task;
        };
        var refresh = h.Session.RefreshWishlistAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            await h.Session.ShareWishlistAsync(TestData.Film, true).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Single(h.State.SharedWishlist.Pending);
            Assert.Null(h.State.SharedWishlist.Pending[0].Prepared);
        }
        finally { release.SetResult(); }
        await refresh;
    }

    [Fact]
    public async Task DefinitiveConflictStillShowsFailureWhenFollowUpStateReadFails()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        await h.Session.LoadWishlistStateAsync(TestData.Film.Id);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        h.Server.Intercept = r => r.Path.EndsWith("/wishlist/" + TestData.Film.Id)
            ? TestData.Error(r.Method == HttpMethod.Put ? HttpStatusCode.Conflict : HttpStatusCode.Forbidden) : null;
        await h.Session.SyncAsync();
        Assert.True(Assert.Single(h.State.SharedWishlist.Pending).Conflict);
        Assert.Contains("Failed", h.State.SharedWishlist.Status(TestData.Film.Id));
        Assert.False(h.State.SharedWishlist.Own.ContainsKey(TestData.Film.Id));
    }

    [Fact]
    public async Task ConflictStaysFailedWhenMembershipRefreshIsUnavailable()
    {
        await using var h = await Open();
        await h.Session.SyncAsync();
        await h.Session.LoadWishlistStateAsync(TestData.Film.Id);
        await h.Session.ShareWishlistAsync(TestData.Film, true);
        var meRequests = 0;
        h.Server.Intercept = r =>
        {
            if (r.Path == "me" && ++meRequests > 1) return TestData.Error(HttpStatusCode.ServiceUnavailable);
            return r.Method == HttpMethod.Put ? TestData.Error(HttpStatusCode.Conflict) : null;
        };
        await Assert.ThrowsAsync<ApiException>(() => h.Session.SyncAsync());
        Assert.True(Assert.Single(h.State.SharedWishlist.Pending).Conflict);
        Assert.Contains("Failed", h.State.SharedWishlist.Status(TestData.Film.Id));
        Assert.False(h.State.SharedWishlist.Own.ContainsKey(TestData.Film.Id));
    }

    [Fact]
    public void SharingStatusNeverImpliesSuccessBeforeAcknowledgement()
    {
        var data = new SharedWishlistData();
        Assert.Equal("Not shared with this circle", data.Status(1));
        data.Pending.Add(new(1, true, "add"));
        Assert.Equal("Waiting to share", data.Status(1));
        data.Pending.Add(new(1, false, "remove"));
        Assert.Equal("Waiting to remove", data.Status(1));
        data.Pending[0] = data.Pending[0] with { Error = "Offline" };
        Assert.Equal("Waiting to remove · Failed — retry", data.Status(1));
        data.Pending.Clear();
        data.Own[1] = new(1, "membership", true, "v1");
        Assert.Equal("Shared with this circle", data.Status(1));
        Assert.Equal("Nobody has shared a movie with this circle yet.", SharedWishlistData.EmptyText);
    }

    [Fact]
    public async Task CachedOfflineStateRecoversAfterSuccessfulWishlistRetry()
    {
        await using var h = await Open();
        h.Server.Wishlist.Add(new(TestData.Film, [new Member("friend", "Bea")]));
        await h.Session.SyncAsync();
        h.Server.Offline = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => h.Session.RefreshWishlistAsync());
        Assert.False(h.State.Sync.IsOnline);
        Assert.Single(h.State.SharedWishlist.Items);
        h.Server.Offline = false;
        await h.Session.RefreshWishlistAsync();
        Assert.True(h.State.Sync.IsOnline);
        Assert.Null(h.Session.WishlistError);
        Assert.Single(h.State.SharedWishlist.Items);
    }
}
