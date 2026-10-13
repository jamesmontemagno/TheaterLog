using System.Text.Json;
using SQLite;

namespace TheaterLog.Client;

public sealed class SqliteStateStore : IStateStore, IAsyncDisposable
{
    private const string CurrentStateKey = "current";
    private readonly SQLiteAsyncConnection database;
    private readonly string? legacySnapshotPath;
    private readonly SemaphoreSlim initializeLock = new(1, 1);
    private readonly SemaphoreSlim stateLock = new(1, 1);
    private volatile bool initialized;

    public SqliteStateStore(string databasePath, string? legacySnapshotPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        SQLitePCL.Batteries_V2.Init();
        database = new SQLiteAsyncConnection(databasePath,
            SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.FullMutex);
        this.legacySnapshotPath = legacySnapshotPath;
    }

    public async Task<ClientState?> LoadAsync()
    {
        await EnsureInitializedAsync();
        await stateLock.WaitAsync();
        try
        {
            var stored = await database.FindAsync<StoredClientState>(CurrentStateKey);
            if (stored is null) return null;

            var diaryRows = await database.Table<StoredViewing>().ToListAsync();
            var movieRows = await database.Table<StoredMovie>().ToListAsync();
            return new ClientState
            {
                IdentityId = stored.IdentityId,
                Group = DeserializeOptional(stored.GroupJson, ClientJson.Default.Group),
                SyncCursor = stored.SyncCursor,
                Pending = DeserializeOptional(stored.PendingJson, ClientJson.Default.PendingViewing),
                Diary = diaryRows.Select(row => DeserializeRequired(row.Json, ClientJson.Default.Viewing)).ToList(),
                Movies = movieRows.ToDictionary(row => row.Id,
                    row => DeserializeRequired(row.Json, ClientJson.Default.Movie))
            };
        }
        finally
        {
            stateLock.Release();
        }
    }

    public async Task SaveAsync(ClientState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        await EnsureInitializedAsync();
        await stateLock.WaitAsync();
        try { await SaveDatabaseStateAsync(state); }
        finally { stateLock.Release(); }
    }

    public async ValueTask DisposeAsync() => await database.CloseAsync();

    private async Task EnsureInitializedAsync()
    {
        if (initialized) return;
        await initializeLock.WaitAsync();
        try
        {
            if (initialized) return;
            await database.CreateTableAsync<StoredClientState>();
            await database.CreateTableAsync<StoredViewing>();
            await database.CreateTableAsync<StoredMovie>();
            await MigrateLegacySnapshotAsync();
            initialized = true;
        }
        finally
        {
            initializeLock.Release();
        }
    }

    private async Task MigrateLegacySnapshotAsync()
    {
        if (legacySnapshotPath is null || !File.Exists(legacySnapshotPath) ||
            await database.FindAsync<StoredClientState>(CurrentStateKey) is not null)
            return;

        ClientState state;
        try
        {
            await using var stream = File.OpenRead(legacySnapshotPath);
            state = await JsonSerializer.DeserializeAsync(stream, ClientJson.Default.ClientState)
                ?? throw new InvalidDataException("The local diary is unreadable. Keep your recovery code before resetting app data.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The local diary is unreadable. Keep your recovery code before resetting app data.", ex);
        }

        await SaveDatabaseStateAsync(state);
        File.Delete(legacySnapshotPath);
    }

    private async Task SaveDatabaseStateAsync(ClientState state)
    {
        await database.RunInTransactionAsync(connection =>
        {
            connection.InsertOrReplace(new StoredClientState
            {
                Key = CurrentStateKey,
                IdentityId = state.IdentityId,
                GroupJson = SerializeOptional(state.Group, ClientJson.Default.Group),
                SyncCursor = state.SyncCursor,
                PendingJson = SerializeOptional(state.Pending, ClientJson.Default.PendingViewing)
            });
            connection.DeleteAll<StoredViewing>();
            foreach (var viewing in state.Diary)
                connection.Insert(new StoredViewing
                {
                    Id = viewing.Id,
                    Json = JsonSerializer.Serialize(viewing, ClientJson.Default.Viewing)
                });
            connection.DeleteAll<StoredMovie>();
            foreach (var movie in state.Movies.Values)
                connection.Insert(new StoredMovie
                {
                    Id = movie.Id,
                    Json = JsonSerializer.Serialize(movie, ClientJson.Default.Movie)
                });
        });
    }

    private static string? SerializeOptional<T>(T? value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo) =>
        value is null ? null : JsonSerializer.Serialize(value, typeInfo);

    private static T? DeserializeOptional<T>(string? json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo) =>
        json is null ? default : DeserializeRequired(json, typeInfo);

    private static T DeserializeRequired<T>(string json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo) =>
        JsonSerializer.Deserialize(json, typeInfo)
        ?? throw new InvalidDataException("The local diary contains unreadable data. Keep your recovery code before resetting app data.");

    private sealed class StoredClientState
    {
        [PrimaryKey]
        public string Key { get; set; } = "";
        public string? IdentityId { get; set; }
        public string? GroupJson { get; set; }
        public string? SyncCursor { get; set; }
        public string? PendingJson { get; set; }
    }

    private sealed class StoredViewing
    {
        [PrimaryKey]
        public string Id { get; set; } = "";
        public string Json { get; set; } = "";
    }

    private sealed class StoredMovie
    {
        [PrimaryKey]
        public int Id { get; set; }
        public string Json { get; set; } = "";
    }
}
