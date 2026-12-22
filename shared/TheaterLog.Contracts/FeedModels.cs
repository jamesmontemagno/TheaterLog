using System.Text.Json.Serialization;

namespace TheaterLog;

public record FeedItem(string Id, string IdentityId, string DisplayName, Movie Movie, DateTimeOffset SeenDate,
    int? RatingHalfStars, string? Reaction, string? Review, string? Location, DateTimeOffset UpdatedAt)
{
    // Source-generated JSON passes null for these when the key is missing (for example feed rows cached before
    // reactions or replies existed), so null is normalized to empty rather than reaching the UI.
    /// <summary>Circle members' emoji reactions to this log; distinct from the author's own <see cref="Reaction"/>.</summary>
    public IReadOnlyList<FeedReaction> Reactions { get; init => field = value ?? []; } = [];
    /// <summary>Circle members' replies to this log, oldest first. The author may reply too.</summary>
    public IReadOnlyList<FeedComment> Comments { get; init => field = value ?? []; } = [];
}
/// <summary>One member's emoji on a friend's log. <see cref="Kind"/> is a key from <see cref="ReactionKinds.All"/>.</summary>
public record FeedReaction(string IdentityId, string DisplayName, string Kind);
public record ReactionInput([property: JsonRequired] string Kind);
public record ReactionsResult(IReadOnlyList<FeedReaction> Reactions);
public static class ReactionKinds
{
    public const string Popcorn = "popcorn", Heart = "heart", Laugh = "laugh", Wow = "wow", Sad = "sad", Clap = "clap";
    public static readonly IReadOnlyList<string> All = [Popcorn, Heart, Laugh, Wow, Sad, Clap];
    public static string Emoji(string kind) => kind switch
    {
        Popcorn => "🍿",
        Heart => "❤️",
        Laugh => "😂",
        Wow => "😮",
        Sad => "😢",
        Clap => "👏",
        _ => ""
    };
}
/// <summary>One member's reply on a shared log. <see cref="Id"/> is a client-generated lowercase UUID.</summary>
public record FeedComment(string Id, string IdentityId, string DisplayName, string Text, DateTimeOffset CreatedAt);
public record CommentInput([property: JsonRequired] string Text);
public record CommentsResult(IReadOnlyList<FeedComment> Comments);
public static class CommentLimits
{
    public const int MaxLength = 500;
    /// <summary>Bounded so deleting or unsharing a log can drop its replies in the same storage transaction.</summary>
    public const int MaxPerLog = 30;
}
public record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

/// <summary>
/// A movie that other current circle members rated at least <see cref="CircleMatchRules.MinimumRatingHalfStars"/> on a
/// shared visit, and that the caller has not logged. <see cref="Ratings"/> lists each member once with their best rating.
/// </summary>
public record CircleMatch(Movie Movie, IReadOnlyList<CircleMatchRating> Ratings, DateTimeOffset LatestAt);
public record CircleMatchRating(string IdentityId, string DisplayName, int RatingHalfStars);
public static class CircleMatchRules
{
    /// <summary>Four stars.</summary>
    public const int MinimumRatingHalfStars = 8;
}
