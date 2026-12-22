using SQLite;

namespace TheaterLog.Client;

public sealed partial class LocalStore
{
    public Task<SharedWishlistData> SharedWishlistAsync(string identityId, Group? group = null) => ReadAsync(db =>
        Account(db) is { Revoked: false } account && account.ActiveIdentityId == identityId
            ? ReadShared(db, identityId, group ?? Scope(db, identityId).Group) : new SharedWishlistData());

    public Task ChangeSharedWishlistAsync(string identityId, Group group, Func<SharedWishlistData, SharedWishlistData> change,
        bool requireCurrentRoster = false, long? revision = null) =>
        WriteAsync("shared-wishlist", db => ChangeShared(db, identityId, group, change, requireCurrentRoster, revision));

    /// <summary>Applies an exact selection against the displayed directory and the latest stored intents atomically.</summary>
    internal Task<bool> SetSharedWishlistSelectionAsync(string identityId, Movie movie, IReadOnlyList<Group> displayed,
        IReadOnlySet<string> selected, Func<Group, string> label) =>
        ReadWriteAsync("shared-wishlists", db =>
        {
            if (Account(db) is not { Revoked: false } account || account.ActiveIdentityId != identityId)
                throw new OperationCanceledException("The identity changed.");
            var groups = Scope(db, identityId).Directory.Groups;
            if (groups.Count != displayed.Count || groups.Any(g => !displayed.Any(d =>
                DiaryMath.SharingSignature(d) == DiaryMath.SharingSignature(g))))
                throw new InvalidOperationException("Your circles changed. Choose again.");

            var changed = false;
            foreach (var group in groups)
            {
                var data = ReadShared(db, identityId, group);
                var desired = selected.Contains(group.Id);
                if (data.KnownDesired(movie.Id) == desired) continue;
                if (data.Pending.Any(p => p.MovieId == movie.Id && p.Conflict))
                    throw new InvalidOperationException($"Sharing with {label(group)} changed elsewhere. Retry the failed action first.");
                data.Pending.Add(new WishlistIntent(movie.Id, desired, Guid.NewGuid().ToString()));
                SaveShared(db, identityId, group, data);
                changed = true;
            }
            if (changed)
            {
                CacheMovie(db, identityId, movie, Now());
                PruneMovies(db, identityId);
            }
            return changed;
        });

    private static void ChangeShared(SQLiteConnection db, string identityId, Group group, Func<SharedWishlistData, SharedWishlistData> change,
        bool requireCurrentRoster, long? revision)
    {
        var account = Account(db);
        if (account.ActiveIdentityId != identityId || account.Revoked)
            throw new OperationCanceledException("The identity changed.");
        var directory = Scope(db, identityId).Directory;
        if (revision.HasValue && (directory.Revision != revision || directory.Selected != group.MembershipId))
            throw new OperationCanceledException("The selected circle changed.");
        var current = directory.Groups.FirstOrDefault(g => g.Id == group.Id);
        if (current?.Id != group.Id || current.MembershipId != group.MembershipId)
            throw new OperationCanceledException("Circle membership changed.");
        if (requireCurrentRoster && DiaryMath.SharingSignature(current) != DiaryMath.SharingSignature(group))
            throw new OperationCanceledException("The circle roster changed.");
        SaveShared(db, identityId, group, change(ReadShared(db, identityId, group)));
    }

    private static int PendingShares(SQLiteConnection db, string id) =>
        db.ExecuteScalar<int>("SELECT COALESCE(SUM(Pending), 0) FROM circle_wishlist WHERE IdentityId = ?", id);

    private static string WishlistKey(string id, Group group) => Key(id, group.Id + "/" + group.MembershipId);

    private static void SaveShared(SQLiteConnection db, string id, Group group, SharedWishlistData data) =>
        db.InsertOrReplace(new CircleWishlistRow { Key = WishlistKey(id, group), IdentityId = id, Pending = data.Pending.Count,
            Json = Json(data, ClientJson.Default.SharedWishlistData) });

    private static SharedWishlistData ReadShared(SQLiteConnection db, string id, Group? group) =>
        ReadShared(db, id, group, out _);

    private static SharedWishlistData ReadShared(SQLiteConnection db, string id, Group? group, out string? json)
    {
        json = group is null ? null : db.Find<CircleWishlistRow>(WishlistKey(id, group))?.Json;
        return json is not null ? Read(json, ClientJson.Default.SharedWishlistData)
            : new() { GroupId = group?.Id, MembershipId = group?.MembershipId };
    }
}

[Table("circle_wishlist")]
internal sealed class CircleWishlistRow
{
    [PrimaryKey] public string Key { get; set; } = "";
    [Indexed] public string IdentityId { get; set; } = "";
    public int Pending { get; set; }
    public string Json { get; set; } = "";
}

[Table("shared_wishlist")]
internal sealed class SharedWishlistRow
{
    [PrimaryKey] public string IdentityId { get; set; } = "";
    public string Json { get; set; } = "";
}
