using System.Net;
using System.Text.Json;
using TheaterLog;
using Xunit;

namespace TheaterLog.Tests;

public sealed class ExtendedMovieTests
{
    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"id\":99}")]
    [InlineData("invalid JSON")]
    public async Task InvalidUpstreamResponsesAreNotCachedAsEmptySuccesses(string payload)
    {
        await WithMovies(payload, async (movies, store, _, handler, _) =>
        {
            Assert.Equal(503, (await Assert.ThrowsAsync<ApiException>(() => movies.Details(42))).Status);
            Assert.Null(await store.Get("movies", "details_v1_42"));
            Assert.Null(await store.Get("movies", "details_lock_42"));
            Assert.Equal(1, handler.Calls);
        });
    }

    [Fact]
    public async Task MapsBoundsAndCachesCompactDetailsAcrossInstances()
    {
        var cast = Enumerable.Range(0, 100).Select(i => new
        {
            name = new string('\u754c', 2000), character = new string('\u754c', 2000),
            profile_path = "/portrait.jpg", order = i
        });
        var payload = JsonSerializer.Serialize(new
        {
            tagline = new string('\u754c', 2000), original_title = "Original", original_language = "fr",
            credits = new { cast, crew = new[] { new { job = "Director", name = "Director" }, new { job = "Writer", name = "Writer" } } },
            release_dates = new { results = new[] { new { iso_3166_1 = "US", release_dates = new[] { new { certification = "PG-13", type = 3 } } } } },
            videos = new { results = new[] {
                new { site = "YouTube", type = "Trailer", key = "invalid/path", official = true },
                new { site = "YouTube", type = "Trailer", key = "abcdefghijk", official = true } } }
        });
        await WithMovies(payload, async (movies, store, clock, handler, http) =>
        {
            var first = await movies.Details(42);
            Assert.Equal(1, first.SchemaVersion);
            Assert.Equal("PG-13", first.UsCertification);
            Assert.Equal(["Director"], first.Directors);
            Assert.Equal("abcdefghijk", first.YoutubeTrailerKey);
            Assert.Equal(10, first.Cast.Count);
            Assert.Equal(80, first.Cast[0].Name.Length);
            Assert.Equal(240, first.Tagline!.Length);
            var row = await store.Get("movies", "details_v1_42");
            Assert.True(row!.Value.Length < 30000);
            Assert.DoesNotContain("credits", row.Value);
            Assert.Null(await store.Get("movies", "movie_42"));
            clock.Now += TimeSpan.FromDays(6);
            var other = new TmdbMovies(http, store, new Throttle(store, clock), clock);
            Assert.Equal(first.FetchedAt, (await other.Details(42)).FetchedAt);
            Assert.Equal(1, handler.Calls);
            clock.Now += TimeSpan.FromDays(1);
            Assert.NotEqual(first.FetchedAt, (await movies.Details(42)).FetchedAt);
            Assert.Equal(2, handler.Calls);
        });
    }

    [Fact]
    public async Task ConcurrentInstancesShareLeaseAndUnavailableIsNegativelyCached()
    {
        await WithMovies("{}", async (movies, store, clock, handler, http) =>
        {
            handler.Delay = true;
            var first = movies.Details(42);
            await handler.Entered.Task;
            var second = new TmdbMovies(http, store, new Throttle(store, clock), clock).Details(42);
            handler.Release.SetResult();
            await Task.WhenAll(first, second);
            Assert.Equal(1, handler.Calls);
            Assert.Empty((await first).Cast);
            handler.Status = HttpStatusCode.NotFound;
            await Assert.ThrowsAsync<ApiException>(() => movies.Details(43));
            await Assert.ThrowsAsync<ApiException>(() => movies.Details(43));
            Assert.Equal(2, handler.Calls);
            clock.Now += TimeSpan.FromDays(1);
            await Assert.ThrowsAsync<ApiException>(() => movies.Details(43));
            Assert.Equal(3, handler.Calls);
        });
    }

    [Fact]
    public async Task ExpiredLeaseRecoversAndSweepDuringHttpDoesNotRepeatUpstream()
    {
        await WithMovies("{}", async (movies, store, clock, handler, _) =>
        {
            await store.Commit("movies", [
                Write.Put("details_v1_42", new CacheValue("null", clock.Now.AddSeconds(-1))),
                Write.Put("details_lock_42", new CacheValue("abandoned", clock.Now.AddSeconds(-1)))
            ]);
            handler.Delay = true;
            var pending = movies.Details(42);
            await handler.Entered.Task;
            await new MovieCacheMaintenance(store, clock).Cleanup();
            Assert.Null(await store.Get("movies", "details_v1_42"));
            handler.Release.SetResult();
            Assert.Equal(42, (await pending).MovieId);
            Assert.NotNull(await store.Get("movies", "details_v1_42"));
            Assert.Null(await store.Get("movies", "details_lock_42"));
            Assert.Equal(1, handler.Calls);
        });
    }

    [AzuriteFact]
    public async Task RealTableLeaseFillCommitsCacheAndReleasesLeaseAtomically()
    {
        var connection = Environment.GetEnvironmentVariable("AZURITE_CONNECTION_STRING") ?? "UseDevelopmentStorage=true";
        var table = new Azure.Data.Tables.TableClient(connection, "TheaterLogDetails" + Guid.NewGuid().ToString("N"));
        await table.CreateIfNotExistsAsync();
        var previous = Environment.GetEnvironmentVariable("TMDB_API_TOKEN");
        Environment.SetEnvironmentVariable("TMDB_API_TOKEN", "test-token");
        try
        {
            var store = new TableStore(table);
            var clock = new FakeClock();
            var handler = new Handler("{}") { Delay = true };
            using var http = new HttpClient(handler);
            var first = new TmdbMovies(http, store, new Throttle(store, clock), clock).Details(42);
            await handler.Entered.Task;
            var second = new TmdbMovies(http, store, new Throttle(store, clock), clock).Details(42);
            handler.Release.SetResult();
            await Task.WhenAll(first, second);
            Assert.Equal(1, handler.Calls);
            Assert.NotNull(await store.Get("movies", "details_v1_42"));
            Assert.Null(await store.Get("movies", "details_lock_42"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TMDB_API_TOKEN", previous);
            await table.DeleteAsync();
        }
    }

    [Fact]
    public async Task FailuresReleaseLeaseAndGlobalThrottlePreventsUpstreamCall()
    {
        await WithMovies("{}", async (movies, store, clock, handler, _) =>
        {
            Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() => movies.Details(0))).Status);
            handler.Status = HttpStatusCode.ServiceUnavailable;
            Assert.Equal(503, (await Assert.ThrowsAsync<ApiException>(() => movies.Details(42))).Status);
            Assert.Null(await store.Get("movies", "details_lock_42"));
            Assert.Null(await store.Get("movies", "details_v1_42"));
            handler.Status = HttpStatusCode.OK;
            await movies.Details(42);
            var throttle = new Throttle(store, clock);
            for (var i = 2; i < 100; i++) await throttle.Check("tmdbUpstream", "global", 100);
            Assert.Equal(429, (await Assert.ThrowsAsync<ApiException>(() => movies.Details(43))).Status);
            Assert.Equal(2, handler.Calls);
        });
    }

    private static async Task WithMovies(string payload,
        Func<TmdbMovies, MemoryStore, FakeClock, Handler, HttpClient, Task> test)
    {
        var previous = Environment.GetEnvironmentVariable("TMDB_API_TOKEN");
        Environment.SetEnvironmentVariable("TMDB_API_TOKEN", "test-token");
        try
        {
            var store = new MemoryStore();
            var clock = new FakeClock();
            var handler = new Handler(payload);
            using var http = new HttpClient(handler) { MaxResponseContentBufferSize = 10_000_000 };
            await test(new TmdbMovies(http, store, new Throttle(store, clock), clock), store, clock, handler, http);
        }
        finally { Environment.SetEnvironmentVariable("TMDB_API_TOKEN", previous); }
    }

    private sealed class Handler(string payload) : HttpMessageHandler
    {
        public int Calls;
        public bool Delay;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("?language=en-US&append_to_response=credits,release_dates,videos", request.RequestUri!.Query);
            Interlocked.Increment(ref Calls);
            Entered.TrySetResult();
            if (Delay) await Release.Task.WaitAsync(cancellationToken);
            return new(Status) { Content = new StringContent(payload) };
        }
    }
}
