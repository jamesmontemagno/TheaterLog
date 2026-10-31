using System.Net;
using TheaterLog;
using Xunit;

namespace TheaterLog.Tests;

public sealed class MovieResilienceTests
{
    [Fact]
    public async Task NewOrChangedMovieIdsAreValidatedButUnchangedEditsWorkOffline()
    {
        var movies = new SwitchableMovies { Error = 404 };
        var f = new Fixture(movies: movies);
        var user = await f.Directory.CreateIdentity();
        var id = Security.Id();
        Assert.Equal(404, (await Assert.ThrowsAsync<ApiException>(() => f.Diary.Put(user.IdentityId, id, f.Input()))).Status);
        Assert.Empty((await f.Diary.Diary(user.IdentityId, null, 10)).Items);
        movies.Error = null;
        var first = await f.Diary.Put(user.IdentityId, id, f.Input());
        movies.Error = 503;
        var edited = await f.Diary.Put(user.IdentityId, id, f.Input(version: first.Version));
        Assert.NotEqual(first.Version, edited.Version);
        await Assert.ThrowsAsync<ApiException>(() => f.Diary.Put(user.IdentityId, id, f.Input(version: edited.Version) with { MovieId = 43 }));
        Assert.Equal(42, (await f.Diary.Diary(user.IdentityId, null, 10)).Items.Single().MovieId);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task MissingMetadataNeverHidesGroupViewings(int error)
    {
        var movies = new SwitchableMovies();
        var f = new Fixture(movies: movies);
        var user = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(user.IdentityId, "Movies", "Owner");
        var viewing = await f.Diary.Put(user.IdentityId, Security.Id(), f.Input(group));
        movies.Error = error;
        var feed = await f.Groups.Feed(user.IdentityId, group.Id, null, 10);
        Assert.Equal(viewing.Id, feed.Items.Single().Id);
        Assert.Equal("Movie unavailable", feed.Items[0].Movie.Title);
        Assert.Equal(42, feed.Items[0].Movie.Id);
        var stats = await f.Groups.Stats(user.IdentityId, group.Id, 42);
        Assert.Equal(4, stats.AverageRating);
        Assert.Single(stats.Seen);
        Assert.Equal("Movie unavailable", stats.Reviews.Single().Movie.Title);
    }

    [Fact]
    public async Task CacheSweepIsBoundedAndResumesAtItsCheckpoint()
    {
        var f = new Fixture();
        for (var i = 0; i < 1001; i += 100)
        {
            var writes = Enumerable.Range(i, Math.Min(100, 1001 - i))
                .Select(n => Write.Put("movie_" + n.ToString("D4"), new CacheValue("{}", f.Clock.Now.AddMinutes(-1)))).ToArray();
            await f.Store.Commit("movies", writes);
        }
        await f.Store.Commit("movies", [Write.Put("valid", new CacheValue("{}", f.Clock.Now.AddHours(1)))]);
        var maintenance = new MovieCacheMaintenance(f.Store, f.Clock);
        await maintenance.Cleanup();
        Assert.Equal(2, (await f.Store.Query("movies", "", "~", 100)).Count);
        await maintenance.Cleanup();
        Assert.Equal("valid", (await f.Store.Query("movies", "", "~", 100)).Single().Key);
        await maintenance.Cleanup();
        Assert.Single(await f.Store.Query("movies", "", "~", 100));
    }

    [Fact]
    public async Task UpcomingUsesSharedCacheForOneDayAndValidatesPages()
    {
        var clock = new FakeClock();
        var store = new MemoryStore();
        var throttle = new Throttle(store, clock);
        var requests = 0;
        using var http = new HttpClient(new MovieHandler(() => requests++));
        var previousToken = Environment.GetEnvironmentVariable("TMDB_API_TOKEN");
        Environment.SetEnvironmentVariable("TMDB_API_TOKEN", "test-token");
        try
        {
            var movies = new TmdbMovies(http, store, throttle, clock);
            Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => movies.Upcoming(0))).Status);
            Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => movies.Upcoming(501))).Status);
            var first = await movies.Upcoming(1);
            Assert.Equal("Coming soon", Assert.Single(first.Items).Title);
            Assert.True(first.HasMore);
            Assert.Equal(1, requests);
            clock.Now = clock.Now.AddHours(23);
            var cached = await new TmdbMovies(http, store, throttle, clock).Upcoming(1);
            Assert.Equal(first.Items[0], cached.Items[0]);
            Assert.Equal(first.HasMore, cached.HasMore);
            Assert.Equal(1, requests);
            await movies.Upcoming(2);
            Assert.Equal(2, requests);
            clock.Now = clock.Now.AddHours(1);
            await movies.Upcoming(1);
            Assert.Equal(3, requests);
        }
        finally { Environment.SetEnvironmentVariable("TMDB_API_TOKEN", previousToken); }
    }

    [Fact]
    public async Task MovieDetailsIncludeRuntimeAndGenresAndUseSharedCache()
    {
        var clock = new FakeClock();
        var store = new MemoryStore();
        var throttle = new Throttle(store, clock);
        var requests = 0;
        using var http = new HttpClient(new DetailsHandler(() => requests++));
        var previousToken = Environment.GetEnvironmentVariable("TMDB_API_TOKEN");
        Environment.SetEnvironmentVariable("TMDB_API_TOKEN", "test-token");
        try
        {
            var movies = new TmdbMovies(http, store, throttle, clock);
            var movie = await movies.Get(329865);
            Assert.Equal(116, movie.Runtime);
            Assert.Equal(["Drama", "Science Fiction"], movie.Genres);
            Assert.Equal(1, requests);

            var cached = await new TmdbMovies(http, store, throttle, clock).Get(329865);
            Assert.Equal(movie.Id, cached.Id);
            Assert.Equal(movie.Runtime, cached.Runtime);
            Assert.Equal(movie.Genres, cached.Genres);
            Assert.Equal(1, requests);
        }
        finally { Environment.SetEnvironmentVariable("TMDB_API_TOKEN", previousToken); }
    }

    private sealed class MovieHandler(Action requested) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("api.themoviedb.org", request.RequestUri?.Host);
            Assert.StartsWith("/3/movie/upcoming?region=US&language=en-US&page=", request.RequestUri?.PathAndQuery);
            requested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"results":[{"id":42,"title":"Coming soon","overview":"In cinemas","release_date":"2026-02-01"}],"total_pages":2}
                    """)
            });
        }
    }

    private sealed class DetailsHandler(Action requested) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("api.themoviedb.org", request.RequestUri?.Host);
            Assert.Equal("/3/movie/329865", request.RequestUri?.AbsolutePath);
            requested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"id":329865,"title":"Arrival","overview":"A linguist searches for understanding.","release_date":"2016-11-10","runtime":116,"genres":[{"id":18,"name":"Drama"},{"id":878,"name":"Science Fiction"}]}
                    """)
            });
        }
    }

    private sealed class SwitchableMovies : IMovies
    {
        public Task<MovieDetails> Details(int id) => throw new NotSupportedException();
        public int? Error { get; set; }
        public Task<Movie> Get(int id) => Error is int status
            ? Task.FromException<Movie>(new ApiException(status, "movies_unavailable", "Unavailable"))
            : Task.FromResult(new Movie(id, "Test movie", "", null, null, null));
        public Task<MoviePage> Search(string query, int page) => Task.FromResult(new MoviePage([], page, false));
        public Task<MoviePage> Upcoming(int page) => Task.FromResult(new MoviePage([], page, false));
    }
}
