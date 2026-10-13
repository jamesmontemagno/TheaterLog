using System.Text.Json.Serialization;

namespace TheaterLog;

public record IdentityResult(string IdentityId, string Credential, string RecoveryCode);
public record Me(string IdentityId, Group? Group);
public record RecoverInput([property: JsonRequired] string RecoveryCode);
public record EmptyRequest;
