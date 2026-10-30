using System.Text.Json.Serialization;

namespace TheaterLog;

public record WishlistItem(Movie Movie, IReadOnlyList<Member> Members);
public record WishlistState(int MovieId, string MembershipId, bool Shared, string? Version);
public record PutWishlist(
    [property: JsonRequired] string MembershipId,
    [property: JsonRequired] bool Shared,
    [property: JsonRequired] string? ExpectedVersion,
    [property: JsonRequired] string MutationId);
