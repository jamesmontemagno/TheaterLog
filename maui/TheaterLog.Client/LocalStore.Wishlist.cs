using SQLite;

namespace TheaterLog.Client;

public sealed partial class LocalStore
{
    public Task<SharedWishlistData> SharedWishlistAsync(string identityId) => ReadAsync(db =>
        ReadShared(db, identityId));

    public Task ClearSharedWishlistAsync(string identityId) => WriteAsync("clear-shared-wishlist",
        db => db.Delete<SharedWishlistRow>(identityId));

    public Task ChangeSharedWishlistAsync(string identityId, Group group, Func<SharedWishlistData, SharedWishlistData> change,
        bool requireCurrentRoster = false) =>
        WriteAsync("shared-wishlist", db =>
        {
            var account = Account(db);
            if (account.ActiveIdentityId != identityId || account.Revoked)
                throw new OperationCanceledException("The identity changed.");
            var current = Scope(db, identityId).Group;
            if (current?.Id != group.Id || current.MembershipId != group.MembershipId)
                throw new OperationCanceledException("Circle membership changed.");
            if (requireCurrentRoster && DiaryMath.SharingSignature(current) != DiaryMath.SharingSignature(group))
                throw new OperationCanceledException("The circle roster changed.");
            var data = ReadShared(db, identityId);
            if (data.GroupId != group.Id || data.MembershipId != group.MembershipId)
                data = new SharedWishlistData { GroupId = group.Id, MembershipId = group.MembershipId };
            db.InsertOrReplace(new SharedWishlistRow
            {
                IdentityId = identityId,
                Json = Json(change(data), ClientJson.Default.SharedWishlistData)
            });
        });

    private static SharedWishlistData ReadShared(SQLiteConnection db, string identityId) =>
        db.Find<SharedWishlistRow>(identityId) is { } row
            ? Read(row.Json, ClientJson.Default.SharedWishlistData) : new();
}

[Table("shared_wishlist")]
internal sealed class SharedWishlistRow
{
    [PrimaryKey] public string IdentityId { get; set; } = "";
    public string Json { get; set; } = "";
}
