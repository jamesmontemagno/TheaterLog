using System.Text.Json.Serialization;

namespace TheaterLog;

public record Member(string IdentityId, string DisplayName);
public record Group(string Id, string Name, string OwnerId, string? JoinCode, string MembershipId, IReadOnlyList<Member> Members);
public record CreateGroupInput([property: JsonRequired] string Name, [property: JsonRequired] string DisplayName);
public record JoinInput([property: JsonRequired] string JoinCode, [property: JsonRequired] string DisplayName);
public record OwnerInput([property: JsonRequired] string IdentityId);
public record InviteInput([property: JsonRequired] bool Enabled);
public record GroupNameInput([property: JsonRequired] string Name);
