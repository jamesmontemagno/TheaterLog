using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using TheaterLog;
using Xunit;

namespace TheaterLog.Tests;

public sealed class HttpTests
{
    [Fact]
    public async Task HttpContractIsCamelCaseAndRequiresAuthentication()
    {
        var f = new Fixture();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, new FakeMovies(), f.Throttle);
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
    public async Task InvalidInputsHaveSafeErrorsAndMissingFieldsAreRejected()
    {
        var f = new Fixture();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, new FakeMovies(), f.Throttle);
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
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, new FakeMovies(), f.Throttle);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Run(new Request("GET"), "movies/upcoming")).StatusCode);
        var user = await f.Directory.CreateIdentity();
        var request = new Request("GET");
        request.Headers.Add("Authorization", "Bearer " + user.Credential);
        var response = await api.Run(request, "movies/upcoming");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"items\":[]", Read(response));
    }

    [Fact]
    public async Task ReactionRoutesUseCamelCaseContract()
    {
        var f = new Fixture();
        var api = new HttpApi(f.Directory, f.Diary, f.Groups, new FakeMovies(), f.Throttle);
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

    private static string Read(HttpResponseData response)
    {
        response.Body.Position = 0;
        return new StreamReader(response.Body).ReadToEnd();
    }
    private sealed class Request(string method, string body = "") : HttpRequestData(new Context())
    {
        public override Stream Body { get; } = new MemoryStream(Encoding.UTF8.GetBytes(body));
        public override HttpHeadersCollection Headers { get; } = new(new Dictionary<string, string> { ["Content-Type"] = "application/json" });
        public override IReadOnlyCollection<IHttpCookie> Cookies => [];
        public override Uri Url => new("https://localhost/api/v1/");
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
