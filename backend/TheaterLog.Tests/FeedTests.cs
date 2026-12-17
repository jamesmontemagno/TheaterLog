using System.Collections.Concurrent;
using TheaterLog;
using Xunit;

namespace TheaterLog.Tests;

public sealed class FeedTests
{
    [Fact]
    public async Task ParallelReadsAreBoundedAndPreservePaginationAndEnrichment()
    {
        var store = new ProbedStore(block: true);
        var movies = new ProbedMovies(block: true);
        var f = new Fixture(store, movies);
        var owner = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Cinema", "Owner");
        var logs = new List<(string OwnerId, Viewing Viewing)>();
        string? friendId = null;
        // Setup uses the same movie service; only block reads after the diary is populated.
        movies.Reads.Release();
        for (var member = 0; member < 10; member++)
        {
            var user = member == 0 ? owner : await f.Directory.CreateIdentity();
            var joined = member == 0 ? group : await f.Directory.JoinGroup(user.IdentityId, group.JoinCode!, $"Member {member}");
            if (member == 9) friendId = user.IdentityId;
            for (var visit = 0; visit < 5; visit++)
            {
                f.Clock.Now = f.Clock.Now.AddSeconds(1);
                var log = await f.Diary.Put(user.IdentityId, Security.Id(),
                    f.Input(joined) with { MovieId = member * 4 + visit % 4 + 1 });
                logs.Add((user.IdentityId, log));
            }
        }
        store.Enrichment.Release();
        var latest = logs[^1].Viewing;
        await f.Groups.React(owner.IdentityId, group.Id, friendId!, latest.Id, "heart");
        var reply = await f.Groups.Comment(owner.IdentityId, group.Id, friendId!, latest.Id, Security.Id(), "Great visit");

        store.Enrichment = new(block: true);
        movies.Reads = new(block: true);
        movies.Requests.Clear();
        var expected = logs.OrderBy(log => DiaryService.ActivityKey(log.OwnerId, log.Viewing), StringComparer.Ordinal).ToArray();
        var loading = f.Groups.Feed(owner.IdentityId, group.Id, null, 17);
        Page<FeedItem> first;
        try
        {
            await store.Shares.WaitUntilSaturated();
            store.Shares.Release();
            await movies.Reads.WaitUntilSaturated();
            movies.Reads.Release();
            await store.Enrichment.WaitUntilSaturated();
            store.Enrichment.Release();
            first = await loading.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            store.Shares.Release();
            movies.Reads.Release();
            store.Enrichment.Release();
        }

        Assert.Equal(8, store.Shares.Peak);
        Assert.Equal(8, movies.Reads.Peak);
        Assert.Equal(8, store.Enrichment.Peak);
        Assert.Equal(expected.Take(17).Select(log => log.Viewing.Id), first.Items.Select(item => item.Id));
        var selectedMovieIds = expected.Take(17).Select(log => log.Viewing.MovieId).Distinct().Order().ToArray();
        Assert.Equal(selectedMovieIds, movies.Requests.Order().ToArray());
        Assert.All(first.Items, item => Assert.Equal($"Movie {item.Movie.Id}", item.Movie.Title));
        Assert.Equal("heart", Assert.Single(first.Items[0].Reactions).Kind);
        Assert.Equal(reply.Comments, first.Items[0].Comments);
        Assert.NotNull(first.NextCursor);
        Assert.Equal(DiaryService.ActivityKey(expected[16].OwnerId, expected[16].Viewing),
            Cursor.Decode(first.NextCursor, "feed:" + group.Id, ""));

        var second = await f.Groups.Feed(owner.IdentityId, group.Id, first.NextCursor, 17);
        var third = await f.Groups.Feed(owner.IdentityId, group.Id, second.NextCursor, 17);
        Assert.NotNull(second.NextCursor);
        Assert.Null(third.NextCursor);
        Assert.Equal(expected.Select(log => log.Viewing.Id),
            first.Items.Concat(second.Items).Concat(third.Items).Select(item => item.Id));
    }

    [Fact]
    public async Task MembershipRecheckDropsCandidatesFromAnEarlierIncarnation()
    {
        var store = new ProbedStore();
        var movies = new ProbedMovies();
        var f = new Fixture(store, movies);
        var owner = await f.Directory.CreateIdentity();
        var friend = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Cinema", "Owner");
        var joined = await f.Directory.JoinGroup(friend.IdentityId, group.JoinCode!, "Friend");
        await f.Diary.Put(friend.IdentityId, Security.Id(), f.Input(joined));
        movies.Requests.Clear();
        store.AfterQuery = async (partition, from) =>
        {
            if (partition != friend.IdentityId || !from.StartsWith("s_", StringComparison.Ordinal)) return;
            await f.Directory.Leave(friend.IdentityId, group.Id);
            await f.Directory.JoinGroup(friend.IdentityId, group.JoinCode!, "Friend again");
        };

        var page = await f.Groups.Feed(owner.IdentityId, group.Id, null, 10);

        Assert.Empty(page.Items);
        Assert.Null(page.NextCursor);
        Assert.Empty(movies.Requests);
    }

