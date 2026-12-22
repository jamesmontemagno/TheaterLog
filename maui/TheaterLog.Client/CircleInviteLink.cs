namespace TheaterLog.Client;

public static class CircleInviteLink
{
    private const string Prefix = "https://theaterlog.app/join/#code=";
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string Create(string code) =>
        IsValid(code) ? Prefix + code : throw new ArgumentException("Invalid invite code.", nameof(code));

    public static bool TryParse(string? link, out string code)
    {
        code = string.Empty;
        if (link is null || link.Length != Prefix.Length + 8 || !link.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var candidate = link[Prefix.Length..];
        if (!IsValid(candidate)) return false;
        code = candidate;
        return true;
    }

    private static bool IsValid(string code) => code.Length == 8 && code.All(Alphabet.Contains);
}
