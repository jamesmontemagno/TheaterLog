using System.Net;
using System.Text.Json;

namespace TheaterLog.Client.Tests;

public sealed class ApiTests
{
    [Theory]
    [InlineData("http://example.com/api/v1")]
    [InlineData("https://localhost.invalid/api/v1")]
    [InlineData("https://example.com/api")]
    [InlineData("https://example.com/api/v1?token=x")]
    [InlineData("https://example.com/api/v1#fragment")]
    public void RejectsUnsafeOrIncompleteEndpoints(string endpoint)
    {
        Assert.Throws<ArgumentException>(() => new ApiClient(new HttpClient(), endpoint));
    }

    [Fact]
    public void RejectsEndpointsWithUserInfo()
    {
        var endpoint = new UriBuilder("https", "example.com") { Path = "/api/v1", UserName = "user", Password = "secret" }.Uri;
        Assert.Throws<ArgumentException>(() => new ApiClient(new HttpClient(), endpoint.AbsoluteUri));
    }

    [Fact]
    public async Task SearchUsesApiPrefixEscapesQueryAndAuthenticates()
    {
        await using var harness = await Harness.CreateAsync();
        harness.Server.Intercept = request => TestData.Json(new MoviePage([], 1, false), ClientJson.Default.MoviePage);

        var page = await harness.Session.SearchAsync(" A&B / C ");

        var request = Assert.Single(harness.Server.Log);
        Assert.Equal("movies/search", request.Path);
        Assert.Contains("q=A%26B%20%2F%20C", request.Query);
        Assert.Equal("Bearer " + TestData.User.Credential, request.Authorization);
        Assert.Empty(page.Items);
    }

    [Fact]
    public async Task RecoveryUsesTheBackendContractWithoutBearerAndCommitsAllSecrets()
    {
        await using var harness = await Harness.CreateAsync(signedIn: false);

        await harness.Session.AuthenticateAsync(" " + TestData.User.RecoveryCode + " ");

        var request = Assert.Single(harness.Server.Log);
        Assert.Equal("identity/recover", request.Path);
        Assert.Null(request.Authorization);
        Assert.Equal($$"""{"recoveryCode":"{{TestData.User.RecoveryCode}}"}""", request.Body);
        Assert.Equal(TestData.User, harness.Vault.Identity);
        Assert.Equal(AccountStatus.Active, harness.State.Status);
    }

    [Fact]
    public async Task RejectedRecoveryCodeExplainsTheCodeAndAdoptsNothing()
    {
        await using var harness = await Harness.CreateAsync(signedIn: false);
        harness.Server.Intercept = _ => TestData.Error(HttpStatusCode.Unauthorized, "unauthorized");

        var error = await Assert.ThrowsAsync<ArgumentException>(() => harness.Session.AuthenticateAsync("wrong-code"));

        Assert.Contains("recovery code wasn't recognized", ClientSession.Describe(error));
        Assert.Null(harness.Vault.Identity);
        Assert.NotEqual(AccountStatus.Active, harness.State.Status);
    }

    [Fact]
    public async Task NonJsonHttpErrorStillReportsStatus()
    {
        await using var harness = await Harness.CreateAsync();
        harness.Server.Intercept = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent("<html>unavailable</html>")
        };

        var error = await Assert.ThrowsAsync<ApiException>(() => harness.Session.SearchAsync("film"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.Status);
        Assert.Contains("503", error.Message);
    }

