using System.Net;
using System.Text.Json;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace TheaterLog;

public sealed class HttpApi(DirectoryService directory, DiaryService diary, GroupQueries groups, IMovies movies, Throttle throttle, WishlistService wishlist, IAppEvents? events = null, ILogger<HttpApi>? logger = null, PushService? push = null)
{
    [Function("TheaterLog")]
    public async Task<HttpResponseData> Run(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", "post", "put", "delete", Route = "{*path}")] HttpRequestData request,
        string? path)
    {
        var segments = (path ?? "").Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var operation = SafeTelemetryProcessor.Operation(request.Method.ToUpperInvariant(), segments);
        using var trace = RequestTrace.Start(request, operation);
        try
        {
            var result = await Dispatch(request, segments);
            var response = request.CreateResponse(result is null ? HttpStatusCode.NoContent : HttpStatusCode.OK);
            response.Headers.Add("Cache-Control", "no-store");
            if (result is not null)
            {
                response.Headers.Add("Content-Type", "application/json; charset=utf-8");
                await response.WriteStringAsync(JsonSerializer.Serialize(result, Json.Options));
            }
            events?.Request(operation, (int)response.StatusCode);
            trace.Complete((int)response.StatusCode);
            return response;
        }
        catch (Exception exception)
        {
            var error = exception switch
            {
                ApiException api => api,
                JsonException => ApiException.Bad("Invalid JSON request."),
                FormatException => ApiException.Bad("Invalid request format."),
                Azure.RequestFailedException => new ApiException(503, "storage_unavailable", "Storage is temporarily unavailable."),
                _ => new ApiException(500, "internal_error", "The request could not be completed.")
            };
            if (error.Status >= 500)
                logger?.LogError(exception, "Request {Operation} failed with status {Status}", operation, error.Status);
            var response = request.CreateResponse((HttpStatusCode)error.Status);
            response.Headers.Add("Content-Type", "application/json; charset=utf-8");
            response.Headers.Add("Cache-Control", "no-store");
            if (error.Status == 429) response.Headers.Add("Retry-After", "60");
            if (error.Status == 401) response.Headers.Add("WWW-Authenticate", "Bearer");
            await response.WriteStringAsync(JsonSerializer.Serialize(new ApiError(error.Code, error.Message), Json.Options));
            events?.Request(operation, error.Status);
            trace.Complete(error.Status);
            return response;
        }
    }

