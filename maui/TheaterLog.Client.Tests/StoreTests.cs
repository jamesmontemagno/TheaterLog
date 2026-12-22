using System.Net;
using System.Net.Http.Headers;
using SQLite;

namespace TheaterLog.Client.Tests;

public sealed class StoreTests
{
    [Fact]
    public async Task NewDatabaseRecordsTheSchemaVersion()
    {
        await using var harness = await Harness.CreateAsync();

        Assert.Equal(LocalStore.CurrentSchemaVersion, harness.Session.Store.SchemaVersion);
    }

    [Fact]
    public async Task DatabaseFromANewerAppIsRejectedWithoutChanges()
    {
        var path = Path.Combine(Directory.GetCurrentDirectory(), "theaterlog-newer-" + Guid.NewGuid().ToString("N") + ".db3");
        try
        {
            using (var db = new SQLiteConnection(path))
            {
                db.CreateTable<MetaRow>();
                db.Insert(new MetaRow { Key = "schema", Value = "99" });
            }
            await using var store = new LocalStore(path);

            var error = await Assert.ThrowsAsync<StorageException>(() => store.LoadAccountAsync());

            Assert.Contains("newer TheaterLog", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task VersionOneDatabaseGainsFavoritesTableWithoutLosingExistingRows()
    {
        var path = Path.Combine(Path.GetTempPath(), "theaterlog-v1-" + Guid.NewGuid().ToString("N") + ".db3");
        try
        {
            using (var db = new SQLiteConnection(path))
            {
                db.CreateTable<MetaRow>();
                db.Insert(new MetaRow { Key = "schema", Value = "1" });
                db.CreateTable<WishlistRow>();
                db.Insert(new WishlistRow { Key = "viewer/42", IdentityId = "viewer", MovieId = 42, AddedAt = 1 });
            }
            await using var store = new LocalStore(path);

            await store.SetFavoriteAsync("viewer", 42, true);

            var snapshot = await store.SnapshotAsync("viewer", "");
            Assert.Equal([42], snapshot.Wishlist);
            Assert.Equal([42], snapshot.Favorites);
            Assert.Equal(LocalStore.CurrentSchemaVersion, store.SchemaVersion);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Hulu")]
    public async Task EditorDraftSurvivesRestartAndIsScopedToIdentity(string? streamingService)
    {
        await using var harness = await Harness.CreateAsync();
        var draft = new EditorDraft(null, TestData.Film.Id, TestData.Start, 7, "fine", "Half written",
            streamingService is not null, "Moonbeam", true, TestData.Start, StreamingService: streamingService);
        await harness.Session.SaveEditorDraftAsync("new:123", draft);

        await harness.RestartAsync();

        Assert.Equal(draft, await harness.Session.EditorDraftAsync("new:123"));
        await harness.Session.DeleteEditorDraftAsync("new:123");
        Assert.Null(await harness.Session.EditorDraftAsync("new:123"));
    }

    [Fact]
    public async Task WishlistAndSearchResultsArePersistedAndSearchableOffline()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Session.SearchAsync("second");
        await harness.Session.ToggleWishlistAsync(TestData.SecondFilm);

        await harness.RestartAsync();
        harness.Server.Offline = true;

        Assert.Equal([TestData.SecondFilm.Id], harness.State.Wishlist);
        Assert.Equal([TestData.SecondFilm.Id], harness.State.RecentResults);
        var match = Assert.Single(await harness.Session.CachedSearchAsync("SECOND"));
        Assert.Equal(TestData.SecondFilm.Title, match.Title);
        await harness.Session.ToggleWishlistAsync(TestData.SecondFilm);
        Assert.Empty(harness.State.Wishlist);
    }

    [Fact]
    public async Task SavingViewingRemovesMovieFromWishlist()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Session.ToggleWishlistAsync(TestData.Film);
        await harness.Session.ToggleWishlistAsync(TestData.SecondFilm);

        await harness.Session.SaveViewingAsync(TestData.Visit());

        Assert.Equal([TestData.SecondFilm.Id], harness.State.Wishlist);
    }

    [Fact]
    public async Task FavoritesPersistIndependentlyFromWishlistAndViewings()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Session.ToggleWishlistAsync(TestData.Film);
        await harness.Session.ToggleFavoriteAsync(TestData.Film);
        await harness.Session.ToggleFavoriteAsync(TestData.SecondFilm);

        await harness.Session.SaveViewingAsync(TestData.Visit());
        await harness.RestartAsync();
        harness.Server.Offline = true;

        Assert.Empty(harness.State.Wishlist);
        Assert.Equal([TestData.Film.Id, TestData.SecondFilm.Id], harness.State.Favorites);
        await harness.Session.ToggleFavoriteAsync(TestData.Film);
        Assert.Equal([TestData.SecondFilm.Id], harness.State.Favorites);
    }

    [Fact]
    public async Task FavoritingUnloggedMovieKeepsMetadataForFavoritesListAcrossRestart()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Session.ToggleFavoriteAsync(TestData.SecondFilm);
        await harness.Session.ToggleFavoriteAsync(TestData.Film);

        await harness.RestartAsync();
        harness.Server.Offline = true;

        Assert.Empty(harness.State.Diary);
        Assert.Equal(new[] { TestData.Film, TestData.SecondFilm }.OrderBy(m => m.Title, StringComparer.CurrentCultureIgnoreCase),
            FavoritesPresentation.Movies(harness.State));

        await harness.Session.ToggleFavoriteAsync(TestData.SecondFilm);
        Assert.Equal([TestData.Film], FavoritesPresentation.Movies(harness.State));
    }

    [Fact]
    public async Task FavoritesAreScopedToTheirIdentity()
    {
        await using var store = new LocalStore(":memory:");
        await store.SetFavoriteAsync("first", TestData.Film.Id, true);
        await store.SetFavoriteAsync("second", TestData.SecondFilm.Id, true);

        Assert.Equal([TestData.Film.Id], (await store.SnapshotAsync("first", "")).Favorites);
        Assert.Equal([TestData.SecondFilm.Id], (await store.SnapshotAsync("second", "")).Favorites);
    }

    [Fact]
    public async Task HydrationLeavesBudgetHeadroomForInteractiveRequests()
    {
        await using var harness = await Harness.CreateAsync(movieBudget: 60);
        for (var i = 0; i < 60; i++)
        {
            var movie = new Movie(1000 + i, $"Film {i}", "", "2020-01-01", null, null);
            harness.Server.Movies[movie.Id] = movie;
            harness.Server.RemoteSave(new Viewing($"remote-{i}", movie.Id, TestData.Start.AddDays(-i), null, null, null, null,
                null, null, "", TestData.Start, false));
        }
        await harness.Session.SyncAsync();

        await harness.Session.HydrateAsync();

        Assert.Equal(50, harness.Server.Requests(HttpMethod.Get, "movies/").Count());
        Assert.Equal(50, harness.State.Movies.Count);
        var remaining = (await harness.Session.Store.MoviesNeedingMetadataAsync(TestData.User.IdentityId)).First();
        var interactive = await harness.Session.MovieAsync(remaining);
        Assert.NotNull(interactive);
        Assert.True(interactive.HasDetails());
    }

    [Fact]
    public async Task UnavailableMovieIsRememberedAndRetriedOnlyAfterExpiry()
    {
        await using var harness = await Harness.CreateAsync();
        harness.Server.RemoteSave(new Viewing("remote-missing", 999, TestData.Start, null, null, null, null, null, null, "",
            TestData.Start, false));
        await harness.Session.SyncAsync();

        await harness.Session.HydrateAsync();
        await harness.Session.HydrateAsync();
        Assert.Null(await harness.Session.MovieAsync(999));
        Assert.Single(harness.Server.Requests(HttpMethod.Get, "movies/999"));
        Assert.Equal("Movie unavailable", harness.State.MovieOrPlaceholder(999).Title);

        harness.Clock.Advance(TimeSpan.FromHours(25));
        await harness.Session.HydrateAsync();

        Assert.Equal(2, harness.Server.Requests(HttpMethod.Get, "movies/999").Count());
    }

    [Fact]
    public async Task ServerRateLimitPausesMovieRequestsLocally()
    {
        await using var harness = await Harness.CreateAsync();
        harness.Server.Intercept = request =>
        {
            if (!request.Path.StartsWith("movies/", StringComparison.Ordinal)) return null;
            var response = TestData.Error(HttpStatusCode.TooManyRequests, "rate_limited", "Slow down.");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
            return response;
        };

        await Assert.ThrowsAsync<ApiException>(() => harness.Session.MovieAsync(TestData.Film.Id));
        harness.Server.Intercept = null;
        await Assert.ThrowsAsync<ApiException>(() => harness.Session.MovieAsync(TestData.Film.Id));
        Assert.Single(harness.Server.Requests(HttpMethod.Get, "movies/"));

        harness.Clock.Advance(TimeSpan.FromSeconds(61));
        var movie = await harness.Session.MovieAsync(TestData.Film.Id);

        Assert.True(movie!.HasDetails());
        Assert.Equal(2, harness.Server.Requests(HttpMethod.Get, "movies/").Count());
    }

    [Fact]
    public async Task CachedMovieIsUsedWhenOfflineAndRefreshedWhenStale()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Session.MovieAsync(TestData.Film.Id);
        await harness.Session.MovieAsync(TestData.Film.Id);
        Assert.Single(harness.Server.Requests(HttpMethod.Get, "movies/"));

        harness.Clock.Advance(TimeSpan.FromDays(2));
        harness.Server.Offline = true;
        var offline = await harness.Session.MovieAsync(TestData.Film.Id);

        Assert.Equal(TestData.Film.Title, offline!.Title);
        Assert.Equal(2, harness.Server.Requests(HttpMethod.Get, "movies/").Count());
    }

