using System.Globalization;
using System.Text.Json;

namespace TheaterLog;

public record WishlistMutation(string Fingerprint, WishlistState Result);
public record WishlistCleanup(string IdentityId, string GroupId, string MembershipId);

public sealed class WishlistService(IStore store, DirectoryService directory, IMovies movies, TimeProvider? clock = null)
{
    public static string Prefix(string groupId, string membershipId) => $"w_{groupId}_{membershipId}_";
    public static Write Retire(Membership member, string groupId) =>
        Write.Put($"wc_{member.IdentityId}_{member.MembershipId}", new WishlistCleanup(member.IdentityId, groupId, member.MembershipId));

    private async Task<GroupState> Authorize(string identityId, string groupId, string membershipId)
    {
        Security.Uuid(membershipId);
        var group = await directory.AuthorizeGroup(identityId, groupId);
        if (group.Members.Single(m => m.IdentityId == identityId).MembershipId != membershipId)
            throw ApiException.Conflict("Membership changed. Refresh the circle before sharing.");
        return group;
    }

    public async Task<WishlistState> Get(string identityId, string groupId, int movieId, string membershipId)
    {
        ValidateMovie(movieId);
        await Authorize(identityId, groupId, membershipId);
        var result = (await store.Get(identityId, Prefix(groupId, membershipId) + "s_" + Key(movieId)))?.As<WishlistState>();
        await Authorize(identityId, groupId, membershipId);
        return result ?? new(movieId, membershipId, false, null);
    }

