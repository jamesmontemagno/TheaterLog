using System.Globalization;

namespace TheaterLog.Client;

public enum WrappedKind { Diary, Circle }

/// <summary>One line on a Wrapped slide, optionally with the film's poster.</summary>
public sealed record WrappedRow(string Title, string Detail, Movie? Movie = null);

/// <summary>
/// One full-screen Wrapped story card: a small eyebrow, a big headline and caption, ranked rows and, for the busiest
/// month, the visits in each month (January first).
/// </summary>
public sealed record WrappedSlide(string Id, string Eyebrow, string Headline, string? Caption, IReadOnlyList<WrappedRow> Rows,
    IReadOnlyList<int>? Months = null)
{
    /// <summary>Everything on the card in reading order, for screen readers.</summary>
    public string Description => string.Join(". ", new[] { Eyebrow, Headline, Caption }
        .Concat(Rows.Select(r => $"{r.Title}, {r.Detail}")).Where(s => !string.IsNullOrWhiteSpace(s)));
}

/// <summary>
/// Year-in-review ("Wrapped") for the diary, computed on the device from local visits, and slides for both the diary and
/// a circle's server-computed summary. Wrapped season runs through December and January; January looks back.
/// </summary>
public static class WrappedPresentation
{
    public const int ArchiveStartYear = 2026;

    public static bool InSeason(DateTime localNow) => localNow.Month is 12 or 1;

    /// <summary>The year to show by default: the current year, or last year during January.</summary>
    public static int DefaultYear(DateTime localNow) =>
        Math.Max(ArchiveStartYear, localNow.Month == 1 ? localNow.Year - 1 : localNow.Year);

    /// <summary>The default year and every year with a diary visit, newest first.</summary>
    public static IReadOnlyList<int> DiaryYears(IEnumerable<DiaryEntry> diary, TimeZoneInfo zone, DateTime localNow)
    {
        var year = DefaultYear(localNow);
        return diary.Where(e => !e.Value.Deleted).Select(e => TimeZoneInfo.ConvertTime(e.Value.SeenDate, zone).Year)
            .Where(loggedYear => loggedYear >= ArchiveStartYear && loggedYear <= year)
            .Append(year).Distinct().OrderDescending().ToList();
    }

    /// <summary>The latest year with an eligible diary visit, or the default year when there is none.</summary>
    public static int DiaryStartYear(IEnumerable<DiaryEntry> diary, TimeZoneInfo zone, DateTime localNow)
    {
        var year = DefaultYear(localNow);
        var logged = diary.Where(e => !e.Value.Deleted).Select(e => TimeZoneInfo.ConvertTime(e.Value.SeenDate, zone).Year)
            .Where(loggedYear => loggedYear >= ArchiveStartYear).ToHashSet();
        return logged.Contains(year) ? year : logged.Where(loggedYear => loggedYear < year).DefaultIfEmpty(year).Max();
    }

    /// <summary>The archive from 2026 through the default year; circles may have visits from before you joined.</summary>
    public static IReadOnlyList<int> CircleYearChoices(DateTime localNow) =>
        Enumerable.Range(ArchiveStartYear, DefaultYear(localNow) - ArchiveStartYear + 1).Reverse().ToList();