    [Fact]
    public async Task UnexpectedMetadataErrorsStillFailTheRequest()
    {
        var movies = new ProbedMovies();
        var f = new Fixture(movies: movies);
        var owner = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(owner.IdentityId, "Cinema", "Owner");
        await f.Diary.Put(owner.IdentityId, Security.Id(), f.Input(group));
        movies.Error = 500;

        var error = await Assert.ThrowsAsync<ApiException>(() => f.Groups.Feed(owner.IdentityId, group.Id, null, 10));

        Assert.Equal(500, error.Status);
    }

    [Fact]
    public async Task MatchesListOneCardPerMovieRatedFourStarsByLiveMembersThatCallerHasNotLogged()
    {
        var f = new Fixture();
        var me = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(me.IdentityId, "Cinema", "Me");
        var sam = await f.Directory.CreateIdentity();
        var samGroup = await f.Directory.JoinGroup(sam.IdentityId, group.JoinCode!, "Sam");
        var jo = await f.Directory.CreateIdentity();
        var joGroup = await f.Directory.JoinGroup(jo.IdentityId, group.JoinCode!, "Jo");
        async Task<Viewing> Log(string who, Group? share, int movie, int? rating)
        {
            f.Clock.Now = f.Clock.Now.AddSeconds(1);
            return await f.Diary.Put(who, Security.Id(), f.Input(share, rating) with { MovieId = movie });
        }

        await Log(sam.IdentityId, samGroup, 1, 8);    // 4.0 qualifies, and is older than many later non-qualifying logs
        for (var i = 0; i < 120; i++) await Log(sam.IdentityId, samGroup, 1000 + i, 6);
        await Log(sam.IdentityId, samGroup, 2, 7);    // 3.5 does not qualify
        await Log(sam.IdentityId, samGroup, 3, null); // unrated does not qualify
        await Log(sam.IdentityId, null, 4, 10);       // private visits are never sources
        await Log(sam.IdentityId, samGroup, 5, 9);
        await Log(sam.IdentityId, samGroup, 5, 6);    // a later lower visit does not cancel the earlier 4.5
        await Log(jo.IdentityId, joGroup, 5, 10);
        await Log(jo.IdentityId, joGroup, 6, 10);
        await Log(me.IdentityId, null, 6, 2);         // the caller's private log still hides the match
        await Log(me.IdentityId, group, 7, 10);       // the caller's own ratings are not matches
        var unshared = await Log(jo.IdentityId, joGroup, 8, 10);
        f.Clock.Now = f.Clock.Now.AddSeconds(1);
        await f.Diary.Put(jo.IdentityId, unshared.Id, f.Input(null, 10, unshared.Version) with { MovieId = 8 });

        var page = await f.Groups.Matches(me.IdentityId, group.Id, group.MembershipId, null, 10);

        Assert.Equal([5, 1], page.Items.Select(m => m.Movie.Id));
        Assert.Null(page.NextCursor);
        var both = page.Items[0];
        Assert.Equal([(jo.IdentityId, 10), (sam.IdentityId, 9)], both.Ratings.Select(r => (r.IdentityId, r.RatingHalfStars)));
        Assert.Equal("Jo", both.Ratings[0].DisplayName);
        Assert.Equal("Movie 5", both.Movie.Title);

        // Deleting the caller's last log for a movie makes it eligible again.
        var mine = (await f.Diary.Diary(me.IdentityId, null, 100)).Items.Single(v => v.MovieId == 6);
        await f.Diary.Delete(me.IdentityId, mine.Id, new DeleteViewing(mine.Version, Security.Id()));
        Assert.Contains(6, (await f.Groups.Matches(me.IdentityId, group.Id, group.MembershipId, null, 10)).Items.Select(m => m.Movie.Id));

        // A departed member's shares stop counting, and a stale membership ID is rejected.
        await f.Directory.Leave(jo.IdentityId, group.Id);
        Assert.Equal([5, 1], (await f.Groups.Matches(me.IdentityId, group.Id, group.MembershipId, null, 10)).Items.Select(m => m.Movie.Id));
        Assert.Equal(409, (await Assert.ThrowsAsync<ApiException>(() =>
            f.Groups.Matches(me.IdentityId, group.Id, Security.Id(), null, 10))).Status);
    }

