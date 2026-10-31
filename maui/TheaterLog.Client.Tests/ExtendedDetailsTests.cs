using System.Net;

namespace TheaterLog.Client.Tests;

public sealed class ExtendedDetailsTests
{
    private static MovieDetails Details(int id, DateTimeOffset now) =>
        new(id, 1, "Tagline", "Original title", "en", "PG", ["Director"],
            [new MovieCast("Actor", "Character", null)], "abcdefghijk", now);

    [Fact]
    public async Task OnlyExplicitLoadRequestsDetailsAndFreshCacheSurvivesOfflineRelaunch()
    {
        await using var h = await Harness.CreateAsync();
        h.Server.Intercept = request => request.Path == "movies/123/details"
            ? TestData.Json(Details(123, h.Clock.GetUtcNow()), ClientJson.Default.MovieDetails) : null;
        await h.Session.SearchAsync("movie");
        await h.Session.MovieAsync(123);
        await h.Session.ToggleWishlistAsync(TestData.Film);
        await h.Session.HydrateAsync();
        Assert.DoesNotContain(h.Server.Log, request => request.Path.EndsWith("/details"));
        Assert.Null(await h.Session.CachedDetailsAsync(123));
        var result = await h.Session.ExtendedDetailsAsync(123);
        Assert.Equal("Tagline", result.Details!.Tagline);
        await h.RestartAsync();
        h.Server.Offline = true;
        Assert.Equal("Tagline", (await h.Session.CachedDetailsAsync(123))!.Details!.Tagline);
        await h.Session.ExtendedDetailsAsync(123);
        Assert.Single(h.Server.Log, request => request.Path == "movies/123/details");
        h.Clock.Advance(TimeSpan.FromDays(30));
        Assert.False((await h.Session.CachedDetailsAsync(123))!.IsFresh(h.Clock.GetUtcNow()));
        await Assert.ThrowsAsync<HttpRequestException>(() => h.Session.ExtendedDetailsAsync(123));
        Assert.Equal("Tagline", (await h.Session.CachedDetailsAsync(123))!.Details!.Tagline);
        h.Server.Offline = false;
        var refreshed = await h.Session.ExtendedDetailsAsync(123);
        Assert.True(refreshed.IsFresh(h.Clock.GetUtcNow()));
    }

    [Fact]
    public async Task ConcurrentCallersShareRequestAndCancelledWaiterDoesNotCancelOtherWaiter()
    {
        await using var h = await Harness.CreateAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Server.Intercept = request => request.Path.EndsWith("/details")
            ? TestData.Json(Details(123, h.Clock.GetUtcNow()), ClientJson.Default.MovieDetails) : null;
        h.Server.AfterResponse = async request =>
        {
            if (!request.Path.EndsWith("/details")) return;
            entered.TrySetResult();
            await release.Task;
        };
        using var cancel = new CancellationTokenSource();
        var first = h.Session.ExtendedDetailsAsync(123, cancel.Token);
        await entered.Task;
        var second = h.Session.ExtendedDetailsAsync(123);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        release.SetResult();
        Assert.NotNull((await second).Details);
        Assert.Single(h.Server.Log);
    }

