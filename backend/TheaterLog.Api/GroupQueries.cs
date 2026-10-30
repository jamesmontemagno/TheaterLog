namespace TheaterLog;

public sealed class GroupQueries(IStore store, DirectoryService directory, IMovies movies, TimeProvider clock)
{
    public async Task<Page<FeedItem>> Feed(string identityId, string groupId, string? cursor, int limit)
    {
        DiaryService.Limit(limit);
        var group = await directory.AuthorizeGroup(identityId, groupId);
        var after = Cursor.Decode(cursor, "feed:" + groupId, "");
        if (after.Length > 0 && (after.Length != 93 || after.Any(c => !char.IsAsciiHexDigit(c) && c != '_' && c != '-')))
            throw ApiException.Bad("Invalid cursor.");
        var candidates = new List<(Membership Member, Viewing Viewing)>();
        foreach (var member in group.Members)
        {
            var prefix = DiaryService.SharePrefix(groupId, member.MembershipId);
            var rows = await store.Query(member.IdentityId, prefix + after + (after.Length > 0 ? "!" : ""), prefix + "~", limit + 1);
            candidates.AddRange(rows.Select(r => (member, r.As<Viewing>())));
        }
        // Recheck the live roster after storage reads, so removed/rejoined members cannot leak old shares.
        var fresh = await directory.AuthorizeGroup(identityId, groupId);
        var page = candidates.Where(c => fresh.Members.Any(m => m.IdentityId == c.Member.IdentityId && m.MembershipId == c.Member.MembershipId))
            .OrderBy(c => DiaryService.ActivityKey(c.Member.IdentityId, c.Viewing), StringComparer.Ordinal).Take(limit + 1).ToArray();
        var items = new List<FeedItem>();
        var metadata = new Dictionary<int, Movie>();
        foreach (var item in page.Take(limit)) items.Add(await Map(item.Member, item.Viewing, metadata, fresh.Members));
        return new(items, page.Length > limit ? Cursor.Encode("feed:" + groupId,
            DiaryService.ActivityKey(page[limit - 1].Member.IdentityId, page[limit - 1].Viewing)) : null);
    }

    public async Task<MovieStats> Stats(string identityId, string groupId, int movieId)
    {
        if (movieId <= 0) throw ApiException.Bad("movieId must be positive.");
        var group = await directory.AuthorizeGroup(identityId, groupId);
        var seen = new List<Membership>();
        var ratings = new List<(Membership Member, int Rating)>();
        var reviews = new List<(Membership Member, Viewing Viewing)>();
        foreach (var member in group.Members)
        {
            var prefix = DiaryService.MoviePrefix("t", groupId, member.MembershipId, movieId);
            var rows = await store.Query(member.IdentityId, prefix, prefix + "~", 100);
            if (rows.Count > 0) seen.Add(member);
            reviews.AddRange(rows.Select(r => (member, r.As<Viewing>())));
            var ratingPrefix = DiaryService.MoviePrefix("r", groupId, member.MembershipId, movieId);
            var latest = (await store.Query(member.IdentityId, ratingPrefix, ratingPrefix + "~", 1)).FirstOrDefault();
            if (latest is not null) ratings.Add((member, latest.As<Viewing>().RatingHalfStars!.Value));
        }
        var fresh = await directory.AuthorizeGroup(identityId, groupId);
        bool Live(Membership m) => fresh.Members.Any(n => n.IdentityId == m.IdentityId && n.MembershipId == m.MembershipId);
        var seenMembers = seen.Where(Live).Select(m => new Member(m.IdentityId, m.DisplayName)).ToArray();
        var values = ratings.Where(r => Live(r.Member)).Select(r => r.Rating / 2.0).ToArray();
        var items = new List<FeedItem>();
        var metadata = new Dictionary<int, Movie>();
        foreach (var item in reviews.Where(r => Live(r.Member)).OrderByDescending(r => r.Viewing.UpdatedAt).ThenBy(r => r.Viewing.Id).Take(100))
            items.Add(await Map(item.Member, item.Viewing, metadata, fresh.Members));
        return new(values.Length == 0 ? null : values.Average(), seenMembers,
            fresh.Members.Where(m => seenMembers.All(s => s.IdentityId != m.IdentityId)).Select(m => new Member(m.IdentityId, m.DisplayName)).ToArray(), items);
    }

