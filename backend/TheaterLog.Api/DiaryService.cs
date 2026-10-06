using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TheaterLog;

public sealed class DiaryService(IStore store, DirectoryService directory, TimeProvider clock)
{
    public async Task<Viewing> Put(string identityId, string id, PutViewing input)
    {
        Security.Uuid(id);
        Security.Uuid(input.MutationId);
        if (input.MovieId <= 0 || input.SeenDate == default || input.SeenDate.Year < 1900 ||
            input.SeenDate > clock.GetUtcNow().AddDays(1)) throw ApiException.Bad("A valid movie and viewing date are required.");
        if (input.RatingHalfStars is < 1 or > 10) throw ApiException.Bad("Rating must be between 1 and 10 half-stars.");
        if (input.Reaction is not (null or "amazing" or "liked" or "fine" or "disliked")) throw ApiException.Bad("Invalid reaction.");
        Security.Text(input.Review, 4000);
        Security.Text(input.Location, 160);
        if ((input.GroupId is null) != (input.MembershipId is null)) throw ApiException.Bad("Group and membership must both be provided or both omitted.");
        var fingerprint = Fingerprint("put", id, input);
        var replay = await Replay(identityId, input.MutationId, fingerprint);
        if (replay is not null) return replay;
        if (input.GroupId is not null)
        {
            Security.Uuid(input.MembershipId!);
            var group = await directory.AuthorizeGroup(identityId, input.GroupId);
            if (group.Members.Single(m => m.IdentityId == identityId).MembershipId != input.MembershipId)
                throw ApiException.Conflict("Membership changed. Refresh the group before sharing.");
        }
        return await Mutate(identityId, id, input.MutationId, input.ExpectedVersion, fingerprint, old =>
            new Viewing(id, input.MovieId, input.SeenDate.ToUniversalTime(), input.RatingHalfStars, input.Reaction,
                input.Review, input.Location, input.GroupId, input.MembershipId, Security.Id(), clock.GetUtcNow(), false));
    }

    public async Task<Viewing> Delete(string identityId, string id, DeleteViewing input)
    {
        Security.Uuid(id);
        Security.Uuid(input.MutationId);
        if (string.IsNullOrWhiteSpace(input.ExpectedVersion)) throw ApiException.Bad("expectedVersion is required.");
        return await Mutate(identityId, id, input.MutationId, input.ExpectedVersion, Fingerprint("delete", id, input),
            old => (old ?? throw ApiException.Missing()) with
            {
                Deleted = true, Review = null, Location = null, RatingHalfStars = null, Reaction = null,
                GroupId = null, MembershipId = null, Version = Security.Id(), UpdatedAt = clock.GetUtcNow()
            });
    }

