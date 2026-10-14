using System.Text.Json;
using TheaterLog.Client;

namespace TheaterLog.App.Services;

/// <summary>
/// Keeps the identity (credential and recovery code) in Android Keystore-backed SecureStorage. App backups are disabled
/// in the manifest, so the credential never leaves the device.
/// </summary>
public sealed class IdentityVault : IIdentityVault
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

    public Task ClearAsync()
    {
        SecureStorage.Default.Remove(Key);
        return Task.CompletedTask;
    }
}