    [Fact]
    public async Task FeedPageWithDuplicateItemsIsStoredOnce()
    {
        await using var harness = await Harness.CreateAsync();
        harness.Server.Group = TestData.Circle;
        var item = new FeedItem("feed-1", "friend", "Sam", TestData.Film, TestData.Start, 8, "liked", null, null, TestData.Start);
        harness.Server.Feed.AddRange([item, item]);

        await harness.Session.SyncAsync();

        Assert.Single(harness.State.Feed);
        Assert.Null(harness.State.Sync.FeedError);
    }

    [Fact]
    public async Task PlaceholderMovieIsNotCachedSoHydrationStillFetchesIt()
    {
        await using var harness = await Harness.CreateAsync();

        await harness.Session.SaveViewingAsync(TestData.Visit(MoviePresentation.Placeholder(TestData.SecondFilm.Id)));

        Assert.Contains(TestData.SecondFilm.Id, await harness.Session.Store.MoviesNeedingMetadataAsync(TestData.User.IdentityId));
        await harness.Session.HydrateAsync();
        Assert.Equal(TestData.SecondFilm.Title, harness.State.MovieOrPlaceholder(TestData.SecondFilm.Id).Title);
    }

    [Fact]
    public async Task CancellingHydrationIsReportedToTheCaller()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Session.SaveViewingAsync(TestData.Visit());
        harness.Clock.Advance(TimeSpan.FromDays(2));
        using var cancellation = new CancellationTokenSource();
        harness.Server.Intercept = request =>
        {
            if (request.Path.StartsWith("movies/", StringComparison.Ordinal)) cancellation.Cancel();
            return null;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness.Session.HydrateAsync(cancellation.Token));
    }
}