    private async Task<FeedItem> Map(Membership member, Viewing viewing, Dictionary<int, Movie> metadata, IReadOnlyList<Membership> roster)
    {
        if (!metadata.TryGetValue(viewing.MovieId, out var movie))
        {
            try { movie = await movies.Get(viewing.MovieId); }
            catch (ApiException e) when (e.Status is 404 or 429 or 503)
            { movie = new Movie(viewing.MovieId, "Movie unavailable", "", null, null, null); }
            metadata[viewing.MovieId] = movie;
        }
        return new(viewing.Id, member.IdentityId, member.DisplayName, movie, viewing.SeenDate,
            viewing.RatingHalfStars, viewing.Reaction, viewing.Review, viewing.Location, viewing.UpdatedAt)
        { Reactions = await ReadReactions(member.IdentityId, viewing, roster) };
    }

    public async Task<ReactionsResult> React(string identityId, string groupId, string ownerId, string viewingId, string? kind)
    {
        Security.Uuid(ownerId);
        Security.Uuid(viewingId);
        if (kind is not null && !ReactionKinds.All.Contains(kind)) throw ApiException.Bad("Invalid reaction.");
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var group = await directory.AuthorizeGroup(identityId, groupId);
            if (ownerId == identityId) throw ApiException.Forbidden();
            var me = group.Members.Single(m => m.IdentityId == identityId);
            var owner = group.Members.FirstOrDefault(m => m.IdentityId == ownerId) ?? throw ApiException.Missing();
            var row = await store.Get(ownerId, "v_" + viewingId);
            var viewing = row?.As<Viewing>();
            if (row is null || viewing is null || viewing.Deleted || viewing.GroupId != groupId || viewing.MembershipId != owner.MembershipId)
                throw ApiException.Missing();
            var key = DiaryService.ReactionPrefix(viewingId) + identityId;
            var existing = await store.Get(ownerId, key);
            // Rewriting the unchanged viewing with its ETag ties the reaction to this exact shared version, so it
            // cannot land after a concurrent unshare, delete, or identity purge of the owner's partition.
            var writes = new List<Write> { new(row.Key, row.Value, row.ETag) };
            if (kind is null) { if (existing is not null) writes.Add(Write.Delete(existing)); }
            else writes.Add(Write.Put(key, new LogReaction(identityId, me.MembershipId, groupId, owner.MembershipId, kind, clock.GetUtcNow()), existing?.ETag));
            if (writes.Count > 1)
            {
                try { await store.Commit(ownerId, writes); }
                catch (ApiException e) when (e.Status == 409) { continue; }
            }
            var fresh = await directory.AuthorizeGroup(identityId, groupId);
            return new(await ReadReactions(ownerId, viewing, fresh.Members));
        }
        throw ApiException.Conflict();
    }

    private async Task<IReadOnlyList<FeedReaction>> ReadReactions(string ownerId, Viewing viewing, IReadOnlyList<Membership> roster)
    {
        var prefix = DiaryService.ReactionPrefix(viewing.Id);
        var rows = await store.Query(ownerId, prefix, prefix + "~", 50);
        var reactions = new List<(DateTimeOffset At, FeedReaction Reaction)>();
        foreach (var reaction in rows.Select(r => r.As<LogReaction>()))
        {
            // Only reactions from a live incarnation, on the log's current share incarnation, are visible.
            var member = roster.FirstOrDefault(m => m.IdentityId == reaction.ReactorIdentityId && m.MembershipId == reaction.ReactorMembershipId);
            if (member is null || member.IdentityId == ownerId || reaction.GroupId != viewing.GroupId ||
                reaction.OwnerMembershipId != viewing.MembershipId || !ReactionKinds.All.Contains(reaction.Kind)) continue;
            reactions.Add((reaction.UpdatedAt, new FeedReaction(member.IdentityId, member.DisplayName, reaction.Kind)));
        }
        return reactions.OrderBy(r => r.At).ThenBy(r => r.Reaction.IdentityId, StringComparer.Ordinal).Select(r => r.Reaction).ToArray();
    }
}
