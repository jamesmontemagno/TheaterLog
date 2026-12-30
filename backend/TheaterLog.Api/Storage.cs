using Azure;
using Azure.Data.Tables;
using Azure.Identity;
using System.Text.Json;

namespace TheaterLog;

public record Stored(string Key, string Value, string ETag)
{
    public T As<T>() => JsonSerializer.Deserialize<T>(Value, Json.Options)!;
}
public record Write(string Key, string? Value, string? ETag)
{
    // Project on every replacement so analytics never needs credential hashes or reply text.
    internal bool AutomatedTest { get; init; }
    internal string? CommentAuthorId { get; init; }
    internal SharedIncarnations? Shared { get; init; }

    public static Write Put<T>(string key, T value, string? etag = null) => new(key, JsonSerializer.Serialize(value, Json.Options), etag)
    {
        AutomatedTest = value is IdentityState { AutomatedTest: true },
        CommentAuthorId = (value as LogComment)?.AuthorIdentityId,
        Shared = value switch
        {
            LogReaction r => new(r.ReactorMembershipId, r.GroupId, r.OwnerMembershipId),
            LogComment c => new(c.AuthorMembershipId, c.GroupId, c.OwnerMembershipId),
            _ => null
        }
    };
    public static Write Delete(Stored row) => new(row.Key, null, row.ETag);
}
/// <summary>The circle and membership incarnations a reaction or reply was written under.</summary>
internal record SharedIncarnations(string AuthorMembershipId, string GroupId, string OwnerMembershipId);
public interface IStore
{
    Task<Stored?> Get(string partition, string key);
    Task<IReadOnlyList<Stored>> Query(string partition, string fromInclusive, string toExclusive, int limit);
    Task Commit(string partition, IReadOnlyList<Write> writes);
}

public sealed class TableStore : IStore
{
    private readonly TableClient table;
    private readonly bool create;
    private readonly SemaphoreSlim initialization = new(1);
    private bool initialized;

    public TableStore()
    {
        var uri = Environment.GetEnvironmentVariable("TABLE_SERVICE_URI");
        var tableName = Environment.GetEnvironmentVariable("TABLE_NAME") ?? "TheaterLog";
        var connection = Environment.GetEnvironmentVariable("AzureWebJobsStorage");
        table = !string.IsNullOrWhiteSpace(uri)
            ? new TableClient(new Uri(uri), tableName, new DefaultAzureCredential())
            : new TableClient(connection ?? throw new InvalidOperationException("TABLE_SERVICE_URI or AzureWebJobsStorage is required."), tableName);
        create = Environment.GetEnvironmentVariable("TABLE_AUTO_CREATE") == "true" ||
                 (string.IsNullOrWhiteSpace(uri) && connection == "UseDevelopmentStorage=true");
    }

    public TableStore(TableClient client, bool autoCreate = false) { table = client; create = autoCreate; }
    private async Task Ensure()
    {
        if (initialized) return;
        await initialization.WaitAsync();
        try { if (!initialized) { if (create) await table.CreateIfNotExistsAsync(); initialized = true; } }
        finally { initialization.Release(); }
    }

    public async Task<Stored?> Get(string partition, string key)
    {
        await Ensure();
        var response = await table.GetEntityIfExistsAsync<TableEntity>(partition, key);
        return response.HasValue ? Convert(response.Value!) : null;
    }
    public async Task<IReadOnlyList<Stored>> Query(string partition, string fromInclusive, string toExclusive, int limit)
    {
        await Ensure();
        var filter = TableClient.CreateQueryFilter($"PartitionKey eq {partition} and RowKey ge {fromInclusive} and RowKey lt {toExclusive}");
        var result = new List<Stored>();
        await foreach (var row in table.QueryAsync<TableEntity>(filter, maxPerPage: Math.Min(limit, 1000)))
        {
            result.Add(Convert(row));
            if (result.Count == limit) break;
        }
        return result;
    }
    public async Task Commit(string partition, IReadOnlyList<Write> writes)
    {
        await Ensure();
        var actions = writes.Select(w =>
        {
            var row = new TableEntity(partition, w.Key);
            if (w.Value is not null) row["Json"] = w.Value;
            if (w.AutomatedTest) row["AutomatedTest"] = true;
            if (w.CommentAuthorId is not null) row["CommentAuthorId"] = w.CommentAuthorId;
            if (w.Shared is { } shared)
            {
                row["AuthorMembershipId"] = shared.AuthorMembershipId;
                row["GroupId"] = shared.GroupId;
                row["OwnerMembershipId"] = shared.OwnerMembershipId;
            }
            return new TableTransactionAction(w.Value is null ? TableTransactionActionType.Delete :
                w.ETag is null ? TableTransactionActionType.Add : TableTransactionActionType.UpdateReplace,
                row, w.ETag is null ? default : new ETag(w.ETag));
        });
        try { await table.SubmitTransactionAsync(actions); }
        catch (RequestFailedException e) when (e.Status is 409 or 412 or 404) { throw ApiException.Conflict(); }
    }
    private static Stored Convert(TableEntity row) => new(row.RowKey, row.GetString("Json"), row.ETag.ToString());
}
