using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace TheaterLog.Client;

/// <summary>
/// An in-process stand-in for the TheaterLog API used by demo mode. It serves <see cref="DemoCatalog"/> data, keeps
/// edits in memory and never touches the network, so the real outbox, sync, feed and statistics paths run unchanged.
/// Identity and circle administration is refused, matching the iOS demo.
/// </summary>
public sealed class DemoBackend : HttpMessageHandler
{
    public const string Endpoint = "https://demo.theaterlog.app/api/v1";
    public const string AdministrationMessage = "Group and identity changes are unavailable in demo mode.";

    private readonly TimeProvider clock;
    private readonly Lock gate = new();
    private readonly Dictionary<string, Viewing> viewings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Viewing> mutations = new(StringComparer.Ordinal);
    private readonly List<Viewing> events = [];
    private readonly Dictionary<string, List<FeedReaction>> reactions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<FeedComment>> comments = new(StringComparer.Ordinal);
    private IReadOnlyList<FeedItem> friends = [];
    private readonly Dictionary<(string, int), WishlistState> wishlist = [];
    private readonly Dictionary<string, WishlistState> wishlistMutations = [];

    public DemoBackend(TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        Reset();
    }

    public static IdentityResult Identity { get; } = new(DemoCatalog.IdentityId, "demo-credential", "DEMO-ONLY-RECOVERY");

