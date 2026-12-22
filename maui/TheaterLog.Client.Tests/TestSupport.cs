global using Xunit;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace TheaterLog.Client.Tests;

internal static class TestData
{
    public const string Endpoint = "https://api.example.com/api/v1";
    public static readonly IdentityResult User = new("identity-a", "test-credential", "test-recovery");
    public static readonly IdentityResult OtherUser = new("identity-b", "other-credential", "other-recovery");
    public static readonly Movie Film = new(123, "A movie", "Overview", "2026-10-01", "/poster.jpg", null);
    public static readonly Movie SecondFilm = new(456, "Second movie", "Overview", "2025-04-02", "/second.jpg", null);
    public static readonly Group Circle = new("group-a", "Friends", User.IdentityId, "test-invite", "membership-a",
        [new Member(User.IdentityId, "Alex")]);
    public static readonly DateTimeOffset Start = new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);

    public static ViewingInput Visit(Movie? movie = null, string? id = null, string? review = "A review", bool share = false,
        string? baseVersion = null, string? location = "Moonbeam Picture House", int? rating = 8) =>
        new(id, movie ?? Film, Start.AddDays(-1), rating, "liked", review, location, share, baseVersion);

    public static HttpResponseMessage Json<T>(T value, JsonTypeInfo<T> type, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value, type), Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Error(HttpStatusCode status, string code = "error", string? message = null) =>
        Json(new ApiError(code, message ?? code), ClientJson.Default.ApiError, status);
}

internal sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset now = start;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(TimeSpan by) => now += by;
}

internal sealed class TestVault : IIdentityVault
{
    public IdentityResult? Identity { get; set; }
    public bool FailSave { get; set; }
    public Task<IdentityResult?> LoadAsync() => Task.FromResult(Identity);
    public Task SaveAsync(IdentityResult identity)
    {
        if (FailSave) throw new IOException("Vault failed.");
        Identity = identity;
        return Task.CompletedTask;
    }
    public Task ClearAsync() { Identity = null; return Task.CompletedTask; }
}

internal sealed record LoggedRequest(HttpMethod Method, string Path, string Query, string Body, string? Authorization);

