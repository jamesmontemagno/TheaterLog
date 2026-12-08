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
