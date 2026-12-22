using System.Net;

namespace TheaterLog.Client.Tests;

public sealed class WishlistCrewViewingsTests
{
    private static readonly Member Sam = new("sam", "Sam");
    private static readonly Member Jo = new("jo", "Jo");
    private static readonly Group Crew = TestData.Circle with
    {
        Members = [.. TestData.Circle.Members, Sam, Jo]
    };

    private static bool IsStats(LoggedRequest request) => request.Path.EndsWith("/stats", StringComparison.Ordinal);

    private static async Task<Harness> Open()
    {
        var h = await Harness.CreateAsync(beforeOpen: h =>
        {
            h.Server.Group = Crew;
            return Task.CompletedTask;
        });
        await h.Session.SyncAsync();
        await h.Session.ToggleWishlistAsync(TestData.Film);
        return h;
    }

    private static void Seen(Harness h, params Member[] members) =>
        h.Server.Intercept = request => IsStats(request)
            ? TestData.Json(new MovieStats(null, members, [], []), ClientJson.Default.MovieStats) : null;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task FullStatsCountDistinctOtherCurrentMembersNotWishlistIntentionsOrFeed(int count)
    {
        await using var h = await Open();
        Member[] seen = [Crew.Members[0], Sam, Sam, Jo, new("departed", "Not in this crew")];
        Seen(h, seen.Where(m => m.IdentityId is not ("sam" or "jo") ||
            m.IdentityId == "sam" && count > 0 || m.IdentityId == "jo" && count > 1).ToArray());
        // The paged feed is empty and intentions include both members. Neither is evidence of viewing.
        h.Server.Wishlist.Add(new WishlistItem(TestData.Film, [Sam, Jo]));
        await h.Session.RefreshWishlistAsync();
        Assert.Empty(h.State.Feed);
        var radar = new WishlistCrewViewings(h.Session);

        await radar.UpdateAsync(h.State, [TestData.Film.Id]);

        var status = Assert.IsType<CrewViewingStatus>(radar.For(TestData.Film.Id));
        Assert.True(status.IsKnown);
        Assert.False(status.IsCached);
        Assert.Equal(count, status.Viewers!.Count);
        Assert.DoesNotContain(status.Viewers, m => m.IdentityId == TestData.User.IdentityId);
        Assert.DoesNotContain(status.Viewers, m => m.IdentityId == "departed");
        Assert.Contains(count == 1 ? "Seen by 1 crew member" : count == 2 ? "Seen by 2 crew members" : "No other", status.Text);
        Assert.All(status.Viewers, m => Assert.Contains(m.DisplayName, status.AccessibilityText));
        Assert.Single(h.Server.Log, IsStats);
        Assert.Contains(TestData.Film.Id, h.State.Wishlist);
        Assert.Empty(h.State.Diary);
        Assert.Empty(h.State.Outbox);
        Assert.Empty(h.State.SharedWishlist.Pending);
        Assert.DoesNotContain(h.Server.Log, r => r.Method != HttpMethod.Get);
    }

    [Fact]
    public async Task CircleWishlistIncludesSelfAndOnlyChecksSharedMovies()
    {
        await using var h = await Open();
        await h.Session.ToggleWishlistAsync(TestData.SecondFilm);
        h.Server.Wishlist.Add(new WishlistItem(TestData.Film, [Sam]));
        await h.Session.RefreshWishlistAsync();
        Seen(h, Crew.Members[0], Sam, Sam);
        var radar = new WishlistCrewViewings(h.Session, includeSelf: true, sharedWishlist: true);

        await radar.UpdateAsync(h.State, [TestData.Film.Id, TestData.SecondFilm.Id, 9999]);

        var status = Assert.IsType<CrewViewingStatus>(radar.For(TestData.Film.Id));
        Assert.True(status.IsKnown);
        Assert.Equal([TestData.User.IdentityId, Sam.IdentityId], status.Viewers!.Select(m => m.IdentityId));
        Assert.Equal("Seen by 2 crew members", status.Text);
        Assert.Contains("You", status.AccessibilityText);
        Assert.Contains(Sam.DisplayName, status.AccessibilityText);
        Assert.Null(radar.For(TestData.SecondFilm.Id));
        Assert.Null(radar.For(9999));
        Assert.Single(h.Server.Log, IsStats);
        Assert.Contains("/" + TestData.Film.Id + "/", h.Server.Log.Single(IsStats).Path);
    }