    [Fact]
    public async Task MatchPagesHaveNoGapsOrDuplicatesAndCursorsAreScopedToTheMembership()
    {
        var f = new Fixture();
        var me = await f.Directory.CreateIdentity();
        var group = await f.Directory.CreateGroup(me.IdentityId, "Cinema", "Me");
        var friend = await f.Directory.CreateIdentity();
        var joined = await f.Directory.JoinGroup(friend.IdentityId, group.JoinCode!, "Friend");
        for (var movie = 1; movie <= 7; movie++)
        {
            for (var visit = 0; visit < 2; visit++)
            {
                f.Clock.Now = f.Clock.Now.AddSeconds(1);
                await f.Diary.Put(friend.IdentityId, Security.Id(), f.Input(joined, 9) with { MovieId = movie });
            }
        }

        var ids = new List<int>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await f.Groups.Matches(me.IdentityId, group.Id, group.MembershipId, cursor, 3);
            ids.AddRange(page.Items.Select(m => m.Movie.Id));
            cursor = page.NextCursor;
            pages++;
        } while (cursor is not null);

        Assert.Equal([7, 6, 5, 4, 3, 2, 1], ids);
        Assert.Equal(3, pages);
        var first = await f.Groups.Matches(me.IdentityId, group.Id, group.MembershipId, null, 3);
        var other = await f.Directory.CreateIdentity();
        var otherGroup = await f.Directory.CreateGroup(other.IdentityId, "Other", "Other");
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() =>
            f.Groups.Matches(other.IdentityId, otherGroup.Id, otherGroup.MembershipId, first.NextCursor, 3))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<ApiException>(() =>
            f.Groups.Matches(me.IdentityId, group.Id, group.MembershipId, null, 101))).Status);
    }

    private sealed class ReadProbe
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource saturated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int active;
        private int peak;
        public int Peak => Volatile.Read(ref peak);

        public ReadProbe(bool block = false)
        {
            if (!block) Release();
        }

        public void Release() => release.TrySetResult();
        public Task WaitUntilSaturated() => saturated.Task.WaitAsync(TimeSpan.FromSeconds(10));

        public async Task<T> Run<T>(Func<Task<T>> read)
        {
            var count = Interlocked.Increment(ref active);
            int previous;
            do { previous = Volatile.Read(ref peak); }
            while (count > previous && Interlocked.CompareExchange(ref peak, count, previous) != previous);
            if (count >= 8) saturated.TrySetResult();
            try
            {
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return await read();
            }
            finally { Interlocked.Decrement(ref active); }
        }
    }

    private sealed class ProbedStore(bool block = false) : IStore
    {
        private readonly MemoryStore inner = new();
        public ReadProbe Shares { get; } = new(block);
        public ReadProbe Enrichment { get; set; } = new(block);
        public Func<string, string, Task>? AfterQuery { get; set; }

        public Task<Stored?> Get(string partition, string key) => inner.Get(partition, key);
        public Task Commit(string partition, IReadOnlyList<Write> writes) => inner.Commit(partition, writes);

        public Task<IReadOnlyList<Stored>> Query(string partition, string fromInclusive, string toExclusive, int limit)
        {
            var probe = fromInclusive.StartsWith("s_", StringComparison.Ordinal) ? Shares : Enrichment;
            return probe.Run(async () =>
            {
                var rows = await inner.Query(partition, fromInclusive, toExclusive, limit);
                if (AfterQuery is { } after) await after(partition, fromInclusive);
                return rows;
            });
        }
    }

    private sealed class ProbedMovies(bool block = false) : IMovies
    {
        public ReadProbe Reads { get; set; } = new(block);
        public ConcurrentQueue<int> Requests { get; } = new();
        public int? Error { get; set; }

        public Task<Movie> Get(int id) => Reads.Run(() =>
        {
            Requests.Enqueue(id);
            return Error is { } status
                ? Task.FromException<Movie>(new ApiException(status, "movie_error", "Movie lookup failed."))
                : Task.FromResult(new Movie(id, $"Movie {id}", "", null, null, null));
        });

        public Task<MovieDetails> Details(int id) => throw new NotSupportedException();
        public Task<MoviePage> Search(string query, int page) => throw new NotSupportedException();
        public Task<MoviePage> Upcoming(int page) => throw new NotSupportedException();
    }
}
