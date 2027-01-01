namespace TheaterLog.Client.Tests;

public sealed class WrappedTests
{
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.CreateCustomTimeZone("wrapped-test", TimeSpan.FromHours(-5), "Test", "Test");

    [Fact]
    public void CircleCacheKeepsYearsOnlyForCurrentAccessScope()
    {
        var cache = new CircleWrappedCache();
        var first = WrappedPresentation.Diary([], new Dictionary<int, Movie>(), 2026, Eastern);
        var second = WrappedPresentation.Diary([], new Dictionary<int, Movie>(), 2025, Eastern);

        cache.Store("identity|circle-a", 2026, first);
        cache.Store("identity|circle-a", 2025, second);
        Assert.Same(first, cache.Get("identity|circle-a", 2026));
        Assert.Same(second, cache.Get("identity|circle-a", 2025));
        Assert.Null(cache.Get("identity|circle-b", 2026));
        Assert.Null(cache.Get("identity|circle-a", 2026));
        cache.Store("", 2026, first);
        Assert.Null(cache.Get("", 2026));
    }

    [Fact]
    public async Task DiaryWrappedUsesTheLocalYearAndBuildsDiarySlides()
    {
        await using var h = await Harness.CreateAsync();
        h.Clock.Advance(new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero) - h.Clock.GetUtcNow());
        var film = TestData.Film with { Runtime = 120, Genres = ["Drama"] };
        var second = TestData.SecondFilm with { Runtime = 95, Genres = ["Comedy", "drama"] };
        await h.Session.SaveViewingAsync(TestData.Visit(film) with
            { SeenDate = new(2026, 3, 1, 20, 0, 0, TimeSpan.Zero), RatingHalfStars = 10, Reaction = "amazing" });
        // December 31 at 10 PM locally is already January 1 in UTC: it still belongs to 2026.
        await h.Session.SaveViewingAsync(TestData.Visit(film, location: "At home · Streaming") with
            { SeenDate = new(2027, 1, 1, 3, 0, 0, TimeSpan.Zero) });
        await h.Session.SaveViewingAsync(TestData.Visit(second, review: null, rating: null, location: "Cinema") with
            { SeenDate = new(2026, 3, 9, 20, 0, 0, TimeSpan.Zero) });
        await h.Session.SaveViewingAsync(TestData.Visit(second) with { SeenDate = new(2027, 1, 1, 6, 0, 0, TimeSpan.Zero) });

        var wrapped = WrappedPresentation.Diary(h.State.Diary, h.State.Movies, 2026, Eastern);

        Assert.Equal(3, wrapped.Visits);
        Assert.Equal(2, wrapped.Films);
        Assert.Equal(2, wrapped.Months[2]);
        Assert.Equal(1, wrapped.Months[11]);
        Assert.Equal(335, wrapped.Minutes);
        Assert.Equal([new WrappedTally("Drama", 3), new WrappedTally("Comedy", 1)], wrapped.Genres);
        Assert.Equal((2, 1), (wrapped.CinemaVisits, wrapped.HomeVisits));
        Assert.Equal([new WrappedTally("Moonbeam Picture House", 1)], wrapped.Cinemas);
        Assert.Equal([new WrappedTally("Streaming", 1)], wrapped.HomeWays);
        Assert.Equal(film.Id, Assert.Single(wrapped.MostWatched).Movie.Id);
        Assert.Empty(wrapped.Members);
        Assert.Equal([2026], WrappedPresentation.DiaryYears(h.State.Diary, Eastern, new DateTime(2027, 1, 15)).Order());

        var slides = WrappedPresentation.Slides(wrapped, WrappedKind.Diary, Eastern);
        Assert.Equal(["intro", "months", "places", "topRated", "mostWatched", "genres", "feelings", "moments", "outro"],
            slides.Select(s => s.Id));
        Assert.Equal("3 visits", slides[0].Headline);
        Assert.Equal("2 films · about 5 hours", slides[0].Caption);
        Assert.Equal("67% at the cinema", slides[2].Headline);
        Assert.Contains("Streaming, 1 visit at home", slides[2].Description);
        Assert.Equal("Latest · Dec 31", slides[^2].Rows[^1].Detail);
    }

    [Fact]
    public void EmptyYearsAndSeasonUseJanuaryToLookBack()
    {
        var empty = WrappedPresentation.Diary([], new Dictionary<int, Movie>(), 2026, Eastern);
        Assert.Equal("empty", Assert.Single(WrappedPresentation.Slides(empty, WrappedKind.Diary, Eastern)).Id);
        Assert.True(WrappedPresentation.InSeason(new DateTime(2027, 1, 31)));
        Assert.False(WrappedPresentation.InSeason(new DateTime(2026, 11, 30)));
        Assert.Equal(2026, WrappedPresentation.DefaultYear(new DateTime(2027, 1, 2)));
        Assert.Equal(2027, WrappedPresentation.DefaultYear(new DateTime(2027, 12, 1)));
        Assert.Equal(2027, WrappedPresentation.DefaultYear(new DateTime(2028, 1, 2)));
        Assert.Equal([2027, 2026], WrappedPresentation.CircleYearChoices(new DateTime(2027, 12, 1)));
        Assert.Equal([2027, 2026], WrappedPresentation.CircleYearChoices(new DateTime(2028, 1, 2)));
        var oldYearViewing = new Viewing("old", 1, new DateTimeOffset(2024, 6, 1, 12, 0, 0, TimeSpan.Zero),
            null, null, null, null, null, null, "v1", new DateTimeOffset(2024, 6, 1, 12, 0, 0, TimeSpan.Zero), false);
        var old = new[] { new DiaryEntry(oldYearViewing, null, EntryStatus.Synced, null, null) };
        Assert.Equal([2026], WrappedPresentation.DiaryYears(old, Eastern, new DateTime(2027, 1, 2)));
        Assert.Equal(2026, WrappedPresentation.DiaryStartYear(old, Eastern, new DateTime(2027, 1, 2)));
        Assert.Equal(-300, WrappedPresentation.OffsetMinutes(2026, Eastern));
    }

    [Fact]
    public async Task DemoCircleWrappedSummarizesSharedVisitsAndNamesYou()
    {
        await using var session = await ClientSession.CreateDemoAsync(new ManualClock(TestData.Start), automaticSync: false);

        var wrapped = await session.CircleWrappedAsync(TestData.Start.Year, 0);

        Assert.Equal(TestData.Start.Year, wrapped.Year);
        Assert.True(wrapped.Visits > 0);
        Assert.Equal(wrapped.Visits, wrapped.Months.Sum());
        Assert.Equal(wrapped.Visits, wrapped.Members.Sum(m => m.Visits));
        Assert.Null(wrapped.Genres);
        var slides = WrappedPresentation.Slides(wrapped, WrappedKind.Circle, TimeZoneInfo.Utc, session.State.Group!.Name,
            session.State.IdentityId);
        Assert.Equal(["intro", "months", "places"], slides.Take(3).Select(s => s.Id));
        Assert.Equal("outro", slides[^1].Id);
        Assert.DoesNotContain(slides, s => s.Id == "genres");
        var members = Assert.Single(slides, s => s.Id == "members");
        Assert.Contains(members.Rows, r => r.Title == "You");
        Assert.DoesNotContain(members.Rows, r => r.Title == "Alex");
        await Assert.ThrowsAsync<ApiException>(() => session.CircleWrappedAsync(1800, 0));
    }
}