    /// <summary>Restores the original sample diary and circle activity.</summary>
    public void Reset()
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            viewings.Clear();
            mutations.Clear();
            events.Clear();
            wishlist.Clear();
            wishlistMutations.Clear();
            foreach (var viewing in DemoCatalog.Viewings(now))
            {
                viewings[viewing.Id] = viewing;
                events.Add(viewing);
            }
            friends = DemoCatalog.FriendFeed(now);
            reactions.Clear();
            foreach (var (itemId, list) in DemoCatalog.SampleReactions) reactions[itemId] = [.. list];
            comments.Clear();
            foreach (var (itemId, list) in DemoCatalog.SampleComments(now)) comments[itemId] = [.. list];
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        var uri = request.RequestUri!;
        var path = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(2)
            .Select(Uri.UnescapeDataString).ToArray();
        var query = Query(uri.Query);
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            lock (gate) return Dispatch(request.Method, path, query, body);
        }
        catch (DemoError error)
        {
            return Response(error.Status, new ApiError(error.Code, error.Message), ClientJson.Default.ApiError);
        }
        catch (JsonException)
        {
            return Response(HttpStatusCode.BadRequest, new ApiError("bad_request", "The request body is invalid."), ClientJson.Default.ApiError);
        }
    }

    private HttpResponseMessage Dispatch(HttpMethod method, string[] path, Dictionary<string, string> query, string body)
    {
        var get = method == HttpMethod.Get;
        if (get && path is ["me"]) return Ok(new Me(DemoCatalog.IdentityId, DemoCatalog.Group, DemoCatalog.Groups), ClientJson.Default.Me);
        if (get && path is ["sync"]) return Ok(Sync(query), ClientJson.Default.SyncPage);
        if (get && path is ["movies", "search"])
            return Ok(DemoCatalog.Search(query.GetValueOrDefault("q", ""), Number(query, "page", 1)), ClientJson.Default.MoviePage);
        if (get && path is ["movies", "upcoming"])
            return Ok(DemoCatalog.Search("", Number(query, "page", 1)), ClientJson.Default.MoviePage);
        if (get && path is ["movies", var extendedId, "details"] && int.TryParse(extendedId, out var detailsId))
        {
            var sample = DemoCatalog.Movies.FirstOrDefault(movie => movie.Id == detailsId)
                ?? throw new DemoError(HttpStatusCode.NotFound, "not_found", "This movie is not in the demo catalog.");
            return Ok(new MovieDetails(sample.Id, 1, "A story worth sharing.", sample.Title, "en", "PG-13",
                ["Sample director"], [new MovieCast("Sample actor", "Lead character", null)], null, clock.GetUtcNow()),
                ClientJson.Default.MovieDetails);
        }
        if (get && path is ["movies", var movieId])
        {
            var id = int.TryParse(movieId, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
            var movie = DemoCatalog.Movies.FirstOrDefault(m => m.Id == id)
                ?? throw new DemoError(HttpStatusCode.NotFound, "not_found", "This movie is not in the demo catalog.");
            return Ok(movie with { Genres = movie.Genres ?? [] }, ClientJson.Default.Movie);
        }
        if (get && path is ["groups", var groupId])
        {
            return Ok(RequireGroup(groupId), ClientJson.Default.Group);
        }
        if (get && path is ["groups", var feedGroup, "feed"])
        {
            return Ok(Feed(RequireGroup(feedGroup), query), ClientJson.Default.FeedPage);
        }
        if (get && path is ["groups", var statsGroup, "movies", var statsMovie, "stats"])
        {
            var group = RequireGroup(statsGroup);
            var id = int.TryParse(statsMovie, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
            return Ok(DemoCatalog.Stats(id, AllFeed(group), group), ClientJson.Default.MovieStats);
        }
        if (get && path is ["groups", var matchGroup, "matches"])
        {
            var group = RequireGroup(matchGroup);
            if (query.GetValueOrDefault("membershipId") != group.MembershipId)
                throw new DemoError(HttpStatusCode.Conflict, "conflict", "Membership changed.");
            var logged = viewings.Values.Where(v => !v.Deleted).Select(v => v.MovieId).ToHashSet();
            var all = AllFeed(group)
                .Where(f => f.IdentityId != DemoCatalog.IdentityId && !logged.Contains(f.Movie.Id) &&
                    f.RatingHalfStars >= CircleMatchRules.MinimumRatingHalfStars)
                .GroupBy(f => f.Movie.Id)
                .Select(g => new CircleMatch(g.First().Movie, g.GroupBy(f => f.IdentityId)
                    .Select(m => new CircleMatchRating(m.Key, m.First().DisplayName, m.Max(f => f.RatingHalfStars!.Value)))
                    .OrderByDescending(r => r.RatingHalfStars).ThenBy(r => r.DisplayName, StringComparer.Ordinal).ToList(),
                    g.Max(f => f.UpdatedAt)))
                .OrderByDescending(m => m.LatestAt).ThenBy(m => m.Movie.Id).ToList();
            var offset = Number(query, "cursor", 0);
            var limit = Math.Clamp(Number(query, "limit", 30), 1, 100);
            var items = all.Skip(offset).Take(limit).ToList();
            var next = offset + items.Count;
            return Ok(new Page<CircleMatch>(items, next < all.Count ? next.ToString(CultureInfo.InvariantCulture) : null),
                ClientJson.Default.CircleMatchPage);
        }
        if (get && path is ["groups", var wrappedGroup, "wrapped"])
        {
            var group = RequireGroup(wrappedGroup);
            if (query.GetValueOrDefault("membershipId") != group.MembershipId)
                throw new DemoError(HttpStatusCode.Conflict, "conflict", "Membership changed.");
            return Ok(CircleWrapped(group, query), ClientJson.Default.Wrapped);
        }
        if (path is ["groups", var wishlistGroup, "wishlist", ..])
        {
            var group = RequireGroup(wishlistGroup);
            if (query.GetValueOrDefault("membershipId") is { } membership && membership != group.MembershipId)
                throw new DemoError(HttpStatusCode.Conflict, "conflict", "Membership changed.");
            if (get && path.Length == 3)
            {
                var all = DemoCatalog.Movies.Skip(group == DemoCatalog.Group ? 0 : 3).Take(3).Select(movie => new WishlistItem(movie,
                    group.Members.Where(m => m.IdentityId != DemoCatalog.IdentityId).ToList()))
                    .Concat(wishlist.Values.Where(s => s.Shared && s.MembershipId == group.MembershipId).Select(s => new WishlistItem(
                        DemoCatalog.Movies.FirstOrDefault(m => m.Id == s.MovieId) ?? MoviePresentation.Placeholder(s.MovieId),
                        group.Members.Where(m => m.IdentityId == DemoCatalog.IdentityId).ToList())))
                    .GroupBy(i => i.Movie.Id).OrderBy(g => g.Key)
                    .Select(g => new WishlistItem(g.First().Movie, g.SelectMany(i => i.Members).ToList())).ToList();
                var offset = Number(query, "cursor", 0);
                var limit = Math.Clamp(Number(query, "limit", 30), 1, 100);
                var items = all.Skip(offset).Take(limit).ToList();
                var next = offset + items.Count;
                return Ok(new Page<WishlistItem>(items, next < all.Count ? next.ToString(CultureInfo.InvariantCulture) : null),
                    ClientJson.Default.WishlistPage);
            }
            if (path.Length == 4 && int.TryParse(path[3], out var id))
            {
                var own = wishlist.GetValueOrDefault((wishlistGroup, id)) ?? new WishlistState(id, group.MembershipId, false, null);
                if (get) return Ok(own, ClientJson.Default.WishlistState);
                if (method == HttpMethod.Put)
                {
                    var write = JsonSerializer.Deserialize(body, ClientJson.Default.PutWishlist)!;
                    if (write.MembershipId != group.MembershipId)
                        throw new DemoError(HttpStatusCode.Conflict, "conflict", "Membership changed.");
                    if (wishlistMutations.TryGetValue(write.MutationId, out var replay)) return Ok(replay, ClientJson.Default.WishlistState);
                    if (write.ExpectedVersion != own.Version)
                        throw new DemoError(HttpStatusCode.Conflict, "conflict", "This share changed elsewhere.");
                    var result = own with { Shared = write.Shared, Version = NewVersion() };
                    wishlist[(wishlistGroup, id)] = result;
                    wishlistMutations[write.MutationId] = result;
                    return Ok(result, ClientJson.Default.WishlistState);
                }
            }
        }
        if (method == HttpMethod.Put && path is ["viewings", var putId])
            return Ok(Put(putId, JsonSerializer.Deserialize(body, ClientJson.Default.PutViewing)!), ClientJson.Default.Viewing);
        if (method == HttpMethod.Delete && path is ["viewings", var deleteId])
            return Ok(Delete(deleteId, JsonSerializer.Deserialize(body, ClientJson.Default.DeleteViewing)!), ClientJson.Default.Viewing);
        if (path is ["groups", var reactGroup, "viewings", var owner, var logId, "reaction"] &&
            (method == HttpMethod.Put || method == HttpMethod.Delete))
        {
            var group = RequireGroup(reactGroup);
            var kind = method == HttpMethod.Put ? JsonSerializer.Deserialize(body, ClientJson.Default.ReactionInput)!.Kind : null;
            return Ok(React(group, owner, logId, kind), ClientJson.Default.ReactionsResult);
        }
        if (path is ["groups", var commentGroup, "viewings", var logOwner, var repliedLog, "comments", var commentId] &&
            (method == HttpMethod.Put || method == HttpMethod.Delete))
        {
            var group = RequireGroup(commentGroup);
            var text = method == HttpMethod.Put ? JsonSerializer.Deserialize(body, ClientJson.Default.CommentInput)!.Text : null;
            return Ok(Comment(group, logOwner, repliedLog, commentId, text), ClientJson.Default.CommentsResult);
        }
        if (path is ["identity", ..] or ["me"] or ["groups", ..])
            throw new DemoError(HttpStatusCode.Forbidden, "demo_mode", AdministrationMessage);
        throw new DemoError(HttpStatusCode.NotFound, "not_found", "The requested resource was not found.");
    }

    private SyncPage Sync(Dictionary<string, string> query)
    {
        var after = query.TryGetValue("cursor", out var cursor) && long.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : 0;
        var limit = Math.Clamp(Number(query, "limit", 50), 1, 100);
        if (after > events.Count) throw new DemoError(HttpStatusCode.BadRequest, "bad_request", "Cursor is ahead of this diary.");
        var page = events.Skip((int)after).Take(limit).ToList();
        var next = after + page.Count;
        return new SyncPage(page, next.ToString(CultureInfo.InvariantCulture), next < events.Count);
    }

    private Viewing Put(string id, PutViewing write)
    {
        if (mutations.TryGetValue(write.MutationId, out var replay)) return replay;
        if (write.GroupId is not null && !DemoCatalog.Groups.Any(g => g.Id == write.GroupId && g.MembershipId == write.MembershipId))
            throw new DemoError(HttpStatusCode.Conflict, "conflict", "Membership changed. Save this visit privately or share it again.");
        viewings.TryGetValue(id, out var existing);
        if (existing?.Deleted == true)
            throw new DemoError(HttpStatusCode.Conflict, "conflict", "This visit was deleted on another device.");
        if (existing is not null && write.ExpectedVersion != existing.Version)
            throw new DemoError(HttpStatusCode.Conflict, "conflict", "This visit changed on another device.");
        if (existing is null && write.ExpectedVersion is not null)
            throw new DemoError(HttpStatusCode.Conflict, "conflict", "This visit is no longer available.");
        var saved = new Viewing(id, write.MovieId, write.SeenDate, write.RatingHalfStars, write.Reaction, write.Review,
            write.Location, write.GroupId, write.MembershipId, NewVersion(), clock.GetUtcNow(), false, write.ShareSetId);
        return Commit(saved, write.MutationId);
    }

    private Viewing Delete(string id, DeleteViewing input)
    {
        if (mutations.TryGetValue(input.MutationId, out var replay)) return replay;
        if (!viewings.TryGetValue(id, out var existing))
            throw new DemoError(HttpStatusCode.NotFound, "not_found", "This visit was not found.");
        if (existing.Deleted || existing.Version != input.ExpectedVersion)
            throw new DemoError(HttpStatusCode.Conflict, "conflict", "This visit changed on another device.");
        var tombstone = existing with
        {
            RatingHalfStars = null, Reaction = null, Review = null, Location = null, GroupId = null, MembershipId = null,
            Version = NewVersion(), UpdatedAt = clock.GetUtcNow(), Deleted = true
        };
        return Commit(tombstone, input.MutationId);
    }

    private Viewing Commit(Viewing viewing, string mutationId)
    {
        // Like the server, replies belong to one share: unsharing or deleting a visit drops them.
        if (viewings.TryGetValue(viewing.Id, out var old) && old.GroupId is not null &&
            (viewing.Deleted || viewing.GroupId != old.GroupId || viewing.MembershipId != old.MembershipId))
            comments.Remove(viewing.Id);
        viewings[viewing.Id] = viewing;
        mutations[mutationId] = viewing;
        events.Add(viewing);
        return viewing;
    }

    private ReactionsResult React(Group group, string owner, string logId, string? kind)
    {
        if (kind is not null && !ReactionKinds.All.Contains(kind))
            throw new DemoError(HttpStatusCode.BadRequest, "invalid_request", "Invalid reaction.");
        if (owner == DemoCatalog.IdentityId)
            throw new DemoError(HttpStatusCode.Forbidden, "forbidden", "This operation is not permitted.");
        if (!AllFeed(group).Any(f => f.Id == logId && f.IdentityId == owner))
            throw new DemoError(HttpStatusCode.NotFound, "not_found", "Resource not found.");
        var list = reactions.TryGetValue(logId, out var existing) ? existing : reactions[logId] = [];
        list.RemoveAll(r => r.IdentityId == DemoCatalog.IdentityId);
        if (kind is not null) list.Add(new FeedReaction(DemoCatalog.IdentityId, "Alex", kind));
        return new ReactionsResult([.. list]);
    }

    /// <summary>Adds the demo identity's reply (<paramref name="text"/>) or deletes a reply (null).</summary>
    private CommentsResult Comment(Group group, string owner, string logId, string commentId, string? text)
    {
        if (!AllFeed(group).Any(f => f.Id == logId && f.IdentityId == owner))
            throw new DemoError(HttpStatusCode.NotFound, "not_found", "Resource not found.");
        var list = comments.TryGetValue(logId, out var existing) ? existing : comments[logId] = [];
        var current = list.FirstOrDefault(c => c.Id == commentId);
        if (text is null)
        {
            if (current is not null && current.IdentityId != DemoCatalog.IdentityId && owner != DemoCatalog.IdentityId)
                throw new DemoError(HttpStatusCode.Forbidden, "forbidden", "This operation is not permitted.");
            list.RemoveAll(c => c.Id == commentId);
            return new CommentsResult([.. list]);
        }
        var body = CommentPresentation.Normalize(text)
            ?? throw new DemoError(HttpStatusCode.BadRequest, "invalid_request", $"Text must contain 1 to {CommentLimits.MaxLength} characters.");
        if (current is not null)
        {
            if (current.IdentityId != DemoCatalog.IdentityId || current.Text != body)
                throw new DemoError(HttpStatusCode.Conflict, "conflict", "commentId has already been used for a different reply.");
            return new CommentsResult([.. list]);
        }
        if (list.Count >= CommentLimits.MaxPerLog)
            throw new DemoError(HttpStatusCode.Conflict, "comment_limit", $"A visit can have at most {CommentLimits.MaxPerLog} replies.");
        list.Add(new FeedComment(commentId, DemoCatalog.IdentityId, "Alex", body, clock.GetUtcNow()));
        return new CommentsResult([.. list]);
    }

    private Page<FeedItem> Feed(Group group, Dictionary<string, string> query)
    {
        var offset = query.TryGetValue("cursor", out var cursor) && int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : 0;
        var limit = Math.Clamp(Number(query, "limit", 30), 1, 100);
        var all = AllFeed(group);
        var page = all.Skip(offset).Take(limit).ToList();
        var next = offset + page.Count;
        return new Page<FeedItem>(page, next < all.Count ? next.ToString(CultureInfo.InvariantCulture) : null);
    }

    private List<FeedItem> AllFeed(Group group) => viewings.Values
        .Where(v => !v.Deleted && v.IsShared(group))
        .Select(v => DemoCatalog.FeedItem(v, DemoCatalog.Movies.FirstOrDefault(m => m.Id == v.MovieId) ?? MoviePresentation.Placeholder(v.MovieId)))
        .Concat(group == DemoCatalog.Group ? friends : [new FeedItem("demo-family-1", "demo-lee", "Lee",
            DemoCatalog.Movies[5], friends[0].SeenDate, 9, "liked", "Perfect Sunday matinee!", null, friends[0].UpdatedAt)])
        .Select(f => reactions.TryGetValue(f.Id, out var list) ? f with { Reactions = [.. list] } : f)
        .Select(f => comments.TryGetValue(f.Id, out var list) ? f with { Comments = [.. list] } : f)
        .OrderByDescending(f => f.UpdatedAt).ThenBy(f => f.Id, StringComparer.Ordinal)
        .ToList();

    /// <summary>The same summary the server builds, from the demo circle's activity.</summary>
    private Wrapped CircleWrapped(Group group, Dictionary<string, string> query)
    {
        if (!int.TryParse(query.GetValueOrDefault("year"), NumberStyles.None, CultureInfo.InvariantCulture, out var year) ||
            year is < WrappedMath.MinYear or > WrappedMath.MaxYear ||
            !int.TryParse(query.GetValueOrDefault("offsetMinutes", "0"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var offset) ||
            offset is < -840 or > 840)
            throw new DemoError(HttpStatusCode.BadRequest, "invalid_request", "A valid year and offset are required.");
        var zone = TimeZoneInfo.CreateCustomTimeZone("wrapped", TimeSpan.FromMinutes(offset), "wrapped", "wrapped");
        var feed = AllFeed(group).Where(f => TimeZoneInfo.ConvertTime(f.SeenDate, zone).Year == year).ToList();
        var movies = feed.Select(f => f.Movie).DistinctBy(m => m.Id).ToDictionary(m => m.Id);
        var talked = feed.Where(f => f.Reactions.Count + f.Comments.Count > 0)
            .OrderByDescending(f => f.Reactions.Count + f.Comments.Count).ThenByDescending(f => f.Comments.Count)
            .ThenByDescending(f => f.UpdatedAt).ThenBy(f => f.Id, StringComparer.Ordinal).FirstOrDefault();
        var roster = group.Members.Select(m => m.IdentityId).ToList();
        var visits = feed.OrderBy(f => roster.IndexOf(f.IdentityId) is var i && i >= 0 ? i : roster.Count).ThenBy(f => f.SeenDate)
            .Select(f => new WrappedVisit(f.IdentityId, f.DisplayName, f.Id, f.Movie.Id, f.SeenDate, f.RatingHalfStars, f.Reaction,
                f.Review, f.Location, f.UpdatedAt));
        return WrappedMath.Compute(year, zone, visits, id => movies[id] with { Runtime = null, Genres = null }, members: true) with
        {
            Minutes = null,
            Genres = null,
            EmojiReactions = feed.Sum(f => f.Reactions.Count),
            Replies = feed.Sum(f => f.Comments.Count),
            MostTalkedAbout = talked
        };
    }

    private static Group RequireGroup(string groupId) => DemoCatalog.Groups.FirstOrDefault(g => g.Id == groupId)
        ?? throw new DemoError(HttpStatusCode.Forbidden, "forbidden", "You are not a member of this circle.");

    private static string NewVersion() => "demo-" + Guid.NewGuid().ToString("N");

    private static int Number(Dictionary<string, string> query, string key, int fallback) =>
        query.TryGetValue(key, out var text) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value : fallback;

    private static Dictionary<string, string> Query(string query) => query.TrimStart('?')
        .Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(part => part.Split('=', 2))
        .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "");

    private static HttpResponseMessage Ok<T>(T value, JsonTypeInfo<T> type) => Response(HttpStatusCode.OK, value, type);

    private static HttpResponseMessage Response<T>(HttpStatusCode status, T value, JsonTypeInfo<T> type) => new(status)
    {
        Content = new StringContent(JsonSerializer.Serialize(value, type), Encoding.UTF8, "application/json")
    };

    private sealed class DemoError(HttpStatusCode status, string code, string message) : Exception(message)
    {
        public HttpStatusCode Status { get; } = status;
        public string Code { get; } = code;
    }
}
