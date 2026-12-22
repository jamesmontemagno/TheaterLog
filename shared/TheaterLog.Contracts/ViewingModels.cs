using System.Text.Json.Serialization;

namespace TheaterLog;

public record Viewing(string Id, int MovieId, DateTimeOffset SeenDate, int? RatingHalfStars, string? Reaction,
    string? Review, string? Location, string? GroupId, string? MembershipId, string Version, DateTimeOffset UpdatedAt, bool Deleted,
    string? ShareSetId = null);
public record PutViewing([property: JsonRequired] int MovieId, [property: JsonRequired] DateTimeOffset SeenDate, int? RatingHalfStars,
    string? Reaction, string? Review, string? Location, string? GroupId, string? MembershipId, string? ExpectedVersion,
    [property: JsonRequired] string MutationId, string? ShareSetId = null);
public record DeleteViewing([property: JsonRequired] string ExpectedVersion, [property: JsonRequired] string MutationId);
public record SyncPage(IReadOnlyList<Viewing> Items, string NextCursor, bool HasMore);
