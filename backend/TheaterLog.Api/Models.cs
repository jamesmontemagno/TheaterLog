using System.Text.Json;
using System.Text.Json.Serialization;

namespace TheaterLog;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        RespectNullableAnnotations = true
    };
}

public sealed class ApiException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public static ApiException Bad(string message) => new(400, "invalid_request", message);
    public static ApiException Conflict(string message = "The resource changed. Refresh and retry.") => new(409, "conflict", message);
    public static ApiException Missing() => new(404, "not_found", "Resource not found.");
    public static ApiException Forbidden() => new(403, "forbidden", "This operation is not permitted.");
    public static ApiException Unauthorized() => new(401, "unauthorized", "A valid credential is required.");
}

public record Member(string IdentityId, string DisplayName);
public record Membership(string IdentityId, string DisplayName, string MembershipId);
public record GroupState(string Id, string Name, string OwnerId, string? JoinCodeHash, string? JoinCode, List<Membership> Members);
public record InviteLookup(string GroupId);
public record IdentityState(string Id, string CredentialHash, string RecoveryHash, string? GroupId);
public record Group(string Id, string Name, string OwnerId, string? JoinCode, string MembershipId, IReadOnlyList<Member> Members);
public record IdentityResult(string IdentityId, string Credential, string RecoveryCode);
public record Me(string IdentityId, Group? Group);
public record Movie(int Id, string Title, string Overview, string? ReleaseDate, string? PosterPath, string? BackdropPath,
    int? Runtime = null, IReadOnlyList<string>? Genres = null);
public record MoviePage(IReadOnlyList<Movie> Items, int Page, bool HasMore);
public record Viewing(string Id, int MovieId, DateTimeOffset SeenDate, int? RatingHalfStars, string? Reaction,
    string? Review, string? Location, string? GroupId, string? MembershipId, string Version, DateTimeOffset UpdatedAt, bool Deleted);
public record PutViewing([property: JsonRequired] int MovieId, [property: JsonRequired] DateTimeOffset SeenDate, int? RatingHalfStars, string? Reaction,
    string? Review, string? Location, string? GroupId, string? MembershipId, string? ExpectedVersion, [property: JsonRequired] string MutationId);
public record DeleteViewing([property: JsonRequired] string ExpectedVersion, [property: JsonRequired] string MutationId);
public record FeedItem(string Id, string IdentityId, string DisplayName, Movie Movie, DateTimeOffset SeenDate,
    int? RatingHalfStars, string? Reaction, string? Review, string? Location, DateTimeOffset UpdatedAt);
public record Page<T>(IReadOnlyList<T> Items, string? NextCursor);
public record SyncPage(IReadOnlyList<Viewing> Items, string NextCursor, bool HasMore);
public record MovieStats(double? AverageRating, IReadOnlyList<Member> Seen, IReadOnlyList<Member> NotSeen, IReadOnlyList<FeedItem> Reviews);
public record Head(long Sequence, bool Disabled = false);
public record Mutation(string Fingerprint, Viewing Result);
public record Counter(long Window, int Count);
public record CacheValue(string Json, DateTimeOffset ExpiresAt);
public record ViewingDeletionJob(string IdentityId, string ViewingId, string ExpectedVersion, string MutationId);
public record HistoryReference(string EventKey, string MutationKey);
