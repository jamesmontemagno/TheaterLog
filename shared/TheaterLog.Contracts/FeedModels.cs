namespace TheaterLog;

public record FeedItem(string Id, string IdentityId, string DisplayName, Movie Movie, DateTimeOffset SeenDate,
    int? RatingHalfStars, string? Reaction, string? Review, string? Location, DateTimeOffset UpdatedAt);
public record Page<T>(IReadOnlyList<T> Items, string? NextCursor);
