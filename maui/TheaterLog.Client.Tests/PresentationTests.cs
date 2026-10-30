namespace TheaterLog.Client.Tests;

public sealed class PresentationTests
{
    private static readonly TimeZoneInfo Pacific = TimeZoneInfo.CreateCustomTimeZone("Test/Pacific", TimeSpan.FromHours(-8), "Pacific", "Pacific");

    private static Viewing Viewing(string id, int movieId, DateTimeOffset seen, bool deleted = false) =>
        new(id, movieId, seen, null, null, null, null, null, null, "v1", seen, deleted);

    private static DiaryEntry Entry(string id, int movieId, DateTimeOffset seen) =>
        new(Viewing(id, movieId, seen), null, EntryStatus.Synced, null, null);

    [Fact]
    public void BannerFollowsTheIosPriorityOrder()
    {
        var active = SessionState.Empty with { Status = AccountStatus.Active, IdentityId = "a" };
        var queued = new OutboxItem("m", "v", 1, false, new PutViewing(1, TestData.Start, null, null, null, null, null, null, null, "m"),
            false, MutationStatus.Queued, 0, TestData.Start, TestData.Start, null, null, 1);
        var conflict = queued with { MutationId = "c", Status = MutationStatus.Conflict };

        Assert.Null(StatusBanner.For(active));
        Assert.Null(StatusBanner.For(SessionState.Empty));
        Assert.Equal("1 change saved on device", StatusBanner.For(active with { Outbox = [queued] })!.Text);
        Assert.Equal("2 changes syncing", StatusBanner.For(active with
        {
            Outbox = [queued, queued with { MutationId = "n" }],
            Sync = SyncStatus.Initial with { IsSyncing = true }
        })!.Text);
        var attention = active with { Outbox = [queued, conflict], Attention = [Entry("c", 1, TestData.Start)] };
        Assert.Equal(StatusKind.Attention, StatusBanner.For(attention)!.Kind);
        Assert.Equal("1 change needs your decision", StatusBanner.For(attention)!.Text);
        var offline = attention with { Sync = SyncStatus.Initial with { IsOnline = false } };
        Assert.Equal(StatusKind.Offline, StatusBanner.For(offline)!.Kind);
        Assert.Equal(StatusKind.Revoked, StatusBanner.For(offline with { Status = AccountStatus.Revoked })!.Kind);
        Assert.Equal(StatusKind.MissingCredential, StatusBanner.For(offline with { Status = AccountStatus.MissingCredential })!.Kind);
        Assert.Equal("Demo mode · sample data · resets on launch",
            StatusBanner.For(offline with { Status = AccountStatus.Revoked, IsDemo = true })!.Text);
    }

    [Fact]
    public void DiarySortsAllVisitsWithUnratedLastAndDeterministicTies()
    {
        DiaryEntry Visit(string id, int day, int? rating, bool deleted = false) =>
            new(Viewing(id, 1, TestData.Start.AddDays(day), deleted) with { RatingHalfStars = rating },
                null, EntryStatus.Pending, null, null);
        var diary = new[]
        {
            Visit("unrated", 6, null), Visit("low", 1, 1), Visit("high-old", 0, 10),
            Visit("b", 3, 10), Visit("a", 3, 10), Visit("zero", 5, 0), Visit("invalid", 4, 11),
            Visit("deleted", 7, 10, deleted: true)
        };

        Assert.Equal(["unrated", "zero", "invalid", "a", "b", "low", "high-old"],
            DiaryPresentation.Sort(diary, DiarySort.NewestSeen).Select(e => e.Id));
        Assert.Equal(["high-old", "low", "a", "b", "invalid", "zero", "unrated"],
            DiaryPresentation.Sort(diary, DiarySort.OldestSeen).Select(e => e.Id));
        Assert.Equal(["a", "b", "high-old", "low", "unrated", "zero", "invalid"],
            DiaryPresentation.Sort(diary, DiarySort.HighestRating).Select(e => e.Id));
        Assert.Equal(["low", "a", "b", "high-old", "unrated", "zero", "invalid"],
            DiaryPresentation.Sort(diary, DiarySort.LowestRating).Select(e => e.Id));
        Assert.Equal("unrated", diary[0].Id);
        Assert.All(Enum.GetValues<DiarySort>(), sort => Assert.Empty(DiaryPresentation.Sort([], sort)));
        Assert.All(Enum.GetValues<DiarySort>(), sort =>
            Assert.Empty(DiaryPresentation.Sort([Visit("deleted", 7, 10, deleted: true)], sort)));
    }

