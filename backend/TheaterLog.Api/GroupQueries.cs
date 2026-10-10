namespace TheaterLog;

public sealed class GroupQueries(IStore store, DirectoryService directory, IMovies movies)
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
        foreach (var item in page.Take(limit)) items.Add(await Map(item.Member, item.Viewing, metadata));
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
            items.Add(await Map(item.Member, item.Viewing, metadata));
        return new(values.Length == 0 ? null : values.Average(), seenMembers,
            fresh.Members.Where(m => seenMembers.All(s => s.IdentityId != m.IdentityId)).Select(m => new Member(m.IdentityId, m.DisplayName)).ToArray(), items);
    }

    private async Task<FeedItem> Map(Membership member, Viewing viewing, Dictionary<int, Movie> metadata)
    {
        if (!metadata.TryGetValue(viewing.MovieId, out var movie))
        {
            try { movie = await movies.Get(viewing.MovieId); }
            catch (ApiException e) when (e.Status is 404 or 429 or 503)
            { movie = new Movie(viewing.MovieId, "Movie unavailable", "", null, null, null); }
            metadata[viewing.MovieId] = movie;
        }
        return new(viewing.Id, member.IdentityId, member.DisplayName, movie, viewing.SeenDate,
            viewing.RatingHalfStars, viewing.Reaction, viewing.Review, viewing.Location, viewing.UpdatedAt);
    }
}
