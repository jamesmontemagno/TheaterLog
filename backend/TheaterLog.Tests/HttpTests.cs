using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using TheaterLog;
using Xunit;

namespace TheaterLog.Tests;

public sealed class HttpTests
{
    [Fact]
    public async Task MeReturnsAllMembershipsAndKeepsLegacyProjectionAndInvitePrivacy()
    {
        var f = new Fixture();
        var movies = new FakeMovies();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, movies, f.Throttle, new(f.Store, f.Directory, movies));
        var user = await f.Directory.CreateIdentity();
        var owner = await f.Directory.CreateIdentity();
        var first = await f.Directory.CreateGroup(user.IdentityId, "Friday", "Me");
        var second = await f.Directory.CreateGroup(owner.IdentityId, "Family", "Owner");
        var joined = await f.Directory.JoinGroup(user.IdentityId, second.JoinCode!, "Guest");
        var request = new Request("GET");
        request.Headers.Add("Authorization", "Bearer " + user.Credential);
        var response = await api.Run(request, "me");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(Read(response));
        var groups = json.RootElement.GetProperty("groups");
        Assert.Equal(2, groups.GetArrayLength());
        Assert.Equal(groups[0].GetRawText(), json.RootElement.GetProperty("group").GetRawText());
        Assert.Equal(first.JoinCode, groups[0].GetProperty("joinCode").GetString());
        Assert.Equal(joined.MembershipId, groups[1].GetProperty("membershipId").GetString());
        Assert.Equal(owner.IdentityId, groups[1].GetProperty("ownerId").GetString());
        Assert.Equal(JsonValueKind.Null, groups[1].GetProperty("joinCode").ValueKind);
        Assert.Equal(2, groups[1].GetProperty("members").GetArrayLength());
    }

    [Theory]
    [InlineData(false, HttpStatusCode.InternalServerError)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable)]
    public async Task ServerFailuresAreLoggedWithoutChangingSafeResponses(bool storageFailure, HttpStatusCode status)
    {
        var store = new MemoryStore();
        var f = new Fixture(store);
        var logger = new RecordingLogger();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, new FakeMovies(), f.Throttle,
            new(store, f.Directory, new FakeMovies()), logger: logger);
        var user = await f.Directory.CreateIdentity();
        Exception failure = storageFailure
            ? new Azure.RequestFailedException(503, "internal details")
            : new InvalidOperationException("internal details");
        store.BeforeCommit = (_, _) => throw failure;
        var request = new Request("POST", "{\"name\":\"Circle\",\"displayName\":\"Alice\"}");
        request.Headers.Add("Authorization", "Bearer " + user.Credential);

        var response = await api.Run(request, "groups");

        Assert.Equal(status, response.StatusCode);
        Assert.DoesNotContain("internal details", Read(response));
        var logged = Assert.Single(logger.Errors);
        Assert.Same(failure, logged);
        logger.Errors.Clear();
        await api.Run(new Request("GET"), "me");
        await api.Run(new Request("POST", "invalid json"), "identity");
        Assert.Empty(logger.Errors);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-number")]
    [InlineData("123")]
    public async Task SuccessfulMeDoesNotLogAnErrorForClientBuildHeader(string? build)
    {
        var f = new Fixture();
        var logger = new RecordingLogger();
        var movies = new FakeMovies();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, movies, f.Throttle,
            new(f.Store, f.Directory, movies), logger: logger);
        var user = await f.Directory.CreateIdentity();
        var request = new Request("GET");
        request.Headers.Add("Authorization", "Bearer " + user.Credential);
        if (build is not null) request.Headers.Add("X-Client-Build", build);

        var response = await api.Run(request, "me");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"group\":null", Read(response));
        Assert.Empty(logger.Errors);
    }

    [Theory]
    [InlineData("00000000000000000000000000000000-0000000000000000")]
    [InlineData("00000000000000000000000000000000-0000000000000000-1")]
    [InlineData("0123456789abcdef0123456789abcdef-0000000000000000-0")]
    [InlineData("not-a-trace")]
    [InlineData("zz")]
    [InlineData("0123456789abcdef0123456789abcdef-0123456789abcdef-1")]
    public async Task TraceHeadersNeverBreakRequestsWhenSentryIsEnabled(string traceHeader)
    {
        using var sentry = SentrySdk.Init(options =>
        {
            options.Dsn = "https://public@sentry.invalid/1";
            options.TracesSampleRate = 1.0;
            options.SetBeforeSend((_, _) => null);
            options.SetBeforeSendTransaction((_, _) => null);
        });
        var f = new Fixture();
        var movies = new FakeMovies();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, movies, f.Throttle, new(f.Store, f.Directory, movies));
        var user = await f.Directory.CreateIdentity();
        var request = new Request("GET");
        request.Headers.Add("Authorization", "Bearer " + user.Credential);
        request.Headers.Add("sentry-trace", traceHeader);
        request.Headers.Add("baggage", "sentry-trace_id=00000000000000000000000000000000,sentry-sample_rate=1");

        var response = await api.Run(request, "me");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task HttpContractIsCamelCaseAndRequiresAuthentication()
    {
        var f = new Fixture();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, new FakeMovies(), f.Throttle, new(f.Store, f.Directory, new FakeMovies()));
        var identity = await api.Run(new Request("POST", "{}"), "identity");
        Assert.Equal(HttpStatusCode.OK, identity.StatusCode);
        using var json = JsonDocument.Parse(Read(identity));
        Assert.True(json.RootElement.TryGetProperty("identityId", out _));
        Assert.True(json.RootElement.TryGetProperty("credential", out var credential));
        var request = new Request("GET");
        request.Headers.Add("Authorization", "Bearer " + credential.GetString());
        var me = await api.Run(request, "me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Contains("\"group\":null", Read(me));
        var denied = await api.Run(new Request("GET"), "me");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Contains("\"code\":\"unauthorized\"", Read(denied));
    }

    [Fact]
    public async Task TestTagIsPrivateAndStaysWithTheOriginalIdentityThroughRecoveryAndCircleChanges()
    {
        var f = new Fixture();
        var movies = new FakeMovies();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, movies, f.Throttle, new(f.Store, f.Directory, movies));
        foreach (var automated in new[] { false, true })
        {
            var response = await api.Run(new Request("POST", automated ? """{"automatedTest":true}""" : "{}"), "identity");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var payload = Read(response);
            Assert.DoesNotContain("automatedTest", payload);
            var identity = JsonSerializer.Deserialize<IdentityResult>(payload, Json.Options)!;
            var group = await f.Directory.CreateGroup(identity.IdentityId, "Friday", "Owner");
            var recovery = JsonSerializer.Serialize(new { identity.RecoveryCode, automatedTest = !automated }, Json.Options);
            var recovered = await api.Run(new Request("POST", recovery), "identity/recover");
            Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
            var result = JsonSerializer.Deserialize<IdentityResult>(Read(recovered), Json.Options)!;
            var state = await f.Directory.Authenticate("Bearer " + result.Credential);
            Assert.Equal(automated, state.AutomatedTest);
            Assert.Equal(group.Id, (await f.Directory.Me(state.Id)).Group!.Id);
        }
        var invalid = await api.Run(new Request("POST", """{"automatedTest":"true"}"""), "identity");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task InvalidInputsHaveSafeErrorsAndMissingFieldsAreRejected()
    {
        var f = new Fixture();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, new FakeMovies(), f.Throttle, new(f.Store, f.Directory, new FakeMovies()));
        var user = await f.Directory.CreateIdentity();
        foreach (var body in new[] { "{}", "null", "[]", "{\"movieId\":42,\"seenDate\":\"2026-01-01T00:00:00Z\",\"mutationId\":null}" })
        {
            var request = new Request("PUT", body);
            request.Headers.Add("Authorization", "Bearer " + user.Credential);
            var result = await api.Run(request, "viewings/" + Security.Id());
            Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
            Assert.DoesNotContain(user.Credential, Read(result));
        }
        var large = await api.Run(new Request("POST", "{\"x\":\"" + new string('x', 33000) + "\"}"), "identity");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
    }

    [Fact]
    public async Task UpcomingRequiresAuthenticationAndReturnsMoviePage()
    {
        var f = new Fixture();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, new FakeMovies(), f.Throttle, new(f.Store, f.Directory, new FakeMovies()));
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Run(new Request("GET"), "movies/upcoming")).StatusCode);
        var user = await f.Directory.CreateIdentity();
        var request = new Request("GET");
        request.Headers.Add("Authorization", "Bearer " + user.Credential);
        var response = await api.Run(request, "movies/upcoming");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"items\":[]", Read(response));
    }

    [Fact]
    public async Task Wishlist_contract_validates_requests_and_maps_storage_failures()
    {
        var store = new MemoryStore();
        var f = new Fixture(store);
        var service = new WishlistService(store, f.Directory, new FakeMovies());
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, new FakeMovies(), f.Throttle, wishlist: service);
        var user = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(user.IdentityId, "Circle", "Alice");
        var path = $"groups/{group.Id}/wishlist/42";
        var payload = new PutWishlist(group.MembershipId, true, null, Security.Id());
        var request = new Request("PUT", JsonSerializer.Serialize(payload, Json.Options));
        request.Headers.Add("Authorization", "Bearer " + user.Credential);
        var response = await api.Run(request, path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"shared\":true", Read(response));
        Assert.Contains("\"membershipId\":", Read(response));
        var read = new Request("GET", query: "?membershipId=" + group.MembershipId);
        read.Headers.Add("Authorization", "Bearer " + user.Credential);
        var page = await api.Run(read, $"groups/{group.Id}/wishlist");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("\"members\":[{\"identityId\":", Read(page));
        Assert.Contains("\"nextCursor\":null", Read(page));
        var state = await api.Run(read, $"groups/{group.Id}/wishlist/43");
        Assert.Contains("\"shared\":false,\"version\":null", Read(state));
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Run(new Request("PUT", "{}"), path)).StatusCode);
        var invalid = new Request("PUT", "{}");
        invalid.Headers.Add("Authorization", "Bearer " + user.Credential);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.Run(invalid, path)).StatusCode);
        var malformed = new Request("PUT", JsonSerializer.Serialize(payload, Json.Options));
        malformed.Headers.Add("Authorization", "Bearer " + user.Credential);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.Run(malformed, $"groups/{group.Id}/wishlist/0")).StatusCode);
        store.BeforeCommit = (partition, _) => partition == user.IdentityId
            ? throw new Azure.RequestFailedException(503, "internal storage details")
            : Task.CompletedTask;
        var failing = new Request("PUT", JsonSerializer.Serialize(payload with { MutationId = Security.Id() }, Json.Options));
        failing.Headers.Add("Authorization", "Bearer " + user.Credential);
        var failed = await api.Run(failing, $"groups/{group.Id}/wishlist/43");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Contains("storage_unavailable", Read(failed));
        Assert.DoesNotContain("internal storage details", Read(failed));
    }

    [Fact]
    public async Task CircleMatchesRouteUsesCamelCaseContract()
    {
        var f = new Fixture();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, new FakeMovies(), f.Throttle, new(f.Store, f.Directory, new FakeMovies()));
        var owner = await f.Directory.CreateIdentity();
        var friend = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Cinema", "Owner");
        var joined = await f.Directory.JoinGroup(friend.IdentityId, group.JoinCode!, "Friend");
        await f.Diary.Put(friend.IdentityId, Security.Id(), f.Input(joined, 9));
        var read = new Request("GET", query: "?membershipId=" + group.MembershipId);
        read.Headers.Add("Authorization", "Bearer " + owner.Credential);
        var response = await api.Run(read, $"groups/{group.Id}/matches");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains($"\"ratings\":[{{\"identityId\":\"{friend.IdentityId}\",\"displayName\":\"Friend\",\"ratingHalfStars\":9}}]", Read(response));
        Assert.Contains("\"latestAt\":", Read(response));
        Assert.Contains("\"nextCursor\":null", Read(response));
        var missing = new Request("GET");
        missing.Headers.Add("Authorization", "Bearer " + owner.Credential);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.Run(missing, $"groups/{group.Id}/matches")).StatusCode);
    }

    [Fact]
    public async Task CircleWrappedRouteUsesCamelCaseContract()
    {
        var f = new Fixture();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, new FakeMovies(), f.Throttle, new(f.Store, f.Directory, new FakeMovies()));
        var owner = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Cinema", "Owner");
        await f.Diary.Put(owner.IdentityId, Security.Id(), f.Input(group, 9));
        var read = new Request("GET", query: $"?membershipId={group.MembershipId}&year=2026&offsetMinutes=-300");
        read.Headers.Add("Authorization", "Bearer " + owner.Credential);

        var response = await api.Run(read, $"groups/{group.Id}/wrapped");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = Read(response);
        Assert.Contains("\"year\":2026,\"visits\":1,\"films\":1,\"months\":[1,0,0,0,0,0,0,0,0,0,0,0]", json);
        Assert.Contains($"\"members\":[{{\"identityId\":\"{owner.IdentityId}\",\"displayName\":\"Owner\",\"visits\":1", json);
        Assert.Contains("\"emojiReactions\":0,\"replies\":0,\"mostTalkedAbout\":null", json);
        Assert.Equal(2026, JsonSerializer.Deserialize<Wrapped>(json, Json.Options)!.Year);
        var missing = new Request("GET", query: "?membershipId=" + group.MembershipId);
        missing.Headers.Add("Authorization", "Bearer " + owner.Credential);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.Run(missing, $"groups/{group.Id}/wrapped")).StatusCode);
    }

    [Fact]
    public async Task ReactionRoutesUseCamelCaseContract()
    {
        var f = new Fixture();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, new FakeMovies(), f.Throttle, new(f.Store, f.Directory, new FakeMovies()));
        var owner = await f.Directory.CreateIdentity();
        var friend = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Cinema", "Owner");
        await f.Directory.JoinGroup(friend.IdentityId, group.JoinCode!, "Friend");
        var log = await f.Diary.Put(owner.IdentityId, Security.Id(), f.Input(group));
        var path = $"groups/{group.Id}/viewings/{owner.IdentityId}/{log.Id}/reaction";
        var put = new Request("PUT", "{\"kind\":\"popcorn\"}");
        put.Headers.Add("Authorization", "Bearer " + friend.Credential);
        var set = await api.Run(put, path);
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Contains($"{{\"reactions\":[{{\"identityId\":\"{friend.IdentityId}\",\"displayName\":\"Friend\",\"kind\":\"popcorn\"}}]}}", Read(set));
        var feed = new Request("GET");
        feed.Headers.Add("Authorization", "Bearer " + owner.Credential);
        Assert.Contains("\"reactions\":[{", Read(await api.Run(feed, $"groups/{group.Id}/feed")));
        var bad = new Request("PUT", "{\"kind\":\"skull\"}");
        bad.Headers.Add("Authorization", "Bearer " + friend.Credential);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.Run(bad, path)).StatusCode);
        var delete = new Request("DELETE");
        delete.Headers.Add("Authorization", "Bearer " + friend.Credential);
        var cleared = await api.Run(delete, path);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Equal("{\"reactions\":[]}", Read(cleared));
        Assert.Equal("groups.react", SafeTelemetryProcessor.Operation("PUT", path.Split('/')));
        Assert.Equal("groups.unreact", SafeTelemetryProcessor.Operation("DELETE", path.Split('/')));
    }

    [Fact]
    public async Task PushConfigurationAndRegistrationRequireAuthenticationAndDoNotEchoTokens()
    {
        var f = new Fixture();
        using var sender = new NotificationHubSender(new HttpClient(), f.Clock, false, null, null);
        var push = new PushService(f.Store, sender, f.Clock);
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, new FakeMovies(), f.Throttle,
            new(f.Store, f.Directory, new FakeMovies()), push: push);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Run(new Request("GET"), "notifications/configuration")).StatusCode);
        var user = await f.Directory.CreateIdentity();
        var config = new Request("GET");
        config.Headers.Add("Authorization", "Bearer " + user.Credential);
        Assert.Equal("{\"enabled\":false}", Read(await api.Run(config, "notifications/configuration")));
        var malformed = new Request("PUT", "{}");
        malformed.Headers.Add("Authorization", "Bearer " + user.Credential);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.Run(malformed, "notifications/device")).StatusCode);
        var token = new string('a', 64);
        var disable = new Request("PUT", JsonSerializer.Serialize(new PutPushDevice("apple", token, null, null, false, false), Json.Options));
        disable.Headers.Add("Authorization", "Bearer " + user.Credential);
        var response = await api.Run(disable, "notifications/device");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{\"enabled\":false}", Read(response));
        Assert.DoesNotContain(token, Read(response));
    }

    [Fact]
    public async Task CommentRoutesUseCamelCaseContract()
    {
        var f = new Fixture();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, new FakeMovies(), f.Throttle, new(f.Store, f.Directory, new FakeMovies()));
        var owner = await f.Directory.CreateIdentity();
        var friend = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Cinema", "Owner");
        await f.Directory.JoinGroup(friend.IdentityId, group.JoinCode!, "Friend");
        var log = await f.Diary.Put(owner.IdentityId, Security.Id(), f.Input(group));
        var commentId = Security.Id();
        var path = $"groups/{group.Id}/viewings/{owner.IdentityId}/{log.Id}/comments/{commentId}";
        var put = new Request("PUT", "{\"text\":\"Same row next time?\"}");
        put.Headers.Add("Authorization", "Bearer " + friend.Credential);
        var created = await api.Run(put, path);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.Contains($"{{\"comments\":[{{\"id\":\"{commentId}\",\"identityId\":\"{friend.IdentityId}\",\"displayName\":\"Friend\",\"text\":\"Same row next time?\",\"createdAt\":", Read(created));
        var feed = new Request("GET");
        feed.Headers.Add("Authorization", "Bearer " + owner.Credential);
        Assert.Contains("\"comments\":[{\"id\"", Read(await api.Run(feed, $"groups/{group.Id}/feed")));
        var missing = new Request("PUT", "{}");
        missing.Headers.Add("Authorization", "Bearer " + friend.Credential);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.Run(missing, path)).StatusCode);
        var delete = new Request("DELETE");
        delete.Headers.Add("Authorization", "Bearer " + owner.Credential);
        var removed = await api.Run(delete, path);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal("{\"comments\":[]}", Read(removed));
        Assert.Equal("groups.comment", SafeTelemetryProcessor.Operation("PUT", path.Split('/')));
        Assert.Equal("groups.uncomment", SafeTelemetryProcessor.Operation("DELETE", path.Split('/')));
    }

    private sealed class RecordingLogger : ILogger<HttpApi>
    {
        public List<Exception?> Errors { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error) Errors.Add(exception);
        }
    }

    private static string Read(HttpResponseData response)
    {
        response.Body.Position = 0;
        return new StreamReader(response.Body).ReadToEnd();
    }
    private sealed class Request(string method, string body = "", string query = "") : HttpRequestData(new Context())
    {
        public override Stream Body { get; } = new MemoryStream(Encoding.UTF8.GetBytes(body));
        public override HttpHeadersCollection Headers { get; } = new(new Dictionary<string, string> { ["Content-Type"] = "application/json" });
        public override IReadOnlyCollection<IHttpCookie> Cookies => [];
        public override Uri Url => new("https://localhost/api/v1/" + query);
        public override IEnumerable<ClaimsIdentity> Identities => [];
        public override string Method => method;
        public override HttpResponseData CreateResponse() => new Response();
    }
    private sealed class Response() : HttpResponseData(new Context())
    {
        public override HttpStatusCode StatusCode { get; set; }
        public override HttpHeadersCollection Headers { get; set; } = new();
        public override Stream Body { get; set; } = new MemoryStream();
        public override HttpCookies Cookies => null!;
    }
    private sealed class Context : FunctionContext
    {
        public override string InvocationId => "test";
        public override string FunctionId => "test";
        public override TraceContext TraceContext => null!;
        public override BindingContext BindingContext => null!;
        public override RetryContext RetryContext => null!;
        public override IServiceProvider InstanceServices { get; set; } = null!;
        public override FunctionDefinition FunctionDefinition => null!;
        public override IDictionary<object, object> Items { get; set; } = new Dictionary<object, object>();
        public override IInvocationFeatures Features => null!;
    }
}