    private async Task<Viewing> Mutate(string identityId, string id, string mutationId, string? expectedVersion,
        string fingerprint, Func<Viewing?, Viewing> change)
    {
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var replay = await Replay(identityId, mutationId, fingerprint);
            if (replay is not null) return replay;
            var headRow = await store.Get(identityId, "h");
            var head = headRow?.As<Head>() ?? new Head(0);
            if (head.Disabled) throw ApiException.Unauthorized();
            var row = await store.Get(identityId, "v_" + id);
            var old = row?.As<Viewing>();
            if (old?.Deleted == true || old?.Version != expectedVersion)
            {
                // A concurrent identical request may have committed after the first replay lookup.
                replay = await Replay(identityId, mutationId, fingerprint);
                if (replay is not null) return replay;
                throw ApiException.Conflict(old?.Deleted == true ? "Deleted viewings cannot be changed." : "The viewing version does not match.");
            }
            var updated = change(old);
            var sequence = checked(head.Sequence + 1);
            var writes = new List<Write>
            {
                Write.Put("h", new Head(sequence), headRow?.ETag),
                Write.Put("v_" + id, updated, row?.ETag),
                Write.Put(EventKey(sequence), updated),
                Write.Put("m_" + mutationId, new Mutation(fingerprint, updated))
            };
            var diaryRow = await store.Get(identityId, "d_" + id);
            if (updated.Deleted) { if (diaryRow is not null) writes.Add(Write.Delete(diaryRow)); }
            else writes.Add(Write.Put("d_" + id, updated, diaryRow?.ETag));

            var oldKeys = IndexKeys(identityId, old);
            var newKeys = IndexKeys(identityId, updated);
            foreach (var key in oldKeys.Union(newKeys))
            {
                var index = await store.Get(identityId, key);
                if (newKeys.Contains(key)) writes.Add(Write.Put(key, updated, index?.ETag));
                else if (index is not null) writes.Add(Write.Delete(index));
            }
            try { await store.Commit(identityId, writes); return updated; }
            catch (ApiException e) when (e.Status == 409) { }
        }
        throw ApiException.Conflict();
    }

    public async Task<Page<Viewing>> Diary(string identityId, string? cursor, int limit)
    {
        Limit(limit);
        var after = Cursor.Decode(cursor, "diary:" + identityId, "");
        if (after.Length > 0 && (!after.StartsWith("d_", StringComparison.Ordinal) || after.Length != 38)) throw ApiException.Bad("Invalid cursor.");
        var rows = await store.Query(identityId, after.Length == 0 ? "d_" : after + "!", "d`", limit + 1);
        var page = rows.Take(limit).ToArray();
        return new(page.Select(r => r.As<Viewing>()).ToArray(),
            rows.Count > limit ? Cursor.Encode("diary:" + identityId, page[^1].Key) : null);
    }

    public async Task<SyncPage> Sync(string identityId, string? cursor, int limit)
    {
        Limit(limit);
        var value = Cursor.Decode(cursor, "sync:" + identityId, "0");
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var after) || after < 0) throw ApiException.Bad("Invalid cursor.");
        var highwater = (await store.Get(identityId, "h"))?.As<Head>().Sequence ?? 0;
        if (after > highwater) throw ApiException.Bad("Cursor is ahead of this diary.");
        var rows = await store.Query(identityId, EventKey(after + 1), EventKey(highwater + 1), limit + 1);
        var page = rows.Take(limit).ToArray();
        var more = rows.Count > limit;
        var next = more ? long.Parse(page[^1].Key[2..], CultureInfo.InvariantCulture) : highwater;
        return new(page.Select(r => r.As<Viewing>()).ToArray(),
            Cursor.Encode("sync:" + identityId, next.ToString(CultureInfo.InvariantCulture)), more);
    }

    private async Task<Viewing?> Replay(string identityId, string mutationId, string fingerprint)
    {
        var row = await store.Get(identityId, "m_" + mutationId);
        if (row is null) return null;
        var mutation = row.As<Mutation>();
        if (mutation.Fingerprint != fingerprint) throw ApiException.Conflict("mutationId has already been used for a different request.");
        return mutation.Result;
    }
    private static string Fingerprint<T>(string operation, string id, T input) => Security.Hash(operation + ":" + id + ":" + JsonSerializer.Serialize(input, Json.Options));
    public static void Limit(int limit) { if (limit is < 1 or > 100) throw ApiException.Bad("limit must be between 1 and 100."); }
    public static string EventKey(long sequence) => "e_" + sequence.ToString("D20", CultureInfo.InvariantCulture);
    public static string SharePrefix(string groupId, string membershipId) => "s_" + groupId + "_" + membershipId + "_";
    public static string ActivityKey(string identityId, Viewing viewing) =>
        (DateTimeOffset.MaxValue.Ticks - viewing.UpdatedAt.UtcTicks).ToString("D19", CultureInfo.InvariantCulture) + "_" + viewing.Id + "_" + identityId;
    private static string ShareKey(string identityId, Viewing viewing) => SharePrefix(viewing.GroupId!, viewing.MembershipId!) + ActivityKey(identityId, viewing);
    public static string MoviePrefix(string kind, string groupId, string membershipId, int movieId) =>
        kind + "_" + groupId + "_" + membershipId + "_" + movieId.ToString("D10", CultureInfo.InvariantCulture) + "_";
    private static List<string> IndexKeys(string identityId, Viewing? viewing)
    {
        if (viewing?.GroupId is null || viewing.Deleted) return [];
        var keys = new List<string>
        {
            ShareKey(identityId, viewing),
            MoviePrefix("t", viewing.GroupId, viewing.MembershipId!, viewing.MovieId) + ActivityKey(identityId, viewing)
        };
        if (viewing.RatingHalfStars is not null)
            keys.Add(MoviePrefix("r", viewing.GroupId, viewing.MembershipId!, viewing.MovieId) +
                (DateTimeOffset.MaxValue.Ticks - viewing.SeenDate.UtcTicks).ToString("D19", CultureInfo.InvariantCulture) + "_" + ActivityKey(identityId, viewing));
        return keys;
    }
}

public static class Cursor
{
    public static string Encode(string scope, string key) => Security.Base64(Encoding.UTF8.GetBytes(scope + "|" + key));
    public static string Decode(string? cursor, string scope, string initial)
    {
        if (string.IsNullOrEmpty(cursor)) return initial;
        if (cursor.Length > 1024) throw ApiException.Bad("Invalid cursor.");
        try
        {
            var decoded = Encoding.UTF8.GetString(Security.Unbase64(cursor));
            if (!decoded.StartsWith(scope + "|", StringComparison.Ordinal)) throw ApiException.Bad("Invalid cursor.");
            return decoded[(scope.Length + 1)..];
        }
        catch (FormatException) { throw ApiException.Bad("Invalid cursor."); }
    }
}