/// <summary>
/// A single-tenant, in-memory model of the TheaterLog API with idempotent mutation replay, versioned writes,
/// index sync cursors and offset feed cursors. Faults are injected with <see cref="Offline"/>,
/// <see cref="LoseResponse"/> and <see cref="Intercept"/>.
/// </summary>
internal sealed class FakeServer(ManualClock clock) : HttpMessageHandler
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, (string Body, Viewing Result)> replays = new(StringComparer.Ordinal);
    private int versions;
    private readonly Dictionary<string, (string Body, WishlistState Result)> wishlistReplays = [];

    public IdentityResult Identity { get; set; } = TestData.User;
    public bool ValidCredential { get; set; } = true;
    public Group? Group { get; set; }
    public IReadOnlyList<Group>? Groups { get; set; }
    public Dictionary<int, Movie> Movies { get; } = new() { [TestData.Film.Id] = TestData.Film, [TestData.SecondFilm.Id] = TestData.SecondFilm };
    public List<FeedItem> Feed { get; } = [];
    public List<WishlistItem> Wishlist { get; } = [];
    public Dictionary<int, WishlistState> OwnWishlist { get; } = [];
    public List<Viewing> Events { get; } = [];
    public Dictionary<string, Viewing> Viewings { get; } = new(StringComparer.Ordinal);
    public bool Offline { get; set; }
    /// <summary>Requests matching this are processed by the server but the response never arrives.</summary>
    public Func<LoggedRequest, bool>? LoseResponse { get; set; }
    public Func<LoggedRequest, HttpResponseMessage?>? Intercept { get; set; }
    public Func<LoggedRequest, Task>? AfterResponse { get; set; }
    public List<LoggedRequest> Log { get; } = [];

    public IEnumerable<LoggedRequest> Requests(HttpMethod method, string pathPrefix) =>
        Log.Where(r => r.Method == method && r.Path.StartsWith(pathPrefix, StringComparison.Ordinal));

    /// <summary>A change made by another device.</summary>
    public Viewing RemoteSave(Viewing viewing)
    {
        lock (gate) return Commit(viewing with { Version = NextVersion(), UpdatedAt = clock.GetUtcNow() });
    }

    public Viewing RemoteDelete(string id)
    {
        lock (gate) return Commit(Viewings[id] with { Deleted = true, Version = NextVersion(), UpdatedAt = clock.GetUtcNow() });
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Yield();
        var path = request.RequestUri!.AbsolutePath;
        Assert.StartsWith("/api/v1/", path);
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var logged = new LoggedRequest(request.Method, path["/api/v1/".Length..], request.RequestUri.Query, body,
            request.Headers.Authorization is { } auth ? auth.Scheme + " " + auth.Parameter : null);
        HttpResponseMessage response;
        lock (gate)
        {
            Log.Add(logged);
            if (Offline) throw new HttpRequestException("Offline.");
            response = Intercept?.Invoke(logged) ?? Dispatch(logged);
        }
        if (AfterResponse is { } afterResponse) await afterResponse(logged);
        if (LoseResponse?.Invoke(logged) == true)
        {
            response.Dispose();
            throw new HttpRequestException("The connection was reset.");
        }
        return response;
    }

    private HttpResponseMessage Dispatch(LoggedRequest request)
    {
        var route = request.Path.Split('/').Select(Uri.UnescapeDataString).ToArray();
        var query = Query(request.Query);
        var method = request.Method;
        if (method == HttpMethod.Post && route is ["identity"])
            return TestData.Json(Identity, ClientJson.Default.IdentityResult);
        if (method == HttpMethod.Post && route is ["identity", "recover"])
        {
            var input = JsonSerializer.Deserialize(request.Body, ClientJson.Default.RecoverInput)!;
            if (input.RecoveryCode != Identity.RecoveryCode) return TestData.Error(HttpStatusCode.Unauthorized, "unauthorized");
            ValidCredential = true;
            return TestData.Json(Identity, ClientJson.Default.IdentityResult);
        }
        if (!ValidCredential || request.Authorization != "Bearer " + Identity.Credential)
            return TestData.Error(HttpStatusCode.Unauthorized, "unauthorized", "Credential rejected.");
        if (method == HttpMethod.Get && route is ["me"])
            return TestData.Json(new Me(Identity.IdentityId, Group, Groups), ClientJson.Default.Me);
        if (method == HttpMethod.Delete && route is ["me"])
        {
            if (Group?.OwnerId == Identity.IdentityId)
                return TestData.Error(HttpStatusCode.Conflict, "conflict", "Transfer ownership or delete the group first.");
            ValidCredential = false;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        if (method == HttpMethod.Get && route is ["sync"])
        {
            var after = query.TryGetValue("cursor", out var cursor) ? int.Parse(cursor, CultureInfo.InvariantCulture) : 0;
            if (after > Events.Count) return TestData.Error(HttpStatusCode.BadRequest, "bad_request", "Invalid cursor.");
            var limit = Math.Min(100, int.Parse(query.GetValueOrDefault("limit", "100"), CultureInfo.InvariantCulture));
            var items = Events.Skip(after).Take(limit).ToList();
            var next = after + items.Count;
            return TestData.Json(new SyncPage(items, next.ToString(CultureInfo.InvariantCulture), next < Events.Count),
                ClientJson.Default.SyncPage);
        }
        if (method == HttpMethod.Put && route is ["viewings", var putId]) return Put(putId, request.Body);
        if (method == HttpMethod.Delete && route is ["viewings", var deleteId]) return Delete(deleteId, request.Body);
        if (method == HttpMethod.Get && route is ["movies", "search"])
        {
            var q = query.GetValueOrDefault("q", "");
            var items = Movies.Values.Where(m => m.Title.Contains(q, StringComparison.OrdinalIgnoreCase)).OrderBy(m => m.Id).ToList();
            return TestData.Json(new MoviePage(items, 1, false), ClientJson.Default.MoviePage);
        }
        if (method == HttpMethod.Get && route is ["movies", "upcoming"])
            return TestData.Json(new MoviePage(Movies.Values.OrderBy(m => m.Id).ToList(), 1, false), ClientJson.Default.MoviePage);
        if (method == HttpMethod.Get && route is ["movies", var movieId])
            return Movies.TryGetValue(int.Parse(movieId, CultureInfo.InvariantCulture), out var movie)
                ? TestData.Json(movie with { Genres = movie.Genres ?? ["Drama"] }, ClientJson.Default.Movie)
                : TestData.Error(HttpStatusCode.NotFound, "not_found");
        if (method == HttpMethod.Post && route is ["groups"])
        {
            var input = JsonSerializer.Deserialize(request.Body, ClientJson.Default.CreateGroupInput)!;
            Group = new Group("group-new", input.Name, Identity.IdentityId, "join-new", "membership-new",
                [new Member(Identity.IdentityId, input.DisplayName)]);
            return TestData.Json(Group, ClientJson.Default.Group);
        }
        if (method == HttpMethod.Delete && route is ["groups", _, "shares"])
        {
            OwnWishlist.Clear();
            Wishlist.Clear();
            Group = Group! with { MembershipId = "withdrawn-" + Guid.NewGuid().ToString() };
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        if (method == HttpMethod.Delete && route is ["groups", _] or ["groups", _, "membership"])
        {
            Group = null;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        if (route is ["groups", var groupId, ..] && (Group is null || Group.Id != groupId))
            return TestData.Error(HttpStatusCode.Forbidden, "forbidden");
        if (method == HttpMethod.Put && route is ["groups", _, "name"])
        {
            if (Group!.OwnerId != Identity.IdentityId) return TestData.Error(HttpStatusCode.Forbidden, "forbidden");
            Group = Group with { Name = JsonSerializer.Deserialize(request.Body, ClientJson.Default.GroupNameInput)!.Name };
            return TestData.Json(Group, ClientJson.Default.Group);
        }
        if (method == HttpMethod.Get && route is ["groups", _, "feed"])
        {
            var offset = query.TryGetValue("cursor", out var cursor) ? int.Parse(cursor, CultureInfo.InvariantCulture) : 0;
            var limit = int.Parse(query.GetValueOrDefault("limit", "30"), CultureInfo.InvariantCulture);
            var items = Feed.Skip(offset).Take(limit).ToList();
            var next = offset + items.Count;
            return TestData.Json(new Page<FeedItem>(items, next < Feed.Count ? next.ToString(CultureInfo.InvariantCulture) : null),
                ClientJson.Default.FeedPage);
        }
        if (route is ["groups", _, "wishlist", ..])
        {
            if (method == HttpMethod.Get && query.GetValueOrDefault("membershipId") != Group!.MembershipId)
                return TestData.Error(HttpStatusCode.Conflict, "conflict", "Membership changed.");
            if (method == HttpMethod.Get && route.Length == 3)
            {
                var after = query.TryGetValue("cursor", out var cursor) ? int.Parse(cursor, CultureInfo.InvariantCulture) : 0;
                var limit = int.Parse(query.GetValueOrDefault("limit", "30"), CultureInfo.InvariantCulture);
                var all = Wishlist.OrderBy(i => i.Movie.Id).ToList();
                var page = all.Where(i => i.Movie.Id > after).Take(limit).ToList();
                var next = page.Count > 0 && all.Any(i => i.Movie.Id > page[^1].Movie.Id) ? page[^1].Movie.Id.ToString(CultureInfo.InvariantCulture) : null;
                return TestData.Json(new Page<WishlistItem>(page, next), ClientJson.Default.WishlistPage);
            }
            if (route.Length == 4 && int.TryParse(route[3], out var wishlistMovieId))
            {
                var own = OwnWishlist.GetValueOrDefault(wishlistMovieId) ?? new WishlistState(wishlistMovieId, Group!.MembershipId, false, null);
                if (method == HttpMethod.Get) return TestData.Json(own, ClientJson.Default.WishlistState);
                if (method == HttpMethod.Put)
                {
                    var write = JsonSerializer.Deserialize(request.Body, ClientJson.Default.PutWishlist)!;
                    if (write.MembershipId != Group!.MembershipId)
                        return TestData.Error(HttpStatusCode.Conflict, "conflict", "Membership changed.");
                    if (wishlistReplays.TryGetValue(write.MutationId, out var replay))
                        return replay.Body == request.Body ? TestData.Json(replay.Result, ClientJson.Default.WishlistState)
                            : TestData.Error(HttpStatusCode.Conflict, "conflict", "Mutation reused.");
                    if (write.ExpectedVersion != own.Version) return TestData.Error(HttpStatusCode.Conflict, "conflict", "Version changed.");
                    var saved = own with { Shared = write.Shared, Version = NextVersion() };
                    OwnWishlist[wishlistMovieId] = saved;
                    wishlistReplays[write.MutationId] = (request.Body, saved);
                    var old = Wishlist.FirstOrDefault(i => i.Movie.Id == wishlistMovieId);
                    Wishlist.RemoveAll(i => i.Movie.Id == wishlistMovieId);
                    var members = (old?.Members ?? []).Where(m => m.IdentityId != Identity.IdentityId).ToList();
                    if (saved.Shared) members.Add(Group.Members.First(m => m.IdentityId == Identity.IdentityId));
                    if (members.Count > 0) Wishlist.Add(new WishlistItem(Movies.GetValueOrDefault(wishlistMovieId) ?? MoviePresentation.Placeholder(wishlistMovieId), members));
                    return TestData.Json(saved, ClientJson.Default.WishlistState);
                }
            }
        }
        if (method == HttpMethod.Get && route is ["groups", _, "movies", _, "stats"])
            return TestData.Json(new MovieStats(4, [], [], []), ClientJson.Default.MovieStats);
        if ((method == HttpMethod.Put || method == HttpMethod.Delete) && route is ["groups", _, "viewings", var owner, var logId, "reaction"])
        {
            if (owner == Identity.IdentityId) return TestData.Error(HttpStatusCode.Forbidden, "forbidden");
            var index = Feed.FindIndex(f => f.Id == logId && f.IdentityId == owner);
            if (index < 0) return TestData.Error(HttpStatusCode.NotFound, "not_found");
            var reactions = Feed[index].Reactions.Where(r => r.IdentityId != Identity.IdentityId).ToList();
            if (method == HttpMethod.Put)
                reactions.Add(new FeedReaction(Identity.IdentityId, "Me", JsonSerializer.Deserialize(request.Body, ClientJson.Default.ReactionInput)!.Kind));
            Feed[index] = Feed[index] with { Reactions = reactions };
            return TestData.Json(new ReactionsResult(reactions), ClientJson.Default.ReactionsResult);
        }
        if ((method == HttpMethod.Put || method == HttpMethod.Delete) &&
            route is ["groups", _, "viewings", var commentOwner, var commentLog, "comments", var commentId])
        {
            var index = Feed.FindIndex(f => f.Id == commentLog && f.IdentityId == commentOwner);
            if (index < 0) return TestData.Error(HttpStatusCode.NotFound, "not_found");
            var comments = Feed[index].Comments.ToList();
            if (method == HttpMethod.Delete) comments.RemoveAll(c => c.Id == commentId);
            else if (comments.All(c => c.Id != commentId))
                comments.Add(new FeedComment(commentId, Identity.IdentityId, "Me",
                    JsonSerializer.Deserialize(request.Body, ClientJson.Default.CommentInput)!.Text.Trim(), clock.GetUtcNow()));
            Feed[index] = Feed[index] with { Comments = comments };
            return TestData.Json(new CommentsResult(comments), ClientJson.Default.CommentsResult);
        }
        return TestData.Error(HttpStatusCode.NotFound, "not_found");
    }

    private HttpResponseMessage Put(string id, string body)
    {
        var write = JsonSerializer.Deserialize(body, ClientJson.Default.PutViewing)!;
        if (Replay(write.MutationId, body) is { } replay) return replay;
        var target = Groups is null ? Group : Groups.SingleOrDefault(g => g.Id == write.GroupId);
        if (write.GroupId is not null && (target is null || target.Id != write.GroupId))
            return TestData.Error(HttpStatusCode.Forbidden, "forbidden");
        if (write.GroupId is not null && target!.MembershipId != write.MembershipId)
            return TestData.Error(HttpStatusCode.Conflict, "conflict", "Membership changed.");
        Viewings.TryGetValue(id, out var existing);
        if (existing?.Deleted == true || existing?.Version != write.ExpectedVersion)
            return TestData.Error(HttpStatusCode.Conflict, "conflict", "The viewing version does not match.");
        var saved = Commit(new Viewing(id, write.MovieId, write.SeenDate, write.RatingHalfStars, write.Reaction, write.Review,
            write.Location, write.GroupId, write.MembershipId, NextVersion(), clock.GetUtcNow(), false, write.ShareSetId));
        replays[write.MutationId] = (body, saved);
        return TestData.Json(saved, ClientJson.Default.Viewing);
    }

    private HttpResponseMessage Delete(string id, string body)
    {
        var input = JsonSerializer.Deserialize(body, ClientJson.Default.DeleteViewing)!;
        if (Replay(input.MutationId, body) is { } replay) return replay;
        if (!Viewings.TryGetValue(id, out var existing)) return TestData.Error(HttpStatusCode.NotFound, "not_found");
        if (existing.Deleted || existing.Version != input.ExpectedVersion)
            return TestData.Error(HttpStatusCode.Conflict, "conflict");
        var deleted = Commit(existing with { Deleted = true, Version = NextVersion(), UpdatedAt = clock.GetUtcNow() });
        replays[input.MutationId] = (body, deleted);
        return TestData.Json(deleted, ClientJson.Default.Viewing);
    }

    private HttpResponseMessage? Replay(string mutationId, string body)
    {
        if (!replays.TryGetValue(mutationId, out var previous)) return null;
        return previous.Body == body
            ? TestData.Json(previous.Result, ClientJson.Default.Viewing)
            : TestData.Error(HttpStatusCode.Conflict, "conflict", "mutationId has already been used for a different request.");
    }

    private Viewing Commit(Viewing viewing)
    {
        Viewings[viewing.Id] = viewing;
        Events.Add(viewing);
        return viewing;
    }

    private string NextVersion() => "v" + (++versions).ToString(CultureInfo.InvariantCulture);

    private static Dictionary<string, string> Query(string query) => query.TrimStart('?')
        .Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(part => part.Split('=', 2))
        .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1]) : "");
}