    public async Task<WishlistState> Put(string identityId, string groupId, int movieId, PutWishlist input)
    {
        ValidateMovie(movieId);
        Security.Uuid(input.MutationId);
        if (input.ExpectedVersion is not null) Security.Uuid(input.ExpectedVersion);
        var prefix = Prefix(groupId, input.MembershipId);
        var fingerprint = JsonSerializer.Serialize(new { movieId, input }, Json.Options);
        var receiptKey = prefix + "m_" + input.MutationId;
        var key = prefix + "s_" + Key(movieId);
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var notificationGroup = await Authorize(identityId, groupId, input.MembershipId);
            var replay = (await store.Get(identityId, receiptKey))?.As<WishlistMutation>();
            if (replay is not null)
            {
                if (replay.Fingerprint != fingerprint) throw ApiException.Conflict("Mutation ID already used.");
                await Authorize(identityId, groupId, input.MembershipId);
                return replay.Result;
            }
            var row = await store.Get(identityId, key);
            if (row?.As<WishlistState>().Version != input.ExpectedVersion)
            {
                if (await store.Get(identityId, receiptKey) is not null) continue;
                throw ApiException.Conflict();
            }
            if (input.Shared) await movies.Get(movieId);
            // A tombstone and receipt share the same transaction. An old add can never undo a later removal.
            var result = new WishlistState(movieId, input.MembershipId, input.Shared, Security.Id());
            try
            {
                var writes = new List<Write>
                {
                    Write.Put(key, result, row?.ETag),
                    Write.Put(receiptKey, new WishlistMutation(fingerprint, result))
                };
                var indexKey = prefix + "a_" + Key(movieId);
                var activityKey = prefix + "n_" + Key(movieId);
                var activity = await store.Get(identityId, activityKey);
                if (input.Shared && row?.As<WishlistState>().Shared != true)
                {
                    writes.Add(Write.Put(activityKey, input.MutationId, activity?.ETag));
                    writes.Add(PushEvents.Enqueue(identityId, input.MutationId, notificationGroup, input.MembershipId,
                        "wishlist", Key(movieId), input.MutationId, (clock ?? TimeProvider.System).GetUtcNow()));
                }
                else if (!input.Shared && activity is not null) writes.Add(Write.Delete(activity));
                var index = await store.Get(identityId, indexKey);
                if (input.Shared) writes.Add(Write.Put(indexKey, result, index?.ETag));
                else if (index is not null) writes.Add(Write.Delete(index));
                // Serialize against identity deletion's disabled head, just like diary mutations.
                var head = await store.Get(identityId, "h");
                if (head?.As<Head>().Disabled == true) throw ApiException.Unauthorized();
                if (await store.Get(identityId, Fence(groupId, input.MembershipId)) is not null)
                    throw ApiException.Forbidden();
                writes.Add(Write.Put("h", head?.As<Head>() ?? new Head(0), head?.ETag));
                await store.Commit(identityId, writes);
            }
            catch (ApiException e) when (e.Status == 409) { continue; }
            await Authorize(identityId, groupId, input.MembershipId);
            return result;
        }
        throw ApiException.Conflict();
    }

    public async Task<Page<WishlistItem>> Page(string identityId, string groupId, string membershipId, string? cursor, int limit)
    {
        DiaryService.Limit(limit);
        var group = await Authorize(identityId, groupId, membershipId);
        var after = Cursor.Decode(cursor, $"wishlist:{groupId}:{membershipId}", "");
        if (after.Length > 0 && (after.Length != 10 || !int.TryParse(after, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0))
            throw ApiException.Bad("Invalid cursor.");
        var candidates = new System.Collections.Concurrent.ConcurrentBag<(Membership Member, WishlistState State)>();
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = 8 };
        await Parallel.ForEachAsync(group.Members, parallel, async (member, _) =>
        {
            var prefix = Prefix(groupId, member.MembershipId) + "a_";
            var rows = await store.Query(member.IdentityId, prefix + after + (after.Length > 0 ? "!" : ""), prefix + "~", limit + 1);
            foreach (var row in rows) candidates.Add((member, row.As<WishlistState>()));
        });
        var fresh = await Authorize(identityId, groupId, membershipId);
        var ids = candidates.Where(c => Live(fresh, c.Member)).Select(c => c.State.MovieId).Distinct().Order().Take(limit + 1).ToArray();
        var items = new WishlistItem[Math.Min(ids.Length, limit)];
        await Parallel.ForEachAsync(Enumerable.Range(0, items.Length), parallel, async (index, _) =>
        {
            var movieId = ids[index];
            // Point reads gather *all* attribution, including members whose first page ended before this movie.
            var members = new List<Member>();
            foreach (var member in fresh.Members)
                if ((await store.Get(member.IdentityId, Prefix(groupId, member.MembershipId) + "a_" + Key(movieId))) is not null)
                    members.Add(new(member.IdentityId, member.DisplayName));
            Movie movie;
            try { movie = await movies.Get(movieId); }
            catch (ApiException e) when (e.Status is 404 or 429 or 503)
            { movie = new(movieId, "Movie unavailable", "", null, null, null); }
            items[index] = new(movie, members);
        });
        var final = await Authorize(identityId, groupId, membershipId);
        // A roster change invalidates this response; clients refresh rather than caching stale attribution.
        if (!fresh.Members.SequenceEqual(final.Members)) throw ApiException.Conflict("Circle membership changed. Refresh the wishlist.");
        return new(items.Where(i => i.Members.Count > 0).ToArray(), ids.Length > limit
            ? Cursor.Encode($"wishlist:{groupId}:{membershipId}", Key(ids[limit - 1])) : null);
    }

    public async Task Cleanup()
    {
        foreach (var marker in await store.Query("directory", "wc_", "wc`", 20))
        {
            var job = marker.As<WishlistCleanup>();
            var prefix = Prefix(job.GroupId, job.MembershipId);
            try
            {
                var fenceKey = Fence(job.GroupId, job.MembershipId);
                var head = await store.Get(job.IdentityId, "h");
                if (head?.As<Head>().Disabled != true && await store.Get(job.IdentityId, fenceKey) is null)
                {
                    await store.Commit(job.IdentityId, [Write.Put(fenceKey, true),
                        Write.Put("h", head?.As<Head>() ?? new Head(0), head?.ETag)]);
                }
                var rows = await store.Query(job.IdentityId, prefix, prefix + "~", 100);
                if (rows.Count > 0) await store.Commit(job.IdentityId, rows.Select(Write.Delete).ToArray());
                else await store.Commit("directory", [Write.Delete(marker)]);
            }
            catch (ApiException e) when (e.Status == 409) { }
        }
    }

    private static bool Live(GroupState group, Membership member) =>
        group.Members.Any(m => m.IdentityId == member.IdentityId && m.MembershipId == member.MembershipId);
    private static string Key(int id) => id.ToString("D10", CultureInfo.InvariantCulture);
    private static string Fence(string groupId, string membershipId) => $"wf_{groupId}_{membershipId}";
    private static void ValidateMovie(int movieId)
    {
        if (movieId <= 0) throw ApiException.Bad("movieId must be positive.");
    }
}