    [Fact]
    public async Task UnavailableIsCachedAndDelayedResponseCannotRepopulateDeletedIdentity()
    {
        await using var h = await Harness.CreateAsync();
        h.Server.Intercept = request => request.Path.EndsWith("/details")
            ? TestData.Error(HttpStatusCode.NotFound) : null;
        Assert.True((await h.Session.ExtendedDetailsAsync(123)).Unavailable);
        Assert.True((await h.Session.ExtendedDetailsAsync(123)).Unavailable);
        Assert.Single(h.Server.Log);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Server.Intercept = request => request.Path.EndsWith("/details")
            ? TestData.Json(Details(456, h.Clock.GetUtcNow()), ClientJson.Default.MovieDetails) : null;
        h.Server.AfterResponse = async request =>
        {
            if (request.Path != "movies/456/details") return;
            entered.SetResult();
            await release.Task;
        };
        var delayed = h.Session.ExtendedDetailsAsync(456);
        await entered.Task;
        await h.Session.DeleteIdentityAsync();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => delayed);
        Assert.Null(await h.Session.Store.MovieDetailsAsync(TestData.User.IdentityId, 456));
        Assert.Null(await h.Session.Store.MovieDetailsAsync(TestData.User.IdentityId, 123));
    }

    [Fact]
    public async Task LruPruningProtectsSavedMoviesAndIdentitySwitchClearsDetailsOnly()
    {
        var clock = new ManualClock(TestData.Start);
        await using var store = new LocalStore(":memory:", clock);
        await store.CompleteAdoptionAsync("a");
        await store.SetFavoriteAsync("a", 1, true);
        await store.SetWishlistAsync("a", TestData.SecondFilm, true);
        await store.CacheMovieDetailsAsync("a", 1, Details(1, clock.GetUtcNow()));
        await store.CacheMovieDetailsAsync("a", 456, Details(456, clock.GetUtcNow()));
        await store.CacheMovieDetailsAsync("a", 2, Details(2, clock.GetUtcNow()));
        for (var id = 3; id <= 202; id++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            await store.CacheMovieDetailsAsync("a", id, Details(id, clock.GetUtcNow()));
        }
        Assert.Null(await store.MovieDetailsAsync("a", 2));
        Assert.NotNull(await store.MovieDetailsAsync("a", 1));
        Assert.NotNull(await store.MovieDetailsAsync("a", 456));
        Assert.Null(await store.MovieDetailsAsync("b", 1));
        await store.CompleteAdoptionAsync("b");
        Assert.Null(await store.MovieDetailsAsync("a", 1));
        Assert.Contains(1, (await store.SnapshotAsync("a", "")).Favorites);
    }

    [Fact]
    public async Task HardRetentionDiscardsSavedMetadataAt180DaysWithoutBackgroundFetch()
    {
        await using var h = await Harness.CreateAsync();
        await h.Session.ToggleFavoriteAsync(TestData.Film);
        await h.Session.Store.CacheMovieDetailsAsync(TestData.User.IdentityId, 123, Details(123, h.Clock.GetUtcNow()));
        h.Clock.Advance(LocalStore.ExtendedDetailsRetention - TimeSpan.FromSeconds(1));
        Assert.NotNull(await h.Session.CachedDetailsAsync(123));
        h.Clock.Advance(TimeSpan.FromSeconds(1));
        await h.RestartAsync();
        Assert.Null(await h.Session.CachedDetailsAsync(123));
        Assert.Contains(123, h.State.Favorites);
        Assert.Empty(h.Server.Log);
        h.Server.Offline = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => h.Session.ExtendedDetailsAsync(123));
        Assert.Null(await h.Session.CachedDetailsAsync(123));
    }

    [Fact]
    public async Task HardRetentionDropsOldPayloadButKeepsFreshUnavailableMarker()
    {
        var clock = new ManualClock(TestData.Start);
        await using var store = new LocalStore(":memory:", clock);
        await store.CacheMovieDetailsAsync("a", 123, Details(123, clock.GetUtcNow()));
        clock.Advance(TimeSpan.FromDays(179.5));
        await store.CacheMovieDetailsAsync("a", 123, null);
        clock.Advance(TimeSpan.FromDays(0.5));
        var marker = await store.MovieDetailsAsync("a", 123);
        Assert.NotNull(marker);
        Assert.Null(marker.Details);
        Assert.True(marker.Unavailable);
        Assert.True(marker.IsFresh(clock.GetUtcNow()));
    }

    [Fact]
    public async Task DemoDetailsAreAvailableWithoutRealNetwork()
    {
        await using var demo = await ClientSession.CreateDemoAsync(automaticSync: false);
        Assert.NotEmpty((await demo.ExtendedDetailsAsync(DemoCatalog.Movies[0].Id)).Details!.Cast);
    }
}