    [Fact]
    public void WireRejectsMissingSecretsAndSerializesNullSharingFields()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"identityId":"a"}""", ClientJson.Default.IdentityResult));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"identityId":"a","credential":null,"recoveryCode":"r"}""", ClientJson.Default.IdentityResult));
        var viewing = new Viewing("id", TestData.Film.Id, TestData.Start, null, null, null, null, null, null, "", TestData.Start, false);
        var json = JsonSerializer.Serialize(LocalStore.WriteFor(viewing, Guid.NewGuid().ToString()), ClientJson.Default.PutViewing);
        Assert.Contains("\"groupId\":null", json);
        Assert.Contains("\"membershipId\":null", json);
        Assert.Contains("\"expectedVersion\":null", json);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/../secret")]
    [InlineData("/poster.jpg?x=1")]
    [InlineData("/poster.jpg#fragment")]
    [InlineData("/folder\\poster.jpg")]
    [InlineData("https://another.example/image.jpg")]
    public void UnsafeArtworkDoesNotBecomeRemoteUrl(string? path)
    {
        Assert.Null((TestData.Film with { PosterPath = path }).PosterUrl());
        Assert.Null((TestData.Film with { BackdropPath = path }).BackdropUrl());
    }

    [Fact]
    public void ArtworkUsesTmdbPosterAndBackdropSizes()
    {
        var movie = TestData.Film with { PosterPath = "/poster.jpg", BackdropPath = "/backdrop.jpg" };
        Assert.Equal("https://image.tmdb.org/t/p/w500/poster.jpg", movie.PosterUrl());
        Assert.Equal("https://image.tmdb.org/t/p/w1280/backdrop.jpg", movie.BackdropUrl());
    }

    [Fact]
    public void FictionalDemoArtworkUsesTheWebsiteAssets()
    {
        var movie = TestData.Film with { PosterPath = "/fictional/tideglass.webp", BackdropPath = "/fictional/tideglass.webp" };
        Assert.Equal("https://theaterlog.app/images/fictional/tideglass.webp", movie.PosterUrl());
        Assert.Equal("https://theaterlog.app/images/fictional/tideglass.webp", movie.BackdropUrl());
    }

    [Fact]
    public void RequestBudgetHonoursLimitReserveAndBlocks()
    {
        var clock = new ManualClock(TestData.Start);
        var budget = new RequestBudget(3, TimeSpan.FromMinutes(1), clock);

        Assert.True(budget.TryAcquire(1, out _));
        Assert.True(budget.TryAcquire(1, out _));
        Assert.False(budget.TryAcquire(1, out var reserved));
        Assert.Equal(TimeSpan.FromMinutes(1), reserved);
        Assert.True(budget.TryAcquire(0, out _));
        Assert.False(budget.TryAcquire(0, out _));
        Assert.Equal(0, budget.Available);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(3, budget.Available);

        budget.BlockFor(TimeSpan.FromSeconds(10));
        Assert.False(budget.TryAcquire(0, out var blocked));
        Assert.Equal(TimeSpan.FromSeconds(10), blocked);
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(budget.TryAcquire(0, out _));
    }

    [Fact]
    public async Task WishlistReadsAndWritesShareTheMovieRequestBudget()
    {
        var clock = new ManualClock(TestData.Start);
        var server = new FakeServer(clock) { Group = TestData.Circle };
        var api = new ApiClient(new HttpClient(server), TestData.Endpoint, clock, movieBucketLimit: 2)
            { Credential = TestData.User.Credential };
        await api.GetAsync("groups/group-a/wishlist?membershipId=membership-a", ClientJson.Default.WishlistPage);
        await api.GetAsync("groups/group-a/wishlist/123?membershipId=membership-a", ClientJson.Default.WishlistState);
        var error = await Assert.ThrowsAsync<ApiException>(() => api.PutAsync("groups/group-a/wishlist/123",
            new PutWishlist("membership-a", true, null, Guid.NewGuid().ToString()),
            ClientJson.Default.PutWishlist, ClientJson.Default.WishlistState));
        Assert.Equal(HttpStatusCode.TooManyRequests, error.Status);
        Assert.Empty(server.Requests(HttpMethod.Put, "groups/"));
        clock.Advance(TimeSpan.FromMinutes(1));
        await api.PutAsync("groups/group-a/wishlist/123", new PutWishlist("membership-a", true, null, Guid.NewGuid().ToString()),
            ClientJson.Default.PutWishlist, ClientJson.Default.WishlistState);
        Assert.Equal(1, api.MovieBudget.Available);
    }

    [Fact]
    public async Task CircleMatchesShareTheMovieBudgetAndHonorRetryAfter()
    {
        var clock = new ManualClock(TestData.Start);
        var server = new FakeServer(clock) { Group = TestData.Circle };
        var throttled = false;
        server.Intercept = r => r.Path == "groups/group-a/matches" && throttled
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.FromSeconds(30)) } }
            : r.Path == "groups/group-a/matches"
                ? TestData.Json(new Page<CircleMatch>([], null), ClientJson.Default.CircleMatchPage) : null;
        var api = new ApiClient(new HttpClient(server), TestData.Endpoint, clock, movieBucketLimit: 3)
            { Credential = TestData.User.Credential };
        const string path = "groups/group-a/matches?membershipId=membership-a&limit=30";

        await api.GetAsync(path, ClientJson.Default.CircleMatchPage);
        Assert.Equal(2, api.MovieBudget.Available);
        throttled = true;
        await Assert.ThrowsAsync<ApiException>(() => api.GetAsync(path, ClientJson.Default.CircleMatchPage));
        // The server's Retry-After blocks the shared bucket locally, so no request is sent while it lasts.
        throttled = false;
        var blocked = await Assert.ThrowsAsync<ApiException>(() => api.GetAsync("movies/123", ClientJson.Default.Movie));
        Assert.Equal("rate_limited", blocked.Code);
        Assert.Empty(server.Requests(HttpMethod.Get, "movies/"));
        clock.Advance(TimeSpan.FromSeconds(30));
        await api.GetAsync(path, ClientJson.Default.CircleMatchPage);
        Assert.Equal(3, server.Requests(HttpMethod.Get, "groups/group-a/matches").Count());
    }

    [Fact]
    public async Task MovieBucketIsPacedLocallyButOtherRoutesAreNot()
    {
        var clock = new ManualClock(TestData.Start);
        var server = new FakeServer(clock);
        var api = new ApiClient(new HttpClient(server), TestData.Endpoint, clock, movieBucketLimit: 1) { Credential = TestData.User.Credential };

        await api.GetAsync("movies/123", ClientJson.Default.Movie);
        var error = await Assert.ThrowsAsync<ApiException>(() => api.GetAsync("movies/123", ClientJson.Default.Movie));
        await api.GetAsync("me", ClientJson.Default.Me);

        Assert.Equal(HttpStatusCode.TooManyRequests, error.Status);
        Assert.Equal("rate_limited", error.Code);
        Assert.Single(server.Requests(HttpMethod.Get, "movies/"));
    }

    [Fact]
    public void DescribeExplainsFailuresWithoutLeakingDetails()
    {
        Assert.Contains("recovery code", ClientSession.Describe(new ApiException(HttpStatusCode.Unauthorized, "unauthorized", "x")));
        Assert.Contains("offline", ClientSession.Describe(new HttpRequestException("socket 10.0.0.1")));
        Assert.Equal("Disk full.", ClientSession.Describe(new StorageException("Disk full.")));
        Assert.DoesNotContain("NullReference", ClientSession.Describe(new NullReferenceException("boom")));
    }
}