    /// <summary>The UTC offset sent with a circle request; year boundaries use the offset on January 1.</summary>
    public static int OffsetMinutes(int year, TimeZoneInfo zone) =>
        (int)zone.GetUtcOffset(new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Unspecified)).TotalMinutes;

    /// <summary>Your diary's year: one visit per log (copies shared with several circles count once).</summary>
    public static Wrapped Diary(IEnumerable<DiaryEntry> diary, IReadOnlyDictionary<int, Movie> movies, int year, TimeZoneInfo zone) =>
        WrappedMath.Compute(year, zone, diary.Where(e => !e.Value.Deleted).Select(e => new WrappedVisit("me", "You", e.Id,
                e.Value.MovieId, e.Value.SeenDate, e.Value.RatingHalfStars, e.Value.Reaction, e.Value.Review, e.Value.Location,
                e.Value.UpdatedAt)),
            id => movies.TryGetValue(id, out var movie) ? movie : MoviePresentation.Placeholder(id), members: false);

    public static IReadOnlyList<WrappedSlide> Slides(Wrapped wrapped, WrappedKind kind, TimeZoneInfo zone, string? circleName = null,
        string? me = null)
    {
        var circle = kind == WrappedKind.Circle;
        var year = wrapped.Year.ToString(CultureInfo.InvariantCulture);
        if (wrapped.Visits == 0)
        {
            return [new("empty", circle ? $"{circleName} · {year}" : $"Your {year} in film", "No visits yet",
                circle ? $"Visits shared with this circle in {year} appear here." : "Log a movie and your year in review starts here.", [])];
        }
        var slides = new List<WrappedSlide>();
        var extra = wrapped.Minutes is { } minutes && minutes > 0
            ? minutes >= 60 ? $" · about {Count(minutes / 60, "hour", "hours")}" : $" · {Count(minutes, "minute", "minutes")}" : "";
        slides.Add(circle
            ? new("intro", $"{circleName} · {year}", Count(wrapped.Visits, "shared visit", "shared visits"),
                $"{Count(wrapped.Films, "film", "films")} · {Count(wrapped.Members.Count, "person", "people")} logged", [])
            : new("intro", $"Your {year} in film", Count(wrapped.Visits, "visit", "visits"),
                Count(wrapped.Films, "film", "films") + extra, []));

        var busiest = wrapped.Months.Select((count, index) => (count, index)).MaxBy(m => m.count);
        slides.Add(new("months", "Busiest month", CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(busiest.index + 1),
            Count(busiest.count, "visit", "visits"), [], wrapped.Months));

        var places = wrapped.Cinemas.Select(c => new WrappedRow(c.Name, Count(c.Count, "visit", "visits")))
            .Concat(wrapped.HomeWays.Select(h => new WrappedRow(h.Name, Count(h.Count, "visit", "visits") + " at home"))).ToList();
        var cinemaShare = (int)Math.Round(wrapped.CinemaVisits * 100.0 / wrapped.Visits, MidpointRounding.AwayFromZero);
        slides.Add(new("places", circle ? "Where the circle watched" : "Where you watched", $"{cinemaShare}% at the cinema",
            $"{Count(wrapped.CinemaVisits, "visit", "visits")} at the cinema · {wrapped.HomeVisits} at home", places));

        if (wrapped.TopRated.Count > 0)
        {
            var best = wrapped.TopRated[0];
            slides.Add(new("topRated", "Top rated", best.Movie.Title, Rating(best, circle),
                wrapped.TopRated.Select(f => new WrappedRow(f.Movie.Title, Rating(f, circle), f.Movie)).ToList()));
        }
        if (wrapped.MostWatched.Count > 0)
        {
            var top = wrapped.MostWatched[0];
            slides.Add(new("mostWatched", circle ? "Watched together" : "On repeat", top.Movie.Title, Watched(top, circle),
                wrapped.MostWatched.Select(f => new WrappedRow(f.Movie.Title, Watched(f, circle), f.Movie)).ToList()));
        }
        if (circle && wrapped.Members.Count > 0)
        {
            var lead = wrapped.Members[0];
            slides.Add(new("members", "Biggest moviegoers", Name(lead.IdentityId, lead.DisplayName, me),
                $"{Count(lead.Visits, "visit", "visits")} · {Count(lead.Films, "film", "films")}",
                wrapped.Members.Select(m => new WrappedRow(Name(m.IdentityId, m.DisplayName, me),
                    string.Join(" · ", new[]
                    {
                        Count(m.Visits, "visit", "visits"), Count(m.Films, "film", "films"),
                        m.AverageRating is { } avg ? $"★ {Stars(avg)} average" : null,
                        m.Favorite is { } favorite ? $"Favorite: {favorite.Title}" : null
                    }.OfType<string>()), m.Favorite)).ToList()));
        }
        if (wrapped.Genres is { Count: > 0 } genres)
        {
            slides.Add(new("genres", "Top genres", genres[0].Name, Count(genres[0].Count, "visit", "visits"),
                genres.Select(g => new WrappedRow(g.Name, Count(g.Count, "visit", "visits"))).ToList()));
        }
        if (Feelings(wrapped, circle) is { } feelings) slides.Add(feelings);
        if (circle && wrapped.EmojiReactions + wrapped.Replies > 0)
        {
            var rows = new List<WrappedRow>();
            if (wrapped.MostTalkedAbout is { } talked)
            {
                var whose = me is not null && talked.IdentityId == me ? "Your visit" : $"{talked.DisplayName}'s visit";
                rows.Add(new($"Most talked about: {talked.Movie.Title}", $"{whose} · {Count(talked.Reactions.Count, "reaction", "reactions")} · " +
                    Count(talked.Comments.Count, "reply", "replies"), talked.Movie));
            }
            slides.Add(new("chatter", "Circle chatter", Count(wrapped.EmojiReactions, "reaction", "reactions"),
                Count(wrapped.Replies, "reply", "replies"), rows));
        }
        if (wrapped.First is { } first)
        {
            var rows = new List<WrappedRow> { Moment("First", first, zone, circle) };
            if (wrapped.Latest is { } latest && (latest.SeenDate != first.SeenDate || latest.Movie.Id != first.Movie.Id))
                rows.Add(Moment("Latest", latest, zone, circle));
            slides.Add(new("moments", "First and latest", first.Movie.Title, $"Opened the year on {Day(first.SeenDate, zone)}", rows));
        }
        slides.Add(new("outro", "That's a wrap", $"Here's to {wrapped.Year + 1}",
            circle ? $"Thanks for sharing the big screen with {circleName}." : "Keep logging every visit, at home or at the cinema.", []));
        return slides;
    }

    public static string ReactionEmoji(string reaction) => reaction switch
    {
        "amazing" => "🤩",
        "liked" => "😊",
        "fine" => "😐",
        "disliked" => "🙁",
        _ => ""
    };

    private static WrappedSlide? Feelings(Wrapped wrapped, bool circle)
    {
        var rows = new List<WrappedRow>();
        if (wrapped.AverageRating is { } average)
            rows.Add(new("Average rating", $"★ {Stars(average)} across {Count(wrapped.RatedVisits, "rated visit", "rated visits")}"));
        if (wrapped.Reviews > 0) rows.Add(new("Reviews written", wrapped.Reviews.ToString("N0", CultureInfo.CurrentCulture)));
        var top = wrapped.Reactions.FirstOrDefault();
        rows.AddRange(wrapped.Reactions.Skip(1).Select(r => new WrappedRow(Reaction(r.Name), Count(r.Count, "visit", "visits"))));
        if (top is not null)
            return new("feelings", "How it felt", Reaction(top.Name),
                circle ? Count(top.Count, "visit", "visits") : $"{Count(top.Count, "visit", "visits")} felt this way", rows);
        if (rows.Count == 0) return null;
        return new("feelings", "How it felt", rows[0].Detail, rows[0].Title, rows.Skip(1).ToList());
    }

    private static string Reaction(string key) => $"{ReactionEmoji(key)} {DiaryMath.ReactionLabel(key)}".Trim();

    private static string Rating(WrappedFilm film, bool circle) => circle
        ? $"★ {Stars(film.AverageRating ?? 0)} average · {Count(film.Ratings, "rating", "ratings")}"
        : $"★ {Stars(film.AverageRating ?? 0)}" + (film.Visits > 1 ? $" · seen {film.Visits} times" : "");

    private static string Watched(WrappedFilm film, bool circle) => circle
        ? $"{Count(film.Viewers, "person", "people")} · {Count(film.Visits, "visit", "visits")}"
        : $"Seen {film.Visits} times";

    private static WrappedRow Moment(string label, WrappedMoment moment, TimeZoneInfo zone, bool circle) =>
        new(moment.Movie.Title, $"{label} · {Day(moment.SeenDate, zone)}" + (circle ? $" · {moment.DisplayName}" : ""), moment.Movie);

    private static string Name(string identityId, string displayName, string? me) => me is not null && identityId == me ? "You" : displayName;

    private static string Day(DateTimeOffset date, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(date, zone).ToString("MMM d", CultureInfo.CurrentCulture);

    private static string Stars(double stars) => Math.Round(stars, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.CurrentCulture);

    private static string Count(int count, string one, string many) =>
        $"{count.ToString("N0", CultureInfo.CurrentCulture)} {(count == 1 ? one : many)}";
}
