namespace TheaterLog.Client;

/// <summary>One circle's row in the wishlist circle picker.</summary>
public sealed record CircleWishlistChoice(Group Group, string Label, bool Shared, string Status, bool Conflict, string? Error = null);

public sealed record WishlistIntent(int MovieId, bool Shared, string MutationId, PutWishlist? Prepared = null,
    string? Error = null, bool Conflict = false);

/// <summary>One identity/circle/incarnation's durable cache and independent, ordered mutation log.</summary>
public sealed record SharedWishlistData
{
    public const string EmptyText = "Nobody has shared a movie with this circle yet.";
    public string? GroupId { get; init; }
    public string? MembershipId { get; init; }
    public List<WishlistItem> Items { get; init; } = [];
    public string? Cursor { get; init; }
    public bool Loaded { get; init; }
    public Dictionary<int, WishlistState> Own { get; init; } = [];
    public List<WishlistIntent> Pending { get; init; } = [];

    internal bool? KnownDesired(int movieId) => Pending.LastOrDefault(p => p.MovieId == movieId)?.Shared
        ?? Own.GetValueOrDefault(movieId)?.Shared;

    public bool Desired(int movieId) => KnownDesired(movieId) ?? false;

    /// <summary>Offer an explicit share only when the movie is neither shared nor waiting to be shared.</summary>
    public bool ShouldOfferShare(int movieId) => !Desired(movieId);

    public string Status(int movieId)
    {
        var pending = Pending.LastOrDefault(p => p.MovieId == movieId);
        if (pending is not null)
            return (pending.Shared ? "Waiting to share" : "Waiting to remove") +
                (Pending.Any(p => p.MovieId == movieId && p.Error is not null) ? " · Failed — retry" : "");
        return Own.GetValueOrDefault(movieId)?.Shared == true ? "Shared with this circle" : "Not shared with this circle";
    }
}