    private async Task<object?> Dispatch(HttpRequestData request, string[] path)
    {
        var method = request.Method.ToUpperInvariant();
        if (method == "POST" && path is ["identity"])
        {
            var input = await Body<CreateIdentityInput>(request);
            return await directory.CreateIdentity(input.AutomatedTest);
        }
        if (method == "POST" && path is ["identity", "recover"])
            return await directory.Recover((await Body<RecoverInput>(request)).RecoveryCode);

        var authValues = request.Headers.TryGetValues("Authorization", out var values) ? values.ToArray() : [];
        if (authValues.Length != 1) throw ApiException.Unauthorized();
        var auth = authValues[0];
        var user = await directory.Authenticate(auth);
        await throttle.Check("requests", user.Id, 180);
        if (method == "GET" && path is ["notifications", "configuration"])
            return push?.Configuration() ?? new PushConfiguration(false);
        if (method == "PUT" && path is ["notifications", "device"])
            return await (push ?? throw new ApiException(503, "push_unavailable", "Circle notifications are not configured on this server."))
                .Register(user, await Body<PutPushDevice>(request));
        if (path is ["me"])
        {
            if (method == "GET") return await directory.Me(user.Id);
            if (method == "DELETE") { await directory.DeleteIdentity(user.Id); return null; }
        }
        if (method == "POST" && path is ["groups"])
        {
            var body = await Body<CreateGroupInput>(request);
            return await directory.CreateGroup(user.Id, body.Name, body.DisplayName);
        }
        if (method == "POST" && path is ["groups", "join"])
        {
            var body = await Body<JoinInput>(request);
            return await directory.JoinGroup(user.Id, body.JoinCode, body.DisplayName);
        }
        if (path is ["groups", var groupId])
        {
            if (method == "GET") return await directory.GetGroup(user.Id, groupId);
            if (method == "DELETE") { await directory.DeleteGroup(user.Id, groupId); return null; }
        }
        if (path is ["groups", var g, var action])
        {
            if (method == "DELETE" && action == "membership") { await directory.Leave(user.Id, g); return null; }
            if (method == "DELETE" && action == "shares") { await directory.UnshareAll(user.Id, g); return null; }
            if (method == "PUT" && action == "owner") return await directory.Transfer(user.Id, g, (await Body<OwnerInput>(request)).IdentityId);
            if (method == "PUT" && action == "name") return await directory.Rename(user.Id, g, (await Body<GroupNameInput>(request)).Name);
            if (method == "PUT" && action == "invite") return await directory.Invite(user.Id, g, (await Body<InviteInput>(request)).Enabled);
            if (method == "GET" && action == "feed")
            {
                await throttle.Check("movies", user.Id, 60);
                return await groups.Feed(user.Id, g, request.Query["cursor"], Number(request.Query["limit"], 30));
            }
            if (method == "GET" && action == "matches")
            {
                await throttle.Check("movies", user.Id, 60);
                return await groups.Matches(user.Id, g, request.Query["membershipId"] ?? "", request.Query["cursor"],
                    Number(request.Query["limit"], 30));
            }
            if (method == "GET" && action == "wrapped")
            {
                await throttle.Check("movies", user.Id, 60);
                return await groups.Wrapped(user.Id, g, request.Query["membershipId"] ?? "", Number(request.Query["year"]),
                    Number(request.Query["offsetMinutes"], 0));
            }
        }
        if (method == "DELETE" && path is ["groups", var group, "members", var member])
        { await directory.Leave(user.Id, group, member); return null; }
        if (path is ["groups", var wishlistGroup, "wishlist"])
        {
            await throttle.Check("movies", user.Id, 60);
            if (method == "GET") return await wishlist.Page(user.Id,
                wishlistGroup, request.Query["membershipId"] ?? "", request.Query["cursor"], Number(request.Query["limit"], 30));
        }
        if (path is ["groups", var shareGroup, "wishlist", var wishlistMovie])
        {
            await throttle.Check("movies", user.Id, 60);
            if (method == "GET") return await wishlist.Get(user.Id, shareGroup, Number(wishlistMovie), request.Query["membershipId"] ?? "");
            if (method == "PUT") return await wishlist.Put(user.Id, shareGroup, Number(wishlistMovie), await Body<PutWishlist>(request));
        }
        if (path is ["groups", var reactGroup, "viewings", var owner, var logId, "reaction"] && method is "PUT" or "DELETE")
        {
            await throttle.Check("reactions", user.Id, 60);
            var kind = method == "PUT" ? (await Body<ReactionInput>(request)).Kind : null;
            return await groups.React(user.Id, reactGroup, owner, logId, kind);
        }
        if (path is ["groups", var commentGroup, "viewings", var logOwner, var repliedLog, "comments", var commentId] && method is "PUT" or "DELETE")
        {
            await throttle.Check("comments", user.Id, 30);
            return method == "PUT"
                ? await groups.Comment(user.Id, commentGroup, logOwner, repliedLog, commentId, (await Body<CommentInput>(request)).Text)
                : await groups.DeleteComment(user.Id, commentGroup, logOwner, repliedLog, commentId);
        }
        if (method == "GET" && path is ["groups", var statsGroup, "movies", var movie, "stats"])
        {
            await throttle.Check("movies", user.Id, 60);
            return await groups.Stats(user.Id, statsGroup, Number(movie));
        }
        if (method == "GET" && path is ["movies", "search"])
        {
            await throttle.Check("movies", user.Id, 60);
            return await movies.Search(request.Query["q"] ?? "", Number(request.Query["page"], 1));
        }
        if (method == "GET" && path is ["movies", "upcoming"])
        {
            await throttle.Check("movies", user.Id, 60);
            return await movies.Upcoming(Number(request.Query["page"], 1));
        }
        if (method == "GET" && path is ["movies", var detailsId, "details"])
        {
            await throttle.Check("movies", user.Id, 60);
            return await movies.Details(Number(detailsId));
        }
        if (method == "GET" && path is ["movies", var movieId])
        {
            await throttle.Check("movies", user.Id, 60);
            return await movies.Get(Number(movieId));
        }
        if (path is ["viewings", var viewingId])
        {
            if (method == "PUT") return await diary.Put(user.Id, viewingId, await Body<PutViewing>(request));
            if (method == "DELETE") return await diary.Delete(user.Id, viewingId, await Body<DeleteViewing>(request));
        }
        if (method == "GET" && path is ["diary"])
            return await diary.Diary(user.Id, request.Query["cursor"], Number(request.Query["limit"], 50));
        if (method == "GET" && path is ["sync"])
            return await diary.Sync(user.Id, request.Query["cursor"], Number(request.Query["limit"], 50));
        throw ApiException.Missing();
    }

    private static int Number(string? text, int? fallback = null)
    {
        if (text is null && fallback is not null) return fallback.Value;
        if (!int.TryParse(text, out var number)) throw ApiException.Bad("A valid integer is required.");
        return number;
    }
    private static async Task<T> Body<T>(HttpRequestData request)
    {
        if (!request.Headers.TryGetValues("Content-Type", out var types) ||
            !types.Any(t => t.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase)))
            throw new ApiException(415, "unsupported_media_type", "Use application/json.");
        var buffer = new byte[32769];
        var count = 0;
        while (count < buffer.Length)
        {
            var read = await request.Body.ReadAsync(buffer.AsMemory(count));
            if (read == 0) break;
            count += read;
        }
        if (count > 32768) throw new ApiException(413, "request_too_large", "Request exceeds 32 KiB.");
        return JsonSerializer.Deserialize<T>(buffer.AsSpan(0, count), Json.Options) ?? throw ApiException.Bad("A JSON object is required.");
    }
}
