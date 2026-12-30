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

public record Membership(string IdentityId, string DisplayName, string MembershipId);
public record GroupState(string Id, string Name, string OwnerId, string? JoinCodeHash, string? JoinCode, List<Membership> Members);
public record InviteLookup(string GroupId);
public record MembershipRef(string GroupId, string MembershipId);
public record IdentityState(string Id, string CredentialHash, string RecoveryHash, string? GroupId,
    IReadOnlyList<MembershipRef>? Memberships = null)
{
    // Self-reported at creation for analytics only, never for authorization or throttling.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutomatedTest { get; init; }

    // Legacy rows have only GroupId. Callers must also verify the live roster incarnation.
    public bool HasMembership(string groupId, string membershipId) => Memberships is null
        ? GroupId == groupId
        : Memberships.Any(m => m.GroupId == groupId && m.MembershipId == membershipId);
}
public record Head(long Sequence, bool Disabled = false);
public record Mutation(string Fingerprint, Viewing Result);
public record Counter(long Window, int Count);
public record CacheValue(string Json, DateTimeOffset ExpiresAt);
public record ViewingDeletionJob(string IdentityId, string ViewingId, string ExpectedVersion, string MutationId);
public record HistoryReference(string EventKey, string MutationKey);
/// <summary>Stored in the log owner's partition at <c>k_&lt;viewingId&gt;_&lt;reactorIdentityId&gt;</c>.</summary>
public record LogReaction(string ReactorIdentityId, string ReactorMembershipId, string GroupId, string OwnerMembershipId,
    string Kind, DateTimeOffset UpdatedAt, string? InstanceId = null);
/// <summary>Stored in the log owner's partition at <c>c_&lt;viewingId&gt;_&lt;commentId&gt;</c>.</summary>
public record LogComment(string Id, string AuthorIdentityId, string AuthorMembershipId, string GroupId, string OwnerMembershipId,
    string Text, DateTimeOffset CreatedAt);
/// <summary>Directory job at <c>cc_&lt;identityId&gt;_&lt;membershipId&gt;</c>: owners whose partitions still need sweeping, and where to resume.</summary>
public record CommentCleanup(string IdentityId, string MembershipId, string[] Owners, string? After = null);
