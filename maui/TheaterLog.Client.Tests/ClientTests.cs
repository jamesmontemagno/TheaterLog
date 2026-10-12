using System.Net;
using System.Text;
using System.Text.Json;
using TheaterLog.Client;
using Xunit;

namespace TheaterLog.Client.Tests;

public sealed class ClientTests
{
    private static readonly IdentityResult User = new("identity-a", "test-credential", "test-recovery");
    private static readonly Movie Film = new(123, "A movie", "Overview", "2026-10-01", "/poster.jpg", null);
    private static readonly Group Circle = new("group-a", "Friends", User.IdentityId, "test-invite", "membership-a", []);

    [Theory]
    [InlineData("http://example.com/api/v1")]
    [InlineData("https://localhost.invalid/api/v1")]
    [InlineData("https://user:password@example.com/api/v1")]
    [InlineData("https://example.com/api")]
    [InlineData("https://example.com/api/v1?token=x")]
    [InlineData("https://example.com/api/v1#fragment")]
    public void RejectsUnsafeOrIncompleteEndpoints(string endpoint)
    {
        Assert.Throws<ArgumentException>(() => new ApiClient(new HttpClient(), endpoint));
    }

    [Fact]
    public async Task SearchUsesApiPrefixEscapesQueryAndAuthenticates()
    {
        using var transport = new Transport(async request =>
        {
            Assert.Equal("/api/v1/movies/search", request.RequestUri!.AbsolutePath);
            Assert.Contains("q=A%26B%20%2F%20C", request.RequestUri.Query);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal(User.Credential, request.Headers.Authorization.Parameter);
            await Task.CompletedTask;
            return Reply("""{"items":[],"page":1,"hasMore":false}""");
        });
        var session = await OpenAsync(transport);
        var page = await session.SearchAsync(" A&B / C ");
        Assert.Empty(page.Items);
        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task RecoveryUsesTheActualBackendContractAndCommitsAllSecrets()
    {
        var vault = new Vault();
        var store = new Store();
        using var transport = new Transport(async request =>
        {
            Assert.Equal("/api/v1/identity/recover", request.RequestUri!.AbsolutePath);
            Assert.Null(request.Headers.Authorization);
            Assert.Equal("""{"recoveryCode":"old-code"}""", await request.Content!.ReadAsStringAsync());
            return Reply(JsonSerializer.Serialize(User, ClientJson.Default.IdentityResult));
        });
        var session = NewSession(transport, vault, store);
        await session.InitializeAsync();
        await session.AuthenticateAsync(" old-code ");
        Assert.Equal(User, vault.Identity);
        Assert.Equal(User.IdentityId, session.State.IdentityId);
    }

    [Fact]
    public async Task SmokeCreatesDiarySharesViewingAndRestoresItAfterRestart()
    {
        Viewing? saved = null;
        using var transport = new Transport(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/identity"))
                return Reply(JsonSerializer.Serialize(User, ClientJson.Default.IdentityResult));
            Assert.Equal(User.Credential, request.Headers.Authorization!.Parameter);
            if (path.EndsWith("/groups"))
            {
                var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(), ClientJson.Default.CreateGroupInput)!;
                Assert.Equal("Friends", input.Name);
                Assert.Equal("A friend", input.DisplayName);
                return Reply(JsonSerializer.Serialize(Circle, ClientJson.Default.Group));
            }
            if (request.Method == HttpMethod.Put)
            {
                var input = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(), ClientJson.Default.PutViewing)!;
                saved = new Viewing(path.Split('/').Last(), input.MovieId, input.SeenDate, input.RatingHalfStars,
                    input.Reaction, input.Review, input.Location, input.GroupId, input.MembershipId, "version",
                    DateTimeOffset.UtcNow, false);
                return Reply(JsonSerializer.Serialize(saved, ClientJson.Default.Viewing));
            }
            if (path.EndsWith("/me"))
                return Reply(JsonSerializer.Serialize(new Me(User.IdentityId, Circle), ClientJson.Default.Me));
            if (path.EndsWith("/diary"))
                return Reply(JsonSerializer.Serialize(new Page<Viewing>(saved is null ? [] : [saved], null), ClientJson.Default.DiaryPage));
            if (path.EndsWith("/feed"))
                return Reply(JsonSerializer.Serialize(new Page<FeedItem>(saved is null ? [] :
                    [new(saved.Id, User.IdentityId, "A friend", Film, saved.SeenDate, saved.RatingHalfStars,
                        saved.Reaction, saved.Review, saved.Location, saved.UpdatedAt)], null), ClientJson.Default.FeedPage));
            throw new InvalidOperationException($"Unexpected smoke request: {request.Method} {path}");
        });
        var vault = new Vault();
        var store = new Store();
        var session = NewSession(transport, vault, store);
        await session.InitializeAsync();
        await session.AuthenticateAsync();
        await session.CreateGroupAsync(" Friends ", " A friend ");
        await session.SaveViewingAsync(Film, DateTimeOffset.UtcNow, 8, "liked", "A review", "At home", true);
        var restarted = NewSession(transport, vault, store);
        await restarted.InitializeAsync();
        Assert.Equal(User, restarted.Identity);
        Assert.Single(restarted.State.Diary);
        Assert.Equal(Film, restarted.State.Movies[Film.Id]);
        await restarted.RefreshAsync();
        var viewing = Assert.Single(restarted.State.Diary);
        Assert.Equal(Circle.Id, viewing.GroupId);
        Assert.Equal(Circle.MembershipId, viewing.MembershipId);
        Assert.Equal(viewing.Id, Assert.Single(restarted.Feed).Id);
        Assert.Null(restarted.State.Pending);
    }

    [Fact]
    public async Task VaultFailureDoesNotAdoptIdentity()
    {
        using var transport = new Transport(_ => Task.FromResult(Reply(JsonSerializer.Serialize(User, ClientJson.Default.IdentityResult))));
        var session = NewSession(transport, new Vault { FailSave = true }, new Store());
        await session.InitializeAsync();
        await Assert.ThrowsAsync<IOException>(() => session.AuthenticateAsync());
        Assert.Null(session.Identity);
        Assert.Null(session.State.IdentityId);
    }

    [Fact]
    public async Task InitializeDropsPrivateDataFromAnotherIdentity()
    {
        var store = new Store();
        await store.SaveAsync(new ClientState
        {
            IdentityId = "different-person", Group = Circle,
            Movies = new() { [Film.Id] = Film },
            Pending = Pending()
        });
        using var transport = new Transport(_ => throw new InvalidOperationException("No network expected."));
        var session = await OpenAsync(transport, store);
        Assert.Empty(session.State.Movies);
        Assert.Null(session.State.Group);
        Assert.Null(session.State.Pending);
        Assert.Equal(User.IdentityId, session.State.IdentityId);
    }

    [Fact]
    public async Task LostWriteResponseCanBeReplayedAfterRestartWithoutDuplicatingVisit()
    {
        var bodies = new List<string>();
        var paths = new List<string>();
        var store = new Store();
        using var transport = new Transport(async request =>
        {
            paths.Add(request.RequestUri!.AbsolutePath);
            bodies.Add(await request.Content!.ReadAsStringAsync());
            if (bodies.Count == 1) throw new HttpRequestException("Connection lost after commit.");
            return ViewingReply(paths.Last().Split('/').Last());
        });
        var session = await OpenAsync(transport, store);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            session.SaveViewingAsync(Film, DateTimeOffset.UtcNow, 7, "liked", "A review", "At home", false));
        Assert.NotNull(session.State.Pending);
        var reopened = await OpenAsync(transport, store);
        await reopened.RetryPendingAsync();
        Assert.Equal(bodies[0], bodies[1]);
        Assert.Equal(paths[0], paths[1]);
        using var json = JsonDocument.Parse(bodies[0]);
        Assert.True(Guid.TryParse(json.RootElement.GetProperty("mutationId").GetString(), out _));
        Assert.Null(json.RootElement.GetProperty("groupId").GetString());
        Assert.Null(json.RootElement.GetProperty("membershipId").GetString());
        Assert.Null(reopened.State.Pending);
        Assert.Single(reopened.State.Diary);
        Assert.Equal(Film, reopened.State.Movies[Film.Id]);
    }

    [Fact]
    public async Task SharingIncludesGroupAndMembershipAndConflictsRetainExactPendingWrite()
    {
        using var transport = new Transport(async request =>
        {
            if (request.Method == HttpMethod.Put)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.Equal(Circle.Id, body.RootElement.GetProperty("groupId").GetString());
                Assert.Equal(Circle.MembershipId, body.RootElement.GetProperty("membershipId").GetString());
                return Reply("""{"code":"conflict","message":"Membership changed."}""", HttpStatusCode.Conflict);
            }
            throw new InvalidOperationException("Unexpected request.");
        });
        var session = await OpenAsync(transport);
        session.State.Group = Circle;
        var error = await Assert.ThrowsAsync<ApiException>(() =>
            session.SaveViewingAsync(Film, DateTimeOffset.UtcNow, null, null, null, null, true));
        Assert.Equal(HttpStatusCode.Conflict, error.Status);
        var pending = session.State.Pending;
        await Assert.ThrowsAsync<ApiException>(() => session.RetryPendingAsync());
        Assert.Equal(pending, session.State.Pending);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.SaveViewingAsync(Film, DateTimeOffset.UtcNow, null, null, null, null, false));
    }

    [Fact]
    public async Task PersistenceFailureNeverSendsAnUnrecordedMutation()
    {
        var sent = 0;
        using var transport = new Transport(_ =>
        {
            sent++;
            return Task.FromResult(ViewingReply("id"));
        });
        var store = new Store();
        var session = await OpenAsync(transport, store);
        store.FailSave = true;
        await Assert.ThrowsAsync<IOException>(() =>
            session.SaveViewingAsync(Film, DateTimeOffset.UtcNow, null, null, null, null, false));
        await Assert.ThrowsAsync<IOException>(() => session.RetryPendingAsync());
        Assert.Equal(0, sent);
    }

    [Fact]
    public async Task RefreshRemovesOldFeedBeforeNetworkFailure()
    {
        var fail = false;
        using var transport = new Transport(request =>
        {
            if (fail) throw new HttpRequestException("offline");
            return Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/me")
                ? Reply(JsonSerializer.Serialize(new Me(User.IdentityId, Circle), ClientJson.Default.Me))
                : request.RequestUri.AbsolutePath.EndsWith("/diary")
                    ? Reply("""{"items":[],"nextCursor":null}""")
                    : Reply(JsonSerializer.Serialize(new Page<FeedItem>(
                        [new("visit", User.IdentityId, "A friend", Film, DateTimeOffset.UtcNow, 8, null, null, null, DateTimeOffset.UtcNow)],
                        null), ClientJson.Default.FeedPage)));
        });
        var session = await OpenAsync(transport);
        await session.RefreshAsync();
        Assert.Single(session.Feed);
        fail = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => session.RefreshAsync());
        Assert.Empty(session.Feed);
    }

    [Fact]
    public async Task DiaryPaginationEscapesCursorAndDeduplicates()
    {
        var visit = ViewingValue("visit");
        using var transport = new Transport(request => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith("/me")
                ? Reply(JsonSerializer.Serialize(new Me(User.IdentityId, null), ClientJson.Default.Me))
                : request.RequestUri.Query.Contains("cursor=")
                    ? CursorReply(request, visit)
                    : Reply(JsonSerializer.Serialize(new Page<Viewing>([visit], "a+b/="), ClientJson.Default.DiaryPage))));
        var session = await OpenAsync(transport);
        await session.RefreshAsync();
        await session.LoadMoreDiaryAsync();
        Assert.Single(session.State.Diary);
        Assert.Null(session.DiaryCursor);
    }

    [Fact]
    public async Task NonJsonHttpErrorStillReportsStatus()
    {
        using var transport = new Transport(_ => Task.FromResult(Reply("<html>unavailable</html>", HttpStatusCode.ServiceUnavailable)));
        var session = await OpenAsync(transport);
        var error = await Assert.ThrowsAsync<ApiException>(() => session.SearchAsync("film"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.Status);
        Assert.Contains("503", error.Message);
    }

    [Fact]
    public void WireRejectsMissingRequiredSecretsAndSerializesNullSharingFields()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"identityId":"a"}""", ClientJson.Default.IdentityResult));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"identityId":"a","credential":null,"recoveryCode":"r"}""", ClientJson.Default.IdentityResult));
        var json = JsonSerializer.Serialize(Pending().Write, ClientJson.Default.PutViewing);
        Assert.Contains("\"groupId\":null", json);
        Assert.Contains("\"expectedVersion\":null", json);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/../secret")]
    [InlineData("/poster.jpg?x=1")]
    [InlineData("https://another.example/image.jpg")]
    public void UnsafeArtworkDoesNotBecomeRemoteUrl(string? path)
    {
        Assert.Null((Film with { PosterPath = path }).PosterUrl());
    }

    private static HttpResponseMessage CursorReply(HttpRequestMessage request, Viewing visit)
    {
        Assert.Contains("cursor=a%2Bb%2F%3D", request.RequestUri!.Query);
        return Reply(JsonSerializer.Serialize(new Page<Viewing>([visit], null), ClientJson.Default.DiaryPage));
    }

    private static PendingViewing Pending() => new(Guid.NewGuid().ToString(),
        new PutViewing(Film.Id, DateTimeOffset.UtcNow, null, null, null, null, null, null, null, Guid.NewGuid().ToString()), Film);
    private static Viewing ViewingValue(string id) =>
        new(id, Film.Id, DateTimeOffset.UtcNow, 7, "liked", "A review", "At home", null, null, "version", DateTimeOffset.UtcNow, false);
    private static HttpResponseMessage ViewingReply(string id) => Reply(JsonSerializer.Serialize(ViewingValue(id), ClientJson.Default.Viewing));
    private static HttpResponseMessage Reply(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    private static ClientSession NewSession(Transport transport, Vault vault, Store store) =>
        new(new ApiClient(new HttpClient(transport) { Timeout = TimeSpan.FromSeconds(5) }, "https://api.example.com/api/v1"), vault, store);
    private static async Task<ClientSession> OpenAsync(Transport transport, Store? store = null)
    {
        var session = NewSession(transport, new Vault { Identity = User }, store ?? new Store());
        await session.InitializeAsync();
        return session;
    }

    private sealed class Transport(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request);
    }

    private sealed class Vault : IIdentityVault
    {
        public IdentityResult? Identity { get; set; }
        public bool FailSave { get; init; }
        public Task<IdentityResult?> LoadAsync() => Task.FromResult(Identity);
        public Task SaveAsync(IdentityResult identity)
        {
            if (FailSave) throw new IOException("Vault failed.");
            Identity = identity;
            return Task.CompletedTask;
        }
    }

    private sealed class Store : IStateStore
    {
        private string? json;
        public bool FailSave { get; set; }
        public Task<ClientState?> LoadAsync() => Task.FromResult(json is null ? null : JsonSerializer.Deserialize(json, ClientJson.Default.ClientState));
        public Task SaveAsync(ClientState state)
        {
            if (FailSave) throw new IOException("Disk full.");
            json = JsonSerializer.Serialize(state, ClientJson.Default.ClientState);
            return Task.CompletedTask;
        }
    }
}
