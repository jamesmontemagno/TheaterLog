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

internal sealed class StateStore : IStateStore
{
    private readonly string path = Path.Combine(FileSystem.AppDataDirectory, "diary.json");

    public async Task<ClientState?> LoadAsync()
    {
        if (!File.Exists(path)) return null;
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync(stream, ClientJson.Default.ClientState)
            ?? throw new InvalidDataException("The local diary is unreadable. Keep your recovery code before resetting app data.");
    }

    public async Task SaveAsync(ClientState state)
    {
        var temporary = path + ".tmp";
        await using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(stream, state, ClientJson.Default.ClientState);
            await stream.FlushAsync();
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }
}