    [Fact]
    public void DiaryYearsUseLocalCalendarAndCountUniqueFilms()
    {
        var newYearsEveLocal = new DateTimeOffset(2026, 1, 1, 5, 0, 0, TimeSpan.Zero);
        var diary = new[]
        {
            Entry("a", 1, new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero)),
            Entry("b", 1, new DateTimeOffset(2026, 2, 1, 12, 0, 0, TimeSpan.Zero)),
            Entry("c", 2, newYearsEveLocal),
            Entry("d", 3, new DateTimeOffset(2025, 6, 1, 12, 0, 0, TimeSpan.Zero)),
        };

        var years = DiaryPresentation.Years(diary, Pacific);

        Assert.Equal([2026, 2025], years.Select(y => y.Year));
        Assert.Equal(new DiaryCounts(2, 1), years[0].Counts);
        Assert.Equal(new DiaryCounts(2, 2), years[1].Counts);
        Assert.Equal(["a", "b"], years[0].Entries.Select(e => e.Id));
        Assert.Equal(new DiaryCounts(4, 3), DiaryPresentation.Counts(diary.Select(e => e.Value)));
        Assert.Equal(new DiaryCounts(0, 0), DiaryPresentation.Counts([Viewing("x", 9, TestData.Start, deleted: true)]));
        var oldest = DiaryPresentation.Years(diary.Reverse().ToList(), Pacific, DiarySort.OldestSeen);
        Assert.Equal([2025, 2026], oldest.Select(y => y.Year));
        Assert.Equal(["d", "c"], oldest[0].Entries.Select(e => e.Id));
        Assert.Equal(["b", "a"], oldest[1].Entries.Select(e => e.Id));
        Assert.Equal(["a", "b"], DiaryPresentation.Years(diary.Reverse().ToList(), Pacific)[0].Entries.Select(e => e.Id));
    }

    [Fact]
    public void DiarySortsFavoritesAndRatingsBeforeUsingNewestVisitAsTieBreaker()
    {
        var first = new DiaryEntry(Viewing("a", 1, TestData.Start.AddDays(-1)) with { RatingHalfStars = 8 },
            null, EntryStatus.Synced, null, null);
        var favoriteRecent = new DiaryEntry(Viewing("b", 2, TestData.Start) with { RatingHalfStars = 6 },
            null, EntryStatus.Synced, null, null);
        var favoriteOlderRepeat = new DiaryEntry(Viewing("c", 2, TestData.Start.AddDays(-2)) with { RatingHalfStars = 10 },
            null, EntryStatus.Synced, null, null);
        var unrated = Entry("d", 3, TestData.Start.AddDays(1));
        var diary = new[] { first, favoriteOlderRepeat, unrated, favoriteRecent };
        var favorites = new HashSet<int> { 2 };

        var favoriteOrder = DiaryPresentation.Years(diary, TimeZoneInfo.Utc, DiarySort.Favorites, favorites);
        var ratingOrder = DiaryPresentation.Sort(diary, DiarySort.HighestRating);
        var dateOrder = DiaryPresentation.Years(diary, TimeZoneInfo.Utc).Single();

        Assert.Equal(["b", "c", "d", "a"], favoriteOrder.Single().Entries.Select(e => e.Id));
        Assert.Equal(["c", "a", "b", "d"], ratingOrder.Select(e => e.Id));
        Assert.Equal(["d", "b", "a", "c"], dateOrder.Entries.Select(e => e.Id));
    }

    [Fact]
    public void FavoritesPreserveYearGroupsAndFallBackToDateOrderWhenRemoved()
    {
        var diary = new[]
        {
            Entry("recent", 1, new DateTimeOffset(2026, 8, 1, 12, 0, 0, TimeSpan.Zero)),
            Entry("favorite", 2, new DateTimeOffset(2026, 2, 1, 12, 0, 0, TimeSpan.Zero)),
            Entry("older-favorite", 2, new DateTimeOffset(2025, 6, 1, 12, 0, 0, TimeSpan.Zero))
        };
        var years = DiaryPresentation.Years(diary, TimeZoneInfo.Utc, DiarySort.Favorites, new HashSet<int> { 2 });
        Assert.Equal([2026, 2025], years.Select(y => y.Year));
        Assert.Equal(["favorite", "recent"], years[0].Entries.Select(e => e.Id));
        Assert.Equal(["older-favorite"], years[1].Entries.Select(e => e.Id));
        Assert.Equal(["recent", "favorite"],
            DiaryPresentation.Years(diary, TimeZoneInfo.Utc, DiarySort.Favorites)[0].Entries.Select(e => e.Id));
        Assert.Equal(new DiaryCounts(3, 2), DiaryPresentation.Counts(diary.Select(e => e.Value)));
    }

    [Fact]
    public void FavoritesListShowsUniqueMoviesByTitleWithUncachedMoviesLast()
    {
        var state = SessionState.Empty with
        {
            Favorites = [3, 99, 1, 3],
            Movies = new Dictionary<int, Movie>
            {
                [1] = new(1, "Zodiac", "", null, null, null),
                [3] = new(3, "arrival", "", null, null, null),
                [4] = new(4, "Not a favorite", "", null, null, null)
            }
        };

        var movies = FavoritesPresentation.Movies(state);

        Assert.Equal([3, 1, 99], movies.Select(m => m.Id));
        Assert.True(movies[2].IsPlaceholder());
        Assert.Empty(FavoritesPresentation.Movies(SessionState.Empty));
    }

    [Fact]
    public void SeenDateKeepsTheOriginalInstantUntilTheDateChanges()
    {
        var original = new DateTimeOffset(2026, 5, 2, 3, 30, 0, TimeSpan.Zero);
        var localDay = DiaryPresentation.LocalDate(original, Pacific);

        Assert.Equal(new DateOnly(2026, 5, 1), localDay);
        Assert.Equal(original, DiaryPresentation.SeenDateFor(localDay, original, Pacific));

        var moved = DiaryPresentation.SeenDateFor(new DateOnly(2026, 4, 30), original, Pacific);
        Assert.Equal(new DateTimeOffset(2026, 4, 30, 12, 0, 0, TimeSpan.FromHours(-8)), moved);
        Assert.Equal(new DateOnly(2026, 4, 30), DiaryPresentation.LocalDate(moved, Pacific));
        Assert.Equal(new DateOnly(2026, 4, 30), DiaryPresentation.LocalDate(moved, TimeZoneInfo.Utc));
    }

    [Fact]
    public void UpcomingFilterMatchesIos()
    {
        var now = new DateTimeOffset(2026, 7, 16, 3, 0, 0, TimeSpan.Zero);
        Movie Film(int id, string? date) => new(id, "Film", "", date, null, null);
        var movies = new[]
        {
            Film(1, "2026-06-30"), Film(2, "2026-07-01"), Film(3, "2026-07-15"), Film(4, "2026-12-31"),
            Film(5, "2027-01-01"), Film(6, null), Film(7, "2026-7-20"), Film(8, "2026-02-30"), Film(9, "soon")
        };

        Assert.Equal([2, 3, 4, 5], MovieReleaseDate.FilterCurrentAndUpcoming(movies, now, Pacific).Select(m => m.Id));
    }
}
