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

    /// <summary>Applies one change to several circles' wishlists in a single transaction; every circle must still match its roster.</summary>
    public Task ChangeSharedWishlistsAsync(string identityId, IReadOnlyList<Group> groups, Func<Group, SharedWishlistData, SharedWishlistData> change) =>
        WriteAsync("shared-wishlists", db =>
        {
            foreach (var group in groups)
                ChangeShared(db, identityId, group, data => change(group, data), requireCurrentRoster: true, revision: null);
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
