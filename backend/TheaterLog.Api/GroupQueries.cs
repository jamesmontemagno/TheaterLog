using System.Collections.Concurrent;
using System.Globalization;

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
        var candidates = new ConcurrentBag<(Membership Member, Viewing Viewing)>();
        await Parallel.ForEachAsync(group.Members, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (member, _) =>
        {
            var prefix = DiaryService.SharePrefix(groupId, member.MembershipId);
            var rows = await store.Query(member.IdentityId, prefix + after + (after.Length > 0 ? "!" : ""), prefix + "~", limit + 1);
            foreach (var row in rows) candidates.Add((member, row.As<Viewing>()));
        });
        // Recheck the live roster after storage reads, so removed/rejoined members cannot leak old shares.
        var fresh = await directory.AuthorizeGroup(identityId, groupId);
        var page = candidates.Where(c => fresh.Members.Any(m => m.IdentityId == c.Member.IdentityId && m.MembershipId == c.Member.MembershipId))
            .OrderBy(c => DiaryService.ActivityKey(c.Member.IdentityId, c.Viewing), StringComparer.Ordinal).Take(limit + 1).ToArray();
        var items = await MapPage(page.Take(limit).ToArray(), fresh.Members);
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
        var items = await MapPage(reviews.Where(r => Live(r.Member)).OrderByDescending(r => r.Viewing.UpdatedAt)
            .ThenBy(r => r.Viewing.Id).Take(100).ToArray(), fresh.Members);
        return new(values.Length == 0 ? null : values.Average(), seenMembers,
            fresh.Members.Where(m => seenMembers.All(s => s.IdentityId != m.IdentityId)).Select(m => new Member(m.IdentityId, m.DisplayName)).ToArray(), items);
    }

    /// <summary>
    /// Movies other live members rated 4+ stars on any visit currently shared with this circle, excluding every movie the
    /// caller has an active log for (private ones included). Reads each member's full <c>r_</c> rating index and the
    /// caller's <c>d_</c> diary in bounded batches, then pages by newest qualifying activity.
    /// </summary>
    public async Task<Page<CircleMatch>> Matches(string identityId, string groupId, string membershipId, string? cursor, int limit)
    {
        DiaryService.Limit(limit);
        Security.Uuid(membershipId);
        var group = await AuthorizeMembership(identityId, groupId, membershipId);
        var scope = $"matches:{groupId}:{membershipId}";
        var after = Cursor.Decode(cursor, scope, "");
        if (after.Length > 0 && (after.Length != 30 || after[19] != '_' || after.Where((c, i) => i != 19).Any(c => !char.IsAsciiDigit(c))))
            throw ApiException.Bad("Invalid cursor.");

        var candidates = new ConcurrentBag<(Membership Member, Viewing Viewing)>();
        var logged = new HashSet<int>();
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = 8 };
        await ReadAll(identityId, "d_", "d`", row => { var v = row.As<Viewing>(); if (!v.Deleted) logged.Add(v.MovieId); });
        await Parallel.ForEachAsync(group.Members.Where(m => m.IdentityId != identityId), parallel, async (member, _) =>
        {
            var prefix = "r_" + groupId + "_" + member.MembershipId + "_";
            await ReadAll(member.IdentityId, prefix, prefix + "~", row =>
            {
                var viewing = row.As<Viewing>();
                if (!viewing.Deleted && viewing.GroupId == groupId && viewing.MembershipId == member.MembershipId &&
                    viewing.RatingHalfStars >= CircleMatchRules.MinimumRatingHalfStars)
                    candidates.Add((member, viewing));
            });
        });
        // Recheck the live roster after storage reads, so removed/rejoined members cannot leak old shares.
        var fresh = await AuthorizeMembership(identityId, groupId, membershipId);
        var roster = fresh.Members.ToList();
        var ranked = candidates
            .Where(c => !logged.Contains(c.Viewing.MovieId) && roster.Any(m => m.IdentityId == c.Member.IdentityId && m.MembershipId == c.Member.MembershipId))
            .GroupBy(c => c.Viewing.MovieId)
            .Select(g =>
            {
                var latest = g.Max(c => c.Viewing.UpdatedAt);
                var ratings = g.GroupBy(c => c.Member.IdentityId)
                    .Select(m => (Member: m.First().Member, Rating: m.Max(c => c.Viewing.RatingHalfStars!.Value)))
                    .OrderByDescending(m => m.Rating).ThenBy(m => roster.FindIndex(r => r.IdentityId == m.Member.IdentityId))
                    .Select(m => new CircleMatchRating(m.Member.IdentityId, m.Member.DisplayName, m.Rating)).ToArray();
                return (Key: MatchKey(latest, g.Key), MovieId: g.Key, Latest: latest, Ratings: ratings);
            })
            .Where(m => string.CompareOrdinal(m.Key, after) > 0)
            .OrderBy(m => m.Key, StringComparer.Ordinal).Take(limit + 1).ToArray();
        var page = ranked.Take(limit).ToArray();
        var items = new CircleMatch[page.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, page.Length), parallel, async (index, _) =>
        {
            var match = page[index];
            items[index] = new(await MovieOrPlaceholder(match.MovieId), match.Ratings, match.Latest);
        });
        return new(items, ranked.Length > limit ? Cursor.Encode(scope, page[^1].Key) : null);
    }

    /// <summary>
    /// The circle's year in review: every visit live members currently share with the circle whose seen date falls in
    /// <paramref name="year"/> at the caller's UTC offset, plus the reactions and replies shown on those visits. Reads each
    /// member's full share index (and reaction/reply rows for members with visits that year) in bounded batches, rechecks
    /// the live roster, then fetches metadata only for the ranked films.
    /// </summary>
    public async Task<Wrapped> Wrapped(string identityId, string groupId, string membershipId, int year, int offsetMinutes)
    {
        Security.Uuid(membershipId);
        if (year is < WrappedMath.MinYear or > WrappedMath.MaxYear)
            throw ApiException.Bad($"year must be between {WrappedMath.MinYear} and {WrappedMath.MaxYear}.");
        if (offsetMinutes is < -840 or > 840) throw ApiException.Bad("offsetMinutes must be between -840 and 840.");
        var group = await AuthorizeMembership(identityId, groupId, membershipId);
        var offset = TimeSpan.FromMinutes(offsetMinutes);
        var from = new DateTimeOffset(year, 1, 1, 0, 0, 0, offset);
        var to = from.AddYears(1);
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = 8 };
        var shares = new ConcurrentBag<(Membership Member, Viewing Viewing)>();
        var reactions = new ConcurrentBag<(Membership Owner, string ViewingId, LogReaction Reaction)>();
        var replies = new ConcurrentBag<(Membership Owner, string ViewingId, LogComment Comment)>();
        await Parallel.ForEachAsync(group.Members, parallel, async (member, _) =>
        {
            var prefix = DiaryService.SharePrefix(groupId, member.MembershipId);
            var found = false;
            await ReadAll(member.IdentityId, prefix, prefix + "~", row =>
            {
                var viewing = row.As<Viewing>();
                if (viewing.Deleted || viewing.GroupId != groupId || viewing.MembershipId != member.MembershipId ||
                    viewing.SeenDate < from || viewing.SeenDate >= to) return;
                shares.Add((member, viewing));
                found = true;
            });
            if (!found) return;
            await ReadAll(member.IdentityId, "k_", "k`", row => reactions.Add((member, LogId(row.Key), row.As<LogReaction>())));
            await ReadAll(member.IdentityId, "c_", "c`", row => replies.Add((member, LogId(row.Key), row.As<LogComment>())));
        });
        // Recheck the live roster after storage reads, so removed/rejoined members cannot leak old shares.
        var fresh = await AuthorizeMembership(identityId, groupId, membershipId);
        var roster = fresh.Members.ToList();
        bool Live(Membership m) => roster.Any(r => r.IdentityId == m.IdentityId && r.MembershipId == m.MembershipId);
        string Name(string id) => roster.First(r => r.IdentityId == id).DisplayName;
        var live = shares.Where(s => Live(s.Member))
            .OrderBy(s => roster.FindIndex(r => r.IdentityId == s.Member.IdentityId)).ThenBy(s => s.Viewing.SeenDate)
            .ThenBy(s => s.Viewing.Id, StringComparer.Ordinal).ToList();
        var logs = live.ToDictionary(s => (s.Member.IdentityId, s.Viewing.Id), s => s.Viewing);

        var chatter = new Dictionary<(string Owner, string Log), (int Reactions, int Replies)>();
        foreach (var (owner, log, reaction) in reactions)
        {
            if (!logs.TryGetValue((owner.IdentityId, log), out var viewing) || reaction.ReactorIdentityId == owner.IdentityId ||
                reaction.GroupId != viewing.GroupId || reaction.OwnerMembershipId != viewing.MembershipId ||
                !ReactionKinds.All.Contains(reaction.Kind) ||
                !roster.Any(m => m.IdentityId == reaction.ReactorIdentityId && m.MembershipId == reaction.ReactorMembershipId)) continue;
            var count = chatter.GetValueOrDefault((owner.IdentityId, log));
            chatter[(owner.IdentityId, log)] = (count.Reactions + 1, count.Replies);
        }
        foreach (var (owner, log, reply) in replies)
        {
            if (!logs.TryGetValue((owner.IdentityId, log), out var viewing) || !Visible(reply, viewing, roster)) continue;
            var count = chatter.GetValueOrDefault((owner.IdentityId, log));
            chatter[(owner.IdentityId, log)] = (count.Reactions, count.Replies + 1);
        }
        var talked = chatter.OrderByDescending(c => c.Value.Reactions + c.Value.Replies).ThenByDescending(c => c.Value.Replies)
            .ThenByDescending(c => logs[c.Key].UpdatedAt).ThenBy(c => c.Key.Log, StringComparer.Ordinal)
            .Select(c => (KeyValuePair<(string Owner, string Log), (int Reactions, int Replies)>?)c).FirstOrDefault();

        var zone = TimeZoneInfo.CreateCustomTimeZone("wrapped", offset, "wrapped", "wrapped");
        var visits = live.Select(s => new WrappedVisit(s.Member.IdentityId, Name(s.Member.IdentityId), s.Viewing.Id, s.Viewing.MovieId,
            s.Viewing.SeenDate, s.Viewing.RatingHalfStars, s.Viewing.Reaction, s.Viewing.Review, s.Viewing.Location, s.Viewing.UpdatedAt)).ToList();
        var ranked = WrappedMath.Compute(year, zone, visits, Placeholder, members: true);
        var ids = WrappedMath.MovieIds(ranked).ToHashSet();
        if (talked is { } top) ids.Add(logs[top.Key].MovieId);
        var metadata = new ConcurrentDictionary<int, Movie>();
        await Parallel.ForEachAsync(ids, parallel, async (movieId, _) => metadata[movieId] = await MovieOrPlaceholder(movieId));
        Movie Lookup(int id) => metadata.TryGetValue(id, out var movie) ? movie : Placeholder(id);
        FeedItem? mostTalkedAbout = null;
        if (talked is { } item)
        {
            var owner = roster.First(r => r.IdentityId == item.Key.Owner);
            var viewing = logs[item.Key];
            mostTalkedAbout = await Map(owner, viewing, Lookup(viewing.MovieId), roster);
        }
        // Circle totals never include runtimes or genres: only the ranked films' metadata is fetched.
        return WrappedMath.Compute(year, zone, visits, Lookup, members: true) with
        {
            Minutes = null,
            Genres = null,
            EmojiReactions = chatter.Values.Sum(c => c.Reactions),
            Replies = chatter.Values.Sum(c => c.Replies),
            MostTalkedAbout = mostTalkedAbout
        };
    }

    /// <summary>The viewing ID in a <c>k_&lt;viewingId&gt;_…</c> or <c>c_&lt;viewingId&gt;_…</c> key; viewing IDs never contain '_'.</summary>
    private static string LogId(string key)
    {
        var rest = key[2..];
        var end = rest.IndexOf('_');
        return end < 0 ? rest : rest[..end];
    }

    private async Task<GroupState> AuthorizeMembership(string identityId, string groupId, string membershipId)
    {
        var group = await directory.AuthorizeGroup(identityId, groupId);
        if (group.Members.Single(m => m.IdentityId == identityId).MembershipId != membershipId)
            throw ApiException.Conflict("Membership changed. Refresh the circle.");
        return group;
    }

    private async Task ReadAll(string partition, string from, string to, Action<Stored> each)
    {
        var start = from;
        while (true)
        {
            var rows = await store.Query(partition, start, to, 1000);
            foreach (var row in rows) each(row);
            if (rows.Count < 1000) return;
            start = rows[^1].Key + "!";
        }
    }

    private static string MatchKey(DateTimeOffset latest, int movieId) =>
        (DateTimeOffset.MaxValue.Ticks - latest.UtcTicks).ToString("D19", CultureInfo.InvariantCulture) + "_" +
        movieId.ToString("D10", CultureInfo.InvariantCulture);

    private async Task<Movie> MovieOrPlaceholder(int movieId)
    {
        try { return await movies.Get(movieId); }
        catch (ApiException e) when (e.Status is 404 or 429 or 503) { return Placeholder(movieId); }
    }

    private static Movie Placeholder(int movieId) => new(movieId, "Movie unavailable", "", null, null, null);

    private async Task<FeedItem[]> MapPage((Membership Member, Viewing Viewing)[] page, IReadOnlyList<Membership> roster)
    {
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = 8 };
        var metadata = new ConcurrentDictionary<int, Movie>();
        await Parallel.ForEachAsync(page.Select(item => item.Viewing.MovieId).Distinct(), parallel, async (movieId, _) =>
        {
            Movie movie;
            try { movie = await movies.Get(movieId); }
            catch (ApiException e) when (e.Status is 404 or 429 or 503)
            { movie = new Movie(movieId, "Movie unavailable", "", null, null, null); }
            metadata[movieId] = movie;
        });
        var items = new FeedItem[page.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, page.Length), parallel, async (index, _) =>
        {
            var (member, viewing) = page[index];
            items[index] = await Map(member, viewing, metadata[viewing.MovieId], roster);
        });
        return items;
    }

    private async Task<FeedItem> Map(Membership member, Viewing viewing, Movie movie, IReadOnlyList<Membership> roster)
    {
        return new(viewing.Id, member.IdentityId, member.DisplayName, movie, viewing.SeenDate,
            viewing.RatingHalfStars, viewing.Reaction, viewing.Review, viewing.Location, viewing.UpdatedAt)
        {
            Reactions = await ReadReactions(member.IdentityId, viewing, roster),
            Comments = await ReadComments(member.IdentityId, viewing, roster)
        };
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
            else
            {
                var previous = existing?.As<LogReaction>();
                var alreadyReacted = previous is not null && previous.GroupId == groupId &&
                    previous.ReactorMembershipId == me.MembershipId && previous.OwnerMembershipId == owner.MembershipId;
                var now = clock.GetUtcNow();
                var instanceId = alreadyReacted ? previous?.InstanceId : Security.Id();
                writes.Add(Write.Put(key, new LogReaction(identityId, me.MembershipId, groupId, owner.MembershipId,
                    kind, now, instanceId), existing?.ETag));
                if (!alreadyReacted && instanceId is not null)
                    writes.Add(PushEvents.EnqueueReaction(owner, me, viewingId, instanceId, group, now));
            }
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

    /// <summary>Adds a reply to a shared log. Any current member, including the log's author, may reply; retries replay.</summary>
    public async Task<CommentsResult> Comment(string identityId, string groupId, string ownerId, string viewingId, string commentId, string? text)
    {
        Security.Uuid(ownerId);
        Security.Uuid(viewingId);
        Security.Uuid(commentId);
        var body = Security.Text(text, CommentLimits.MaxLength, required: true);
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var group = await directory.AuthorizeGroup(identityId, groupId);
            var me = group.Members.Single(m => m.IdentityId == identityId);
            var (row, viewing) = await SharedLog(group, groupId, ownerId, viewingId);
            var key = DiaryService.CommentPrefix(viewingId) + commentId;
            var prefix = DiaryService.CommentPrefix(viewingId);
            var existing = (await store.Get(ownerId, key))?.As<LogComment>();
            if (existing is not null)
            {
                if (existing.AuthorIdentityId != identityId || existing.Text != body)
                    throw ApiException.Conflict("commentId has already been used for a different reply.");
            }
            else
            {
                var liveCount = 0;
                var stale = new List<Stored>();
                var after = prefix;
                var retry = false;
                while (true)
                {
                    var page = await store.Query(ownerId, after, prefix + "~", 100);
                    if (page.Count == 0) break;
                    foreach (var reply in page)
                    {
                        if (Visible(reply.As<LogComment>(), viewing, group.Members))
                        {
                            if (++liveCount >= CommentLimits.MaxPerLog)
                                throw new ApiException(409, "comment_limit", $"A visit can have at most {CommentLimits.MaxPerLog} replies.");
                        }
                        else
                        {
                            stale.Add(reply);
                            if (stale.Count < 98) continue;
                            try { await store.Commit(ownerId, stale.Select(Write.Delete).ToList()); }
                            catch (ApiException e) when (e.Status == 409) { retry = true; break; }
                            stale.Clear();
                        }
                    }
                    if (retry || page.Count < 100) break;
                    after = page[^1].Key + "!";
                }
                if (retry) continue;
                // The unchanged viewing rewrite ties the reply to this shared version (see React) and serializes
                // concurrent replies, so the cap above holds.
                var writes = new List<Write>
                {
                    new(row.Key, row.Value, row.ETag),
                    Write.Put(key, new LogComment(commentId, identityId, me.MembershipId, groupId, viewing.MembershipId!, body, clock.GetUtcNow()))
                };
                writes.AddRange(stale.Select(Write.Delete));
                writes.Add(PushEvents.EnqueueReply(ownerId, identityId, viewingId, commentId,
                    group, me.MembershipId, clock.GetUtcNow()));
                try { await store.Commit(ownerId, writes); }
                catch (ApiException e) when (e.Status == 409) { continue; }
            }
            var fresh = await directory.AuthorizeGroup(identityId, groupId);
            return new(await ReadComments(ownerId, viewing, fresh.Members));
        }
        throw ApiException.Conflict();
    }

    /// <summary>Removes a reply. Its author or the log's author may delete it; deleting a missing reply succeeds.</summary>
    public async Task<CommentsResult> DeleteComment(string identityId, string groupId, string ownerId, string viewingId, string commentId)
    {
        Security.Uuid(ownerId);
        Security.Uuid(viewingId);
        Security.Uuid(commentId);
        var group = await directory.AuthorizeGroup(identityId, groupId);
        var (_, viewing) = await SharedLog(group, groupId, ownerId, viewingId);
        var row = await store.Get(ownerId, DiaryService.CommentPrefix(viewingId) + commentId);
        if (row is not null)
        {
            if (row.As<LogComment>().AuthorIdentityId != identityId && ownerId != identityId) throw ApiException.Forbidden();
            // Replies are immutable, so a conflict means a concurrent delete already removed it.
            try { await store.Commit(ownerId, [Write.Delete(row)]); }
            catch (ApiException e) when (e.Status == 409) { }
        }
        var fresh = await directory.AuthorizeGroup(identityId, groupId);
        return new(await ReadComments(ownerId, viewing, fresh.Members));
    }

    private async Task<(Stored Row, Viewing Viewing)> SharedLog(GroupState group, string groupId, string ownerId, string viewingId)
    {
        var owner = group.Members.FirstOrDefault(m => m.IdentityId == ownerId) ?? throw ApiException.Missing();
        var row = await store.Get(ownerId, "v_" + viewingId);
        var viewing = row?.As<Viewing>();
        if (row is null || viewing is null || viewing.Deleted || viewing.GroupId != groupId || viewing.MembershipId != owner.MembershipId)
            throw ApiException.Missing();
        return (row, viewing);
    }

    // Only replies from a live member incarnation, on the log's current share incarnation, are visible.
    private static bool Visible(LogComment comment, Viewing viewing, IReadOnlyList<Membership> roster) =>
        comment.GroupId == viewing.GroupId && comment.OwnerMembershipId == viewing.MembershipId &&
        roster.Any(m => m.IdentityId == comment.AuthorIdentityId && m.MembershipId == comment.AuthorMembershipId);

    private async Task<IReadOnlyList<FeedComment>> ReadComments(string ownerId, Viewing viewing, IReadOnlyList<Membership> roster)
    {
        var prefix = DiaryService.CommentPrefix(viewing.Id);
        var rows = new List<Stored>();
        var after = prefix;
        while (true)
        {
            var page = await store.Query(ownerId, after, prefix + "~", 100);
            rows.AddRange(page);
            if (page.Count < 100) break;
            after = page[^1].Key + "!";
        }
        return rows.Select(r => r.As<LogComment>()).Where(c => Visible(c, viewing, roster))
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id, StringComparer.Ordinal)
            .Select(c => new FeedComment(c.Id, c.AuthorIdentityId, roster.First(m => m.IdentityId == c.AuthorIdentityId).DisplayName, c.Text, c.CreatedAt))
            .ToArray();
    }

    /// <summary>
    /// Queued with every membership retirement (leave, removal, unshare-all, group or identity deletion). Replies the
    /// member wrote under that incarnation, and replies on the member's visits shared under it, can never show again,
    /// so a background sweep erases their text. Members who left earlier already had their own visits swept.
    /// </summary>
    public static Write RetireComments(Membership member, IEnumerable<Membership> roster) =>
        Write.Put($"cc_{member.IdentityId}_{member.MembershipId}", new CommentCleanup(member.IdentityId, member.MembershipId,
            roster.Select(m => m.IdentityId).Where(id => id != member.IdentityId).Prepend(member.IdentityId).ToArray()));

    public async Task CleanupComments()
    {
        foreach (var marker in await store.Query("directory", "cc_", "cc`", 20))
        {
            try
            {
                var next = await SweepComments(marker.As<CommentCleanup>(), 20);
                await store.Commit("directory", [next is null ? Write.Delete(marker) : Write.Put(marker.Key, next, marker.ETag)]);
            }
            catch (ApiException e) when (e.Status == 409) { }
        }
    }

    // Pages through each owner's c_ rows within a budget, saving progress on the marker so large partitions finish over runs.
    private async Task<CommentCleanup?> SweepComments(CommentCleanup job, int pages)
    {
        for (; pages > 0 && job.Owners.Length > 0; pages--)
        {
            var owner = job.Owners[0];
            var rows = await store.Query(owner, job.After ?? "c_", "c`", 100);
            var retired = rows.Where(r => Retired(r.As<LogComment>(), owner, job)).Select(Write.Delete).ToList();
            if (retired.Count > 0) await store.Commit(owner, retired);
            job = rows.Count < 100 ? job with { Owners = job.Owners[1..], After = null } : job with { After = rows[^1].Key + "!" };
        }
        return job.Owners.Length == 0 ? null : job;
    }

    private static bool Retired(LogComment comment, string ownerId, CommentCleanup job) =>
        (comment.AuthorIdentityId == job.IdentityId && comment.AuthorMembershipId == job.MembershipId) ||
        (ownerId == job.IdentityId && comment.OwnerMembershipId == job.MembershipId);
}
