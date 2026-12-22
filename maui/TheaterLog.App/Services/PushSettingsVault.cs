using System.Text.Json;
using TheaterLog.Client;

namespace TheaterLog.App.Services;

public sealed class PushSettingsVault : IPushSettingsVault
{
    private const string Key = "theaterlog_circle_push";
    public async Task<PushLocalState?> LoadAsync()
    {
        var json = await SecureStorage.Default.GetAsync(Key);
        return json is null ? null : JsonSerializer.Deserialize(json, ClientJson.Default.PushLocalState)
            ?? throw new InvalidDataException("Saved notification settings are unreadable.");
    }

    public Task SaveAsync(PushLocalState settings) =>
        SecureStorage.Default.SetAsync(Key, JsonSerializer.Serialize(settings, ClientJson.Default.PushLocalState));
}
