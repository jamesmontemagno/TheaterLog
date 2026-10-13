using System.Text.Json;
using TheaterLog.Client;

namespace TheaterLog.App;

internal sealed class IdentityVault : IIdentityVault
{
    private const string Key = "theaterlog_identity";

    public async Task<IdentityResult?> LoadAsync()
    {
        var json = await SecureStorage.Default.GetAsync(Key);
        return json is null ? null : JsonSerializer.Deserialize(json, ClientJson.Default.IdentityResult)
            ?? throw new InvalidDataException("The saved identity is unreadable. Do not clear app data without your recovery code.");
    }

    public Task SaveAsync(IdentityResult identity) =>
        SecureStorage.Default.SetAsync(Key, JsonSerializer.Serialize(identity, ClientJson.Default.IdentityResult));
}
