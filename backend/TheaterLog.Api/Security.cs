using System.Security.Cryptography;
using System.Text;

namespace TheaterLog;

public static class Security
{
    public static string Id() => Guid.NewGuid().ToString("D");
    public static string Secret() => Base64(RandomNumberGenerator.GetBytes(32));
    public static string Base64(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static byte[] Unbase64(string value)
    {
        var s = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight((s.Length + 3) / 4 * 4, '='));
    }
    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static bool Verify(string secret, string hash) => CryptographicOperations.FixedTimeEquals(
        Encoding.ASCII.GetBytes(Hash(secret)), Encoding.ASCII.GetBytes(hash));
    public static string Uuid(string value)
    {
        if (!Guid.TryParseExact(value, "D", out var id) || value != id.ToString("D")) throw ApiException.Bad("A canonical lowercase UUID is required.");
        return value;
    }
    public static string Text(string? value, int max, bool required = false)
    {
        var text = value?.Trim() ?? "";
        if ((required && text.Length == 0) || text.Length > max) throw ApiException.Bad($"Text must contain {(required ? "1" : "0")} to {max} characters.");
        return text;
    }
    public static string TokenId(string? token)
    {
        if (token is null || token.Length > 200 || token.Split('.') is not [var id, var secret] ||
            secret.Length != 43 || !Guid.TryParseExact(id, "D", out var parsed) || parsed.ToString("D") != id)
            throw ApiException.Unauthorized();
        return id;
    }
}

public sealed class Throttle(IStore store, TimeProvider clock)
{
    public async Task Check(string category, string key, int allowed, int seconds = 60)
    {
        var rowKey = category + "_" + Security.Hash(key);
        var window = clock.GetUtcNow().ToUnixTimeSeconds() / seconds;
        for (var i = 0; i < 12; i++)
        {
            var row = await store.Get("throttle", rowKey);
            var old = row?.As<Counter>();
            var count = old?.Window == window ? old.Count : 0;
            if (count >= allowed) throw new ApiException(429, "rate_limited", "Too many requests. Try again later.");
            try { await store.Commit("throttle", [Write.Put(rowKey, new Counter(window, count + 1), row?.ETag)]); return; }
            catch (ApiException e) when (e.Status == 409) { }
        }
        throw new ApiException(429, "rate_limited", "Too many concurrent requests. Try again later.");
    }
}

public class InviteCodes
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public virtual string Create() => new(Enumerable.Range(0, 8).Select(_ => Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]).ToArray());
    public static string Normalize(string code)
    {
        var normalized = code.Trim().ToUpperInvariant();
        if (normalized.Length != 8 || normalized.Any(c => !Alphabet.Contains(c)))
            throw new ApiException(404, "invalid_invite", "The invite is invalid or disabled.");
        return normalized;
    }
}