    [Fact]
    public async Task CircleWishlistKnownZeroIncludesCurrentViewerInItsWording()
    {
        await using var h = await Open();
        h.Server.Wishlist.Add(new WishlistItem(TestData.Film, [Sam]));
        await h.Session.RefreshWishlistAsync();
        Seen(h);
        var radar = new WishlistCrewViewings(h.Session, includeSelf: true, sharedWishlist: true);

        await radar.UpdateAsync(h.State, [TestData.Film.Id]);

        Assert.Equal("No crew members have seen this yet", radar.For(TestData.Film.Id)!.Text);
    }

    [Fact]
    public async Task FeedViewerDoesNotOverrideAnAuthoritativeZero()
    {
        await using var h = await Open();
        var sample = DemoCatalog.FriendFeed(h.Clock.GetUtcNow()).First();
        h.Server.Feed.Add(sample with { Movie = TestData.Film, IdentityId = Sam.IdentityId, DisplayName = Sam.DisplayName });
        await h.Session.RefreshFeedAsync();
        Seen(h);
        var radar = new WishlistCrewViewings(h.Session);

        await radar.UpdateAsync(h.State, [TestData.Film.Id]);

        Assert.Empty(radar.For(TestData.Film.Id)!.Viewers!);
        Assert.True(radar.For(TestData.Film.Id)!.IsKnown);
    }

    [Fact]
    public async Task OlderViewingOutsideTheLoadedFeedPageStillShowsAsSeen()
    {
        await using var h = await Open();
        var sample = DemoCatalog.FriendFeed(h.Clock.GetUtcNow()).First();
        h.Server.Feed.AddRange(Enumerable.Range(0, 50).Select(i =>
            sample with { Id = "recent-" + i, Movie = TestData.SecondFilm }));
        h.Server.Feed.Add(sample with { Id = "older", Movie = TestData.Film, IdentityId = Sam.IdentityId });
        await h.Session.RefreshFeedAsync();
        Assert.True(h.State.FeedHasMore);
        Assert.DoesNotContain(h.State.Feed, item => item.Movie.Id == TestData.Film.Id);
        Seen(h, Sam);
        var radar = new WishlistCrewViewings(h.Session);

        await radar.UpdateAsync(h.State, [TestData.Film.Id]);

        Assert.Equal(Sam.IdentityId, Assert.Single(radar.For(TestData.Film.Id)!.Viewers!).IdentityId);
        Assert.DoesNotContain(h.Server.Log, r => r.Path.EndsWith("/feed") && r.Query.Contains("cursor="));
    }

    [Fact]
    public async Task UnknownAndOfflineNeverClaimNobodyHasSeenIt()
    {
        await using var h = await Open();
        var radar = new WishlistCrewViewings(h.Session);
        await SetOnline(h, false);

        await radar.UpdateAsync(h.State, [TestData.Film.Id]);

        var offline = radar.For(TestData.Film.Id)!;
        Assert.False(offline.IsKnown);
        Assert.Null(offline.Viewers);
        Assert.Contains("Connect", offline.Text);
        Assert.DoesNotContain(h.Server.Log, IsStats);
        await SetOnline(h, true);
        await radar.UpdateAsync(h.State, []);
        Assert.False(radar.For(TestData.Film.Id)!.IsKnown);
        Assert.DoesNotContain("No other", radar.For(TestData.Film.Id)!.Text);
    }