/// <summary>A file-backed session with manual sync, restartable against the same database.</summary>
internal sealed class Harness : IAsyncDisposable
{
    private readonly string directory = Path.Combine(Directory.GetCurrentDirectory(), "theaterlog-tests-" + Guid.NewGuid().ToString("N"));

    private Harness(bool signedIn, int movieBudget)
    {
        Directory.CreateDirectory(directory);
        Clock = new ManualClock(TestData.Start);
        Server = new FakeServer(Clock);
        Vault = new TestVault { Identity = signedIn ? TestData.User : null };
        MovieBudget = movieBudget;
    }

    public ManualClock Clock { get; }
    public FakeServer Server { get; }
    public TestVault Vault { get; }
    public int MovieBudget { get; }
    public ClientSession Session { get; private set; } = null!;
    public string DatabasePath => Path.Combine(directory, "theaterlog.db3");
    public SessionState State => Session.State;

    public static async Task<Harness> CreateAsync(bool signedIn = true, int movieBudget = ApiClient.MovieBucketLimit,
        Func<Harness, Task>? beforeOpen = null)
    {
        var harness = new Harness(signedIn, movieBudget);
        if (beforeOpen is not null) await beforeOpen(harness);
        await harness.OpenAsync();
        return harness;
    }

    public async Task OpenAsync()
    {
        var api = new ApiClient(new HttpClient(Server, disposeHandler: false), TestData.Endpoint, Clock, MovieBudget);
        Session = new ClientSession(api, Vault, new LocalStore(DatabasePath, Clock), Clock) { AutomaticSync = false };
        await Session.InitializeAsync();
    }

    public async Task RestartAsync()
    {
        await Session.DisposeAsync();
        await OpenAsync();
    }

    public DiaryEntry Entry(string id) => State.Diary.SelectMany(e => e.Copies).Single(e => e.Id == id);

    public async ValueTask DisposeAsync()
    {
        await Session.DisposeAsync();
        try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
    }
}
