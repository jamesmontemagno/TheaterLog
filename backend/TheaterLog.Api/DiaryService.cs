using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TheaterLog;

public sealed class DiaryService(IStore store, DirectoryService directory, TimeProvider clock, IMovies movies)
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
        if (input.ShareSetId is not null) Security.Uuid(input.ShareSetId);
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
        var current = (await store.Get(identityId, "v_" + id))?.As<Viewing>();
        if (current is null || current.MovieId != input.MovieId) await movies.Get(input.MovieId);
        return await Mutate(identityId, id, input.MutationId, input.ExpectedVersion, fingerprint, old =>
            new Viewing(id, input.MovieId, input.SeenDate.ToUniversalTime(), input.RatingHalfStars, input.Reaction,
                input.Review, input.Location, input.GroupId, input.MembershipId, Security.Id(), clock.GetUtcNow(), false, input.ShareSetId));
    }

    public async Task<Viewing> Delete(string identityId, string id, DeleteViewing input)
    {
        Security.Uuid(id);
        Security.Uuid(input.MutationId);
        if (string.IsNullOrWhiteSpace(input.ExpectedVersion)) throw ApiException.Bad("expectedVersion is required.");
        var fingerprint = Fingerprint("delete", id, input);
        var replay = await Replay(identityId, input.MutationId, fingerprint);
        if (replay is not null) return replay;
        var current = (await store.Get(identityId, "v_" + id))?.As<Viewing>() ?? throw ApiException.Missing();
        if (current.Deleted || current.Version != input.ExpectedVersion)
            return await Replay(identityId, input.MutationId, fingerprint) ?? throw ApiException.Conflict();
        var job = new ViewingDeletionJob(identityId, id, input.ExpectedVersion, input.MutationId);
        var key = DeletionJobKey(job);
        try { await store.Commit("directory", [Write.Put(key, job)]); }
        catch (ApiException e) when (e.Status == 409)
        {
            replay = await Replay(identityId, input.MutationId, fingerprint);
            if (replay is not null) return replay;
            if ((await store.Get("directory", key))?.As<ViewingDeletionJob>() != job) throw ApiException.Conflict();
        }
        var result = await DeleteCore(job);
        await ProcessDeletionJob(await store.Get("directory", key), 20);
        return result;
    }

    private Task<Viewing> DeleteCore(ViewingDeletionJob job) => Mutate(job.IdentityId, job.ViewingId, job.MutationId,
        job.ExpectedVersion, Fingerprint("delete", job.ViewingId, new DeleteViewing(job.ExpectedVersion, job.MutationId)),
        old => (old ?? throw ApiException.Missing()) with
        {
            Deleted = true, Review = null, Location = null, RatingHalfStars = null, Reaction = null,
            GroupId = null, MembershipId = null, Version = Security.Id(), UpdatedAt = clock.GetUtcNow()
        });

    public async Task CleanupDeletedViewings()
    {
        foreach (var row in await store.Query("directory", "q_", "q`", 20))
            await ProcessDeletionJob(row, 20);
    }

    private async Task ProcessDeletionJob(Stored? jobRow, int batches)
    {
        if (jobRow is null) return;
        var job = jobRow.As<ViewingDeletionJob>();
        var viewing = (await store.Get(job.IdentityId, "v_" + job.ViewingId))?.As<Viewing>();
        if (viewing is { Deleted: false } && viewing.Version == job.ExpectedVersion)
        {
            try { viewing = await DeleteCore(job); }
            catch (ApiException e) when (e.Status is 401 or 404 or 409)
            { viewing = (await store.Get(job.IdentityId, "v_" + job.ViewingId))?.As<Viewing>(); }
        }
        if (viewing is not { Deleted: true })
        {
            if (viewing?.Version == job.ExpectedVersion) return;
            await RemoveDeletionJob(jobRow);
            return;
        }
        var prefix = "a_" + job.ViewingId + "_";
        for (var batch = 0; batch < batches; batch++)
        {
            var references = await store.Query(job.IdentityId, prefix, prefix + "~", 30);
            if (references.Count == 0)
            {
                var reactions = await store.Query(job.IdentityId, ReactionPrefix(job.ViewingId), ReactionPrefix(job.ViewingId) + "~", 50);
                var comments = await store.Query(job.IdentityId, CommentPrefix(job.ViewingId), CommentPrefix(job.ViewingId) + "~", 50);
                if (reactions.Count + comments.Count == 0) { await RemoveDeletionJob(jobRow); return; }
                try { await store.Commit(job.IdentityId, reactions.Concat(comments).Select(Write.Delete).ToList()); }
                catch (ApiException e) when (e.Status == 409) { }
                continue;
            }
            var writes = new List<Write>();
            foreach (var row in references)
            {
                var reference = row.As<HistoryReference>();
                var eventRow = await store.Get(job.IdentityId, reference.EventKey);
                var mutationRow = await store.Get(job.IdentityId, reference.MutationKey);
                if (eventRow is not null) writes.Add(Write.Put(eventRow.Key, viewing, eventRow.ETag));
                if (mutationRow is not null)
                    writes.Add(Write.Put(mutationRow.Key, mutationRow.As<Mutation>() with { Result = viewing }, mutationRow.ETag));
                writes.Add(Write.Delete(row));
            }
            try { await store.Commit(job.IdentityId, writes); }
            catch (ApiException e) when (e.Status == 409) { }
        }
    }

    private async Task RemoveDeletionJob(Stored row)
    {
        try { await store.Commit("directory", [Write.Delete(row)]); }
        catch (ApiException e) when (e.Status == 409) { }
    }

    private static string DeletionJobKey(ViewingDeletionJob job) => "q_" + job.IdentityId + "_" + job.MutationId;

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
            GroupState? notificationGroup = null;
            if (old is null && updated.GroupId is not null)
            {
                notificationGroup = await directory.AuthorizeGroup(identityId, updated.GroupId);
                if (!notificationGroup.Members.Any(m => m.IdentityId == identityId && m.MembershipId == updated.MembershipId))
                    throw ApiException.Forbidden();
            }
            var sequence = checked(head.Sequence + 1);
            var writes = new List<Write>
            {
                Write.Put("h", new Head(sequence), headRow?.ETag),
                Write.Put("v_" + id, updated, row?.ETag),
                Write.Put(EventKey(sequence), updated),
                Write.Put("m_" + mutationId, new Mutation(fingerprint, updated)),
                Write.Put("a_" + id + "_" + sequence.ToString("D20", CultureInfo.InvariantCulture),
                    new HistoryReference(EventKey(sequence), "m_" + mutationId))
            };
            var diaryRow = await store.Get(identityId, "d_" + id);
            if (notificationGroup is not null)
                writes.Add(PushEvents.Enqueue(identityId, mutationId, notificationGroup, updated.MembershipId!,
                    "log", id, null, clock.GetUtcNow()));
            if (updated.Deleted) { if (diaryRow is not null) writes.Add(Write.Delete(diaryRow)); }
            else writes.Add(Write.Put("d_" + id, updated, diaryRow?.ETag));

            // Reactions and replies belong to one share incarnation; drop them when the log is deleted or its share target
            // changes. Both are bounded (one reaction per member, MaxPerLog replies) so they fit this transaction.
            if (old?.GroupId is not null && (updated.Deleted || updated.GroupId != old.GroupId || updated.MembershipId != old.MembershipId))
            {
                writes.AddRange((await store.Query(identityId, ReactionPrefix(id), ReactionPrefix(id) + "~", 50)).Select(Write.Delete));
                writes.AddRange((await store.Query(identityId, CommentPrefix(id), CommentPrefix(id) + "~", CommentLimits.MaxPerLog)).Select(Write.Delete));
            }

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
        var items = await RedactDeleted(identityId, page.Select(r => r.As<Viewing>()).ToArray());
        return new(items.Where(v => !v.Deleted).ToArray(),
            rows.Count > limit ? Cursor.Encode("diary:" + identityId, page[^1].Key) : null);
    }

    private async Task<Viewing[]> RedactDeleted(string identityId, Viewing[] items)
    {
        var current = new Dictionary<string, Viewing?>();
        for (var i = 0; i < items.Length; i++)
        {
            if (!current.TryGetValue(items[i].Id, out var latest))
            {
                latest = (await store.Get(identityId, "v_" + items[i].Id))?.As<Viewing>();
                current[items[i].Id] = latest;
            }
            if (latest?.Deleted == true) items[i] = latest;
        }
        return items;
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
        return new(await RedactDeleted(identityId, page.Select(r => r.As<Viewing>()).ToArray()),
            Cursor.Encode("sync:" + identityId, next.ToString(CultureInfo.InvariantCulture)), more);
    }

    private async Task<Viewing?> Replay(string identityId, string mutationId, string fingerprint)
    {
        var row = await store.Get(identityId, "m_" + mutationId);
        if (row is null) return null;
        var mutation = row.As<Mutation>();
        if (mutation.Fingerprint != fingerprint) throw ApiException.Conflict("mutationId has already been used for a different request.");
        var latest = (await store.Get(identityId, "v_" + mutation.Result.Id))?.As<Viewing>();
        return latest?.Deleted == true ? latest : mutation.Result;
    }
    private static string Fingerprint<T>(string operation, string id, T input) => Security.Hash(operation + ":" + id + ":" + JsonSerializer.Serialize(input, Json.Options));
    public static void Limit(int limit) { if (limit is < 1 or > 100) throw ApiException.Bad("limit must be between 1 and 100."); }
    public static string EventKey(long sequence) => "e_" + sequence.ToString("D20", CultureInfo.InvariantCulture);
    public static string SharePrefix(string groupId, string membershipId) => "s_" + groupId + "_" + membershipId + "_";
    public static string ReactionPrefix(string viewingId) => "k_" + viewingId + "_";
    public static string CommentPrefix(string viewingId) => "c_" + viewingId + "_";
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
