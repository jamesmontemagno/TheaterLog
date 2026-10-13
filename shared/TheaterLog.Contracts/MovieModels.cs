namespace TheaterLog;

public record Movie(int Id, string Title, string Overview, string? ReleaseDate, string? PosterPath, string? BackdropPath,
    int? Runtime = null, IReadOnlyList<string>? Genres = null);
public record MoviePage(IReadOnlyList<Movie> Items, int Page, bool HasMore);
public record MovieStats(double? AverageRating, IReadOnlyList<Member> Seen, IReadOnlyList<Member> NotSeen, IReadOnlyList<FeedItem> Reviews);
