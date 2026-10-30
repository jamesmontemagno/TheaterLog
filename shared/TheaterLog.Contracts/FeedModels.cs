using System.Text.Json.Serialization;

namespace TheaterLog;

public record FeedItem(string Id, string IdentityId, string DisplayName, Movie Movie, DateTimeOffset SeenDate,
    int? RatingHalfStars, string? Reaction, string? Review, string? Location, DateTimeOffset UpdatedAt)
{
    /// <summary>Circle members' emoji reactions to this log; distinct from the author's own <see cref="Reaction"/>.</summary>
    public IReadOnlyList<FeedReaction> Reactions { get; init; } = [];
}
/// <summary>One member's emoji on a friend's log. <see cref="Kind"/> is a key from <see cref="ReactionKinds.All"/>.</summary>
public record FeedReaction(string IdentityId, string DisplayName, string Kind);
public record ReactionInput([property: JsonRequired] string Kind);
public record ReactionsResult(IReadOnlyList<FeedReaction> Reactions);
public static class ReactionKinds
{
    public const string Popcorn = "popcorn", Heart = "heart", Laugh = "laugh", Wow = "wow", Sad = "sad", Clap = "clap";
    public static readonly IReadOnlyList<string> All = [Popcorn, Heart, Laugh, Wow, Sad, Clap];
}
public record Page<T>(IReadOnlyList<T> Items, string? NextCursor);
