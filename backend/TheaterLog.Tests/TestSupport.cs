using TheaterLog;

namespace TheaterLog.Tests;

public sealed class MemoryStore : IStore
{
    private readonly Dictionary<(string Partition, string Key), Stored> rows = [];
    private readonly object gate = new();
    private int version;
    public Func<string, IReadOnlyList<Write>, Task>? BeforeCommit { get; set; }
    public Task<Stored?> Get(string partition, string key)
    {
        lock (gate) return Task.FromResult(rows.GetValueOrDefault((partition, key)));
    }
    public Task<IReadOnlyList<Stored>> Query(string partition, string fromInclusive, string toExclusive, int limit)
    {
        lock (gate) return Task.FromResult<IReadOnlyList<Stored>>(rows.Where(r => r.Key.Partition == partition &&
            StringComparer.Ordinal.Compare(r.Key.Key, fromInclusive) >= 0 && StringComparer.Ordinal.Compare(r.Key.Key, toExclusive) < 0)
            .OrderBy(r => r.Key.Key, StringComparer.Ordinal).Take(limit).Select(r => r.Value).ToArray());
    }
    public async Task Commit(string partition, IReadOnlyList<Write> writes)
    {
        if (BeforeCommit is not null) await BeforeCommit(partition, writes);
        lock (gate)
        {
            foreach (var write in writes)
            {
                var existing = rows.GetValueOrDefault((partition, write.Key));
                if (existing?.ETag != write.ETag) throw ApiException.Conflict();
            }
            foreach (var write in writes)
            {
                if (write.Value is null) rows.Remove((partition, write.Key));
                else rows[(partition, write.Key)] = new Stored(write.Key, write.Value, (++version).ToString());
            }
        }
    }
}

public sealed class FakeClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 20, 12, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}
public sealed class FakeMovies : IMovies
{
    public Task<MovieDetails> Details(int id) => throw new NotSupportedException();
    public Task<Movie> Get(int id) => Task.FromResult(new Movie(id, $"Movie {id}", "", "2025-01-01", null, null));
    public Task<MoviePage> Search(string query, int page) => Task.FromResult(new MoviePage([], page, false));
    public Task<MoviePage> Upcoming(int page) => Task.FromResult(new MoviePage([], page, false));
}

public sealed class Fixture
{
    public IStore Store { get; }
    public FakeClock Clock { get; } = new();
    public DirectoryService Directory { get; }
    public DiaryService Diary { get; }
    public GroupQueries Groups { get; }
    public Throttle Throttle { get; }
    public Fixture(IStore? store = null, IMovies? movies = null)
    {
        Store = store ?? new MemoryStore();
        Throttle = new(Store, Clock);
        Directory = new(Store, Throttle, new InviteCodes());
        movies ??= new FakeMovies();
        Diary = new(Store, Directory, Clock, movies);
        Groups = new(Store, Directory, movies, Clock);
    }
    public PutViewing Input(Group? group = null, int? rating = 8, string? version = null) =>
        new(42, Clock.Now.AddDays(-1), rating, "liked", "Good movie", "Home", group?.Id, group?.MembershipId, version, Security.Id());
}