    [Fact]
    public async Task PositivesAreExplicitlyCachedOfflineAndAfterFailedRefreshWhileZerosBecomeUnknown()
    {
        await using var h = await Open();
        Seen(h, Sam);
        var radar = new WishlistCrewViewings(h.Session);
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        await SetOnline(h, false);
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        Assert.True(radar.For(TestData.Film.Id)!.IsCached);
        Assert.Contains("cached", radar.For(TestData.Film.Id)!.Text);
        Assert.Contains("Connect", radar.For(TestData.Film.Id)!.Text);

        await SetOnline(h, true);
        h.Server.Offline = true;
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        Assert.True(radar.For(TestData.Film.Id)!.IsCached);
        Assert.Contains("offline", radar.For(TestData.Film.Id)!.Text);
        Assert.NotNull(radar.For(TestData.Film.Id)!.Error);

        h.Server.Offline = false;
        Seen(h);
        await radar.UpdateAsync(h.State, [TestData.Film.Id], refresh: true);
        Assert.True(radar.For(TestData.Film.Id)!.IsKnown);
        Assert.Empty(radar.For(TestData.Film.Id)!.Viewers!);
        h.Server.Offline = true;
        await radar.UpdateAsync(h.State, [TestData.Film.Id], refresh: true);
        Assert.False(radar.For(TestData.Film.Id)!.IsKnown);
        Assert.Null(radar.For(TestData.Film.Id)!.Viewers);
        Assert.DoesNotContain("No other", radar.For(TestData.Film.Id)!.Text);
        var attempts = h.Server.Log.Count(IsStats);
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        Assert.Equal(attempts, h.Server.Log.Count(IsStats)); // No retry loop on an error render.
    }

    [Fact]
    public async Task LoadingAndServerErrorsRemainUnknown()
    {
        await using var h = await Open();
        h.Server.Intercept = request => IsStats(request) ? TestData.Error(HttpStatusCode.ServiceUnavailable) : null;
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Server.AfterResponse = async request =>
        {
            if (!IsStats(request)) return;
            received.TrySetResult();
            await release.Task;
        };
        var radar = new WishlistCrewViewings(h.Session);
        var load = radar.UpdateAsync(h.State, [TestData.Film.Id]);
        await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(radar.For(TestData.Film.Id)!.IsLoading);
        Assert.Contains("Checking", radar.For(TestData.Film.Id)!.Text);
        release.SetResult();
        await load;
        Assert.False(radar.For(TestData.Film.Id)!.IsLoading);
        Assert.False(radar.For(TestData.Film.Id)!.IsKnown);
        Assert.Contains("unavailable", radar.For(TestData.Film.Id)!.Text);
    }

    [Fact]
    public async Task ExplicitRetryRechecksFailedVisibleCardsWithoutAStateChange()
    {
        await using var h = await Open();
        h.Server.Intercept = request => IsStats(request) ? TestData.Error(HttpStatusCode.ServiceUnavailable) : null;
        var radar = new WishlistCrewViewings(h.Session);
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        Assert.False(radar.For(TestData.Film.Id)!.IsKnown);
        Assert.NotNull(radar.For(TestData.Film.Id)!.Error);

        Seen(h, Sam);
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        Assert.Single(h.Server.Log, IsStats);
        await radar.UpdateAsync(h.State, [TestData.Film.Id], refresh: true);

        Assert.Equal(2, h.Server.Log.Count(IsStats));
        Assert.True(radar.For(TestData.Film.Id)!.IsKnown);
        Assert.Null(radar.For(TestData.Film.Id)!.Error);
        Assert.Equal(Sam.IdentityId, Assert.Single(radar.For(TestData.Film.Id)!.Viewers!).IdentityId);
    }

    [Fact]
    public async Task SyncCompletionRemovesDeletedOrUnsharedViewingsEvenWithUnchangedClock()
    {
        await using var h = await Open();
        Seen(h, Sam);
        var radar = new WishlistCrewViewings(h.Session);
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        Seen(h); // The only actual visit was deleted or made private.
        var timestamp = h.State.Sync.LastSyncedAt;
        await h.Session.SyncAsync();
        // SessionHost can coalesce the entire sync into this final snapshot.
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);

