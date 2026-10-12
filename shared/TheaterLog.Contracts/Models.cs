using System.Text.Json.Serialization;

namespace TheaterLog;

public record Member(string IdentityId, string DisplayName);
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
public record EmptyRequest;
public record RecoverInput([property: JsonRequired] string RecoveryCode);
public record CreateGroupInput([property: JsonRequired] string Name, [property: JsonRequired] string DisplayName);
public record JoinInput([property: JsonRequired] string JoinCode, [property: JsonRequired] string DisplayName);
public record OwnerInput([property: JsonRequired] string IdentityId);
public record InviteInput([property: JsonRequired] bool Enabled);
public record ApiError(string Code, string Message);
