using System.Text.Json.Serialization;
using SQLite;

namespace TheaterLog.Client;

// Keep the (bounded) ordered directory and device choice in the same transaction as cache invalidation.
public sealed record CircleDirectory(IReadOnlyList<Group> Groups, bool SupportsCircles, string? Selected,
    bool NeedsSelection, long Revision, Dictionary<string, string?> Cursors, string? AwaitingRotation = null,
    string? RetiredMembership = null)
{
    internal static CircleDirectory Empty => new([], false, null, false, 0, []);
    [JsonIgnore] public Group? Active => Groups.FirstOrDefault(g => g.MembershipId == Selected);
}

public sealed partial class LocalStore
{
    private static string FeedKey(string id, string signature, string owner, string item) =>
        Key(id, $"{signature.Length}:{signature}/{owner}/{item}");

    private static void UpgradeCircles(SQLiteConnection db)
    {
        foreach (var row in db.Table<ScopeRow>().ToList())
        {
            if (row.DirectoryJson is not null || row.GroupJson is null) continue;
            var group = Read(row.GroupJson, ClientJson.Default.Group);
            var directory = CircleDirectory.Empty with { Groups = [group], Selected = group.MembershipId };
            var id = row.IdentityId;
            foreach (var feed in db.Table<FeedRow>().Where(f => f.IdentityId == id).ToList())
            {
                var item = Read(feed.Json, ClientJson.Default.FeedItem);
                db.Delete(feed);
                feed.Key = FeedKey(id, feed.Signature, item.IdentityId, item.Id);
                db.Insert(feed);
                directory.Cursors[group.MembershipId] = row.FeedCursor;
            }
            if (db.Find<SharedWishlistRow>(id) is { } old)
            {
                var data = Read(old.Json, ClientJson.Default.SharedWishlistData);
                if (data.GroupId == group.Id && data.MembershipId == group.MembershipId)
                    SaveShared(db, id, group, data);
            }
            SaveDirectory(db, id, directory);
        }
        db.DeleteAll<SharedWishlistRow>();
    }

    private static void SaveDirectory(SQLiteConnection db, string id, CircleDirectory directory)
    {
        var row = db.Find<ScopeRow>(id) ?? new ScopeRow { IdentityId = id };
        row.DirectoryJson = Json(directory, ClientJson.Default.CircleDirectory);
        row.GroupJson = row.FeedCursor = null;
        db.InsertOrReplace(row);
    }

    internal Task SelectAsync(string id, Group target, long? expectedRevision) => WriteAsync("select-circle", db =>
    {
        var directory = Scope(db, id).Directory;
        if (Account(db).ActiveIdentityId != id || Account(db).Revoked ||
            expectedRevision is not null && directory.Revision != expectedRevision ||
            !directory.Groups.Any(g => g.Id == target.Id && g.MembershipId == target.MembershipId && g.Name == target.Name))
            throw new InvalidOperationException("The circle changed. Choose again.");
        if (directory.Selected == target.MembershipId) return;
        SaveDirectory(db, id, directory with { Selected = target.MembershipId, NeedsSelection = false,
            Revision = directory.Revision + 1, AwaitingRotation = null });
    });

    internal Task ReconcileAsync(Me me) => WriteAsync("adopt-group", db =>
    {
        IReadOnlyList<Group> groups = me.Groups ?? (me.Group is null ? [] : [me.Group]);
        var old = Scope(db, me.IdentityId).Directory;
        if (old.RetiredMembership is not null && groups.Any(g => g.MembershipId == old.RetiredMembership))
            throw new InvalidOperationException("Waiting for confirmation of your new membership. Retry sync.");
        var rotated = groups.FirstOrDefault(g => g.Id == old.AwaitingRotation);
        Reconcile(db, me.IdentityId, old, groups, me.Groups is not null, rotated?.MembershipId);
    });

    internal Task UpdateCircleAsync(string id, Group target, bool activate = false, bool remove = false, bool withdrawing = false) =>
        WriteAsync("update-circle", db =>
        {
            var old = Scope(db, id).Directory;
            var groups = old.Groups.ToList();
            var index = groups.FindIndex(g => g.Id == target.Id);
            if (!activate && (index < 0 || groups[index].MembershipId != target.MembershipId))
                throw new InvalidOperationException("Membership changed. Refresh your circles.");
            if (remove) groups.RemoveAt(index);
            else if (index < 0) groups.Add(target);
            else groups[index] = target;
            Reconcile(db, id, old, groups, old.SupportsCircles, activate ? target.MembershipId : null,
                withdrawing && old.Selected == target.MembershipId ? target.Id : null, withdrawing ? target.MembershipId : null);
        });

    private static void Reconcile(SQLiteConnection db, string id, CircleDirectory old, IReadOnlyList<Group> groups,
        bool supported, string? activate, string? awaitingRotation = null, string? retiredMembership = null)
    {
        if (groups.Count > 5 || groups.Any(g => g is null || string.IsNullOrWhiteSpace(g.Id) || string.IsNullOrWhiteSpace(g.MembershipId)) ||
            groups.DistinctBy(g => g.Id).Count() != groups.Count || groups.DistinctBy(g => g.MembershipId).Count() != groups.Count)
            throw new InvalidOperationException("Invalid circle directory. Retry sync.");

        var active = groups.FirstOrDefault(g => g.MembershipId == activate) ??
            groups.FirstOrDefault(g => g.Id == old.Active?.Id && g.MembershipId == old.Selected);
        var needsChoice = active is null && (old.NeedsSelection || old.Selected is not null || groups.Count > 1);
        if (!needsChoice && active is null && groups.Count == 1) active = groups[0];
        foreach (var previous in old.Groups)
        {
            var current = groups.FirstOrDefault(g => g.Id == previous.Id && g.MembershipId == previous.MembershipId);
            var signature = DiaryMath.SharingSignature(previous);
            if (DiaryMath.SharingSignature(current) == signature) continue;
            db.Execute("DELETE FROM feed WHERE IdentityId = ? AND Signature = ?", id, signature);
            old.Cursors.Remove(previous.MembershipId);
            if (current is null) db.Delete<CircleWishlistRow>(WishlistKey(id, previous));
            else SaveShared(db, id, current, ReadShared(db, id, current) with { Items = [], Cursor = null, Loaded = false });
        }
        foreach (var row in db.Table<OutboxRow>().Where(r => r.IdentityId == id && r.Status == "queued").ToList())
        {
            var item = ToItem(row);
            if (item.Shares(null) || groups.Any(item.Shares)) continue;
            row.Status = "blocked";
            row.Error = "Your circle membership changed. Keep this visit privately or discard the change.";
            db.Update(row);
        }
        var changed = DiaryMath.SharingSignature(active) != DiaryMath.SharingSignature(old.Active) || active?.Name != old.Active?.Name;
        SaveDirectory(db, id, new(groups, supported, active?.MembershipId, needsChoice,
            old.Revision + (changed ? 1 : 0), old.Cursors, awaitingRotation, retiredMembership));
    }
}