        Assert.Equal(timestamp, h.State.Sync.LastSyncedAt);
        Assert.True(radar.For(TestData.Film.Id)!.IsKnown);
        Assert.Empty(radar.For(TestData.Film.Id)!.Viewers!);
        Assert.Equal(2, h.Server.Log.Count(IsStats));
    }

    [Fact]
    public async Task WishlistAndViewingChangesAndPageReturnRefreshVisibleCards()
    {
        await using var h = await Open();
        Seen(h, Sam);
        var radar = new WishlistCrewViewings(h.Session);
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        Assert.Single(h.Server.Log, IsStats);

        await h.Session.SaveViewingAsync(TestData.Visit(TestData.SecondFilm));
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        await h.Session.ToggleWishlistAsync(TestData.SecondFilm);
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        await radar.UpdateAsync(h.State, []);
        await radar.UpdateAsync(h.State, [TestData.Film.Id], refresh: true);
        Assert.Equal(4, h.Server.Log.Count(IsStats));

        await h.Session.ToggleWishlistAsync(TestData.Film);
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        Assert.Null(radar.For(TestData.Film.Id));
        Assert.Equal(4, h.Server.Log.Count(IsStats));
    }

    [Theory]
    [InlineData("roster", 200)]
    [InlineData("roster", 500)]
    [InlineData("membership", 200)]
    [InlineData("membership", 403)]
    [InlineData("group", 200)]
    [InlineData("group", 401)]
    [InlineData("group", 403)]
    [InlineData("identity", 200)]
    [InlineData("identity", 401)]
    public async Task StaleStatsNeverApplyOrClearOrRevokeANewerScope(string change, int response)
    {
        await using var h = await Open();
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Server.Intercept = request => IsStats(request)
            ? response == 200 ? TestData.Json(new MovieStats(null, [Sam], [], []), ClientJson.Default.MovieStats)
                : TestData.Error((HttpStatusCode)response) : null;
        h.Server.AfterResponse = async request =>
        {
            if (!IsStats(request)) return;
            received.TrySetResult();
            await release.Task;
        };
        var load = h.Session.StatsAsync(TestData.Film.Id);
        await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (change == "identity")
        {
            h.Server.Identity = TestData.OtherUser;
            await h.Session.AuthenticateAsync(TestData.OtherUser.RecoveryCode);
        }
        h.Server.Group = change switch
        {
            "roster" => Crew with { Members = [Crew.Members[0], Jo] },
            "membership" => Crew with { MembershipId = "new-membership" },
            "group" => Crew with { Id = "group-b", MembershipId = "membership-b" },
            _ => Crew with { OwnerId = TestData.OtherUser.IdentityId, MembershipId = "identity-b-membership",
                Members = [new Member(TestData.OtherUser.IdentityId, "Other"), Sam] }
        };
        await h.Session.SyncAsync();
        release.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load);

        Assert.Equal(AccountStatus.Active, h.State.Status);
        Assert.Equal(DiaryMath.SharingSignature(h.Server.Group), DiaryMath.SharingSignature(Assert.Single(h.State.Groups)));
        if (change is "group" or "membership")
        {
            Assert.Null(h.State.Group);
            Assert.True(h.State.NeedsSelection);
        }
        else Assert.NotNull(h.State.Group);
        Assert.Equal(change == "identity" ? TestData.OtherUser.IdentityId : TestData.User.IdentityId, h.State.IdentityId);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(500)]
    public async Task ReusedVisibleCardDiscardsPreviousMovieCompletionAndErrors(int response)
    {
        await using var h = await Open();
        await h.Session.ToggleWishlistAsync(TestData.SecondFilm);
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Server.Intercept = request => IsStats(request) && request.Path.Contains("/123/")
            ? response == 200 ? TestData.Json(new MovieStats(null, [Sam], [], []), ClientJson.Default.MovieStats)
                : TestData.Error((HttpStatusCode)response) : null;
        h.Server.AfterResponse = async request =>
        {
            if (!IsStats(request) || !request.Path.Contains("/123/")) return;
            received.TrySetResult();
            await release.Task;
        };
        var radar = new WishlistCrewViewings(h.Session);
        var previousBinding = radar.UpdateAsync(h.State, [TestData.Film.Id]);
        await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await radar.UpdateAsync(h.State, [TestData.SecondFilm.Id]);
        release.SetResult();
        await previousBinding;

        Assert.True(radar.For(TestData.SecondFilm.Id)!.IsKnown);
        Assert.Empty(radar.For(TestData.SecondFilm.Id)!.Viewers!);
        Assert.Null(radar.For(TestData.SecondFilm.Id)!.Error);
        Assert.False(radar.For(TestData.Film.Id)!.IsKnown);
        Assert.Null(radar.For(TestData.Film.Id)!.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MembershipOrRosterChangeDropsCachedAttributionAndPendingErrors(bool incarnation)
    {
        await using var h = await Open();
        Seen(h, Sam);
        var radar = new WishlistCrewViewings(h.Session);
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Server.Intercept = request => IsStats(request) ? TestData.Error(HttpStatusCode.InternalServerError) : null;
        h.Server.AfterResponse = async request =>
        {
            if (!IsStats(request)) return;
            received.TrySetResult();
            await release.Task;
        };
        var old = radar.UpdateAsync(h.State, [TestData.Film.Id], refresh: true);
        await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        h.Server.Group = incarnation ? Crew with { MembershipId = "rejoined" }
            : Crew with { Members = [Crew.Members[0], Jo] };
        await h.Session.SyncAsync();
        if (incarnation)
        {
            await radar.UpdateAsync(h.State, []);
            Assert.Null(radar.For(TestData.Film.Id));
            await h.Session.SelectGroupAsync(h.Server.Group);
        }
        await radar.UpdateAsync(h.State, []);
        Assert.Null(radar.For(TestData.Film.Id)!.Viewers);
        Assert.DoesNotContain("Sam", radar.For(TestData.Film.Id)!.AccessibilityText);
        release.SetResult();
        await old;
        Assert.Null(radar.For(TestData.Film.Id)!.Error);
    }

    [Fact]
    public async Task IdentityReplacementCannotReuseCachedNamesOrAnOlderRequestError()
    {
        await using var h = await Open();
        Seen(h, Sam);
        var radar = new WishlistCrewViewings(h.Session);
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Server.Intercept = request => IsStats(request) ? TestData.Error(HttpStatusCode.InternalServerError) : null;
        h.Server.AfterResponse = async request =>
        {
            if (!IsStats(request)) return;
            received.TrySetResult();
            await release.Task;
        };
        var previousIdentity = radar.UpdateAsync(h.State, [TestData.Film.Id], refresh: true);
        await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        h.Server.Identity = TestData.OtherUser;
        await h.Session.AuthenticateAsync(TestData.OtherUser.RecoveryCode);
        h.Server.Group = Crew with { OwnerId = TestData.OtherUser.IdentityId, MembershipId = "other-membership",
            Members = [new Member(TestData.OtherUser.IdentityId, "Other"), Sam, Jo] };
        await h.Session.SyncAsync();
        await h.Session.ToggleWishlistAsync(TestData.Film);
        await radar.UpdateAsync(h.State, []);
        release.SetResult();
        await previousIdentity;

        Assert.Null(radar.For(TestData.Film.Id)!.Viewers);
        Assert.Null(radar.For(TestData.Film.Id)!.Error);
        Assert.False(radar.For(TestData.Film.Id)!.IsKnown);
        Assert.DoesNotContain("Sam", radar.For(TestData.Film.Id)!.AccessibilityText);
        Assert.Equal(AccountStatus.Active, h.State.Status);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task CurrentAuthorizationFailuresRevokeCredentialOrRefreshMembership(int response)
    {
        await using var h = await Open();
        h.Server.Intercept = request => IsStats(request) ? TestData.Error((HttpStatusCode)response) : null;
        if (response == 401)
        {
            await Assert.ThrowsAsync<ApiException>(() => h.Session.StatsAsync(TestData.Film.Id));
            Assert.Equal(AccountStatus.Revoked, h.State.Status);
            await h.RestartAsync();
            Assert.Equal(AccountStatus.Revoked, h.State.Status);
        }
        else
        {
            Assert.Null(await h.Session.StatsAsync(TestData.Film.Id));
            Assert.Equal(Crew.MembershipId, h.State.Group?.MembershipId);
            Assert.Equal("me", h.Server.Log.Last().Path);
        }
        Assert.Contains(TestData.Film.Id, h.State.Wishlist);
    }

    [Fact]
    public async Task OnlyVisibleWishlistMoviesLoadAndAtMostThreeRequestsRunAtOnce()
    {
        await using var h = await Open();
        var ids = Enumerable.Range(1000, 10).ToArray();
        foreach (var id in ids) await h.Session.ToggleWishlistAsync(TestData.Film with { Id = id });
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        h.Server.AfterResponse = async request =>
        {
            if (!IsStats(request)) return;
            if (Interlocked.Increment(ref count) == 3) received.TrySetResult();
            await release.Task;
        };
        var radar = new WishlistCrewViewings(h.Session);
        var loading = radar.UpdateAsync(h.State, [.. ids, 9999]); // A search result is not a private wishlist item.
        await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, h.Server.Log.Count(IsStats));
        Assert.Null(radar.For(9999));
        await radar.UpdateAsync(h.State, [ids[^1]]);
        release.SetResult();
        await loading;

        Assert.Equal(4, h.Server.Log.Count(IsStats));
        Assert.True(radar.For(ids[^1])!.IsKnown);
        Assert.DoesNotContain(h.Server.Log, r => r.Path.Contains("/9999/"));
    }

    [Fact]
    public async Task NonsharingAndRevokedScopesNeverRequestAndDemoUsesOnlyItsIsolatedBackend()
    {
        await using var h = await Open();
        var radar = new WishlistCrewViewings(h.Session);
        await h.Session.LeaveGroupAsync(deleteGroup: true);
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        Assert.Null(radar.For(TestData.Film.Id));
        Assert.DoesNotContain(h.Server.Log, IsStats);
        Assert.Contains(TestData.Film.Id, h.State.Wishlist);

        await using var demo = await ClientSession.CreateDemoAsync(automaticSync: false);
        var film = DemoCatalog.Movies.First(m => DemoCatalog.Stats(m.Id, DemoCatalog.FriendFeed(DateTimeOffset.UtcNow)).Seen.Count > 0);
        await demo.ToggleWishlistAsync(film);
        var sampleRadar = new WishlistCrewViewings(demo);
        await sampleRadar.UpdateAsync(demo.State, [film.Id]);
        Assert.True(sampleRadar.For(film.Id)!.IsKnown);
        Assert.NotEmpty(sampleRadar.For(film.Id)!.Viewers!);
        Assert.DoesNotContain(h.Server.Log, IsStats);
        Assert.DoesNotContain(film.Id, h.State.Wishlist.Where(id => id != TestData.Film.Id));

        await h.Session.CreateGroupAsync("New", "Alex");
        h.Server.ValidCredential = false;
        await Assert.ThrowsAsync<ApiException>(() => h.Session.SyncAsync());
        await radar.UpdateAsync(h.State, [TestData.Film.Id]);
        Assert.Null(radar.For(TestData.Film.Id));
        Assert.DoesNotContain(h.Server.Log, IsStats);
    }

    private static async Task SetOnline(Harness h, bool online)
    {
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observe(object? sender, SessionState state)
        {
            if (state.Sync.IsOnline == online) changed.TrySetResult();
        }
        h.Session.StateChanged += Observe;
        try
        {
            h.Session.SetOnline(online);
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { h.Session.StateChanged -= Observe; }
    }
}
