namespace TheaterLog;

/// <summary>
/// A year in review for one diary or one circle. Ratings are in stars (half-stars divided by two). Lists are ranked
/// and bounded; <see cref="Members"/> is only filled for a circle.
/// </summary>
/// <param name="Months">Visits per month in the requested time zone, January first (always 12 entries).</param>
/// <param name="Cinemas">Named cinemas, most visits first. Unnamed cinema visits only count toward <see cref="CinemaVisits"/>.</param>
/// <param name="HomeWays">How people watched at home (for example Netflix or TV), most visits first.</param>
/// <param name="TopRated">Each person's best rating of a film, averaged across the people who rated it.</param>
/// <param name="MostWatched">Films with more than one visit, ranked by people, then visits.</param>
/// <param name="Reactions">The loggers' own reaction keys (amazing, liked, fine, disliked), most used first.</param>
/// <param name="Minutes">Known runtimes of every visit; null when none are known or for a circle.</param>
/// <param name="Genres">Genres across visits, most watched first; null for a circle.</param>
/// <param name="EmojiReactions">Circle only: emoji reactions currently shown on the year's visits.</param>
/// <param name="Replies">Circle only: replies currently shown on the year's visits.</param>
/// <param name="MostTalkedAbout">Circle only: the visit with the most reactions and replies.</param>
public record Wrapped(int Year, int Visits, int Films, IReadOnlyList<int> Months, int CinemaVisits, int HomeVisits,
    IReadOnlyList<WrappedTally> Cinemas, IReadOnlyList<WrappedTally> HomeWays, int RatedVisits, double? AverageRating,
    IReadOnlyList<WrappedFilm> TopRated, IReadOnlyList<WrappedFilm> MostWatched, IReadOnlyList<WrappedTally> Reactions,
    int Reviews, WrappedMoment? First, WrappedMoment? Latest, IReadOnlyList<WrappedMember> Members,
    int? Minutes = null, IReadOnlyList<WrappedTally>? Genres = null, int EmojiReactions = 0, int Replies = 0,
    FeedItem? MostTalkedAbout = null);

public record WrappedTally(string Name, int Count);

/// <param name="Viewers">Distinct people who logged the film.</param>
/// <param name="Ratings">People who rated it.</param>
public record WrappedFilm(Movie Movie, int Visits, int Viewers, int Ratings, double? AverageRating);

/// <param name="Favorite">Their highest-rated film of the year, if they rated any.</param>
public record WrappedMember(string IdentityId, string DisplayName, int Visits, int Films, double? AverageRating, Movie? Favorite);

public record WrappedMoment(Movie Movie, DateTimeOffset SeenDate, string DisplayName);

/// <summary>One logged visit counted by <see cref="WrappedMath.Compute"/>.</summary>
public record WrappedVisit(string PersonId, string PersonName, string ViewingId, int MovieId, DateTimeOffset SeenDate,
    int? RatingHalfStars, string? Reaction, string? Review, string? Location, DateTimeOffset UpdatedAt);

/// <summary>Builds a <see cref="Wrapped"/> summary. Shared by the backend (circles) and the .NET client (diaries).</summary>
public static class WrappedMath
{
    public const int TopCount = 5;
    public const int PlaceCount = 3;
    public const int MinYear = 1900;
    public const int MaxYear = 2200;
    private static readonly string[] ReactionOrder = ["amazing", "liked", "fine", "disliked"];

    /// <param name="zone">Decides which visits fall in <paramref name="year"/> and in which month.</param>
    /// <param name="movie">Metadata for a movie ID; runtimes and genres are totalled only when present.</param>
    /// <param name="members">True for a circle leaderboard. People are ranked by visits, films, then first appearance.</param>
    public static Wrapped Compute(int year, TimeZoneInfo zone, IEnumerable<WrappedVisit> visits, Func<int, Movie> movie, bool members)
    {
        var list = visits.Where(v => TimeZoneInfo.ConvertTime(v.SeenDate, zone).Year == year).ToList();
        var order = list.Select(v => v.PersonId).Distinct(StringComparer.Ordinal).Select((id, index) => (id, index))
            .ToDictionary(p => p.id, p => p.index, StringComparer.Ordinal);
        var months = new int[12];
        foreach (var visit in list) months[TimeZoneInfo.ConvertTime(visit.SeenDate, zone).Month - 1]++;

        var films = list.GroupBy(v => v.MovieId).Select(g =>
        {
            var best = g.Where(v => Rated(v.RatingHalfStars)).GroupBy(v => v.PersonId, StringComparer.Ordinal)
                .Select(p => p.Max(v => v.RatingHalfStars!.Value)).ToList();
            return (MovieId: g.Key, Visits: g.Count(), Viewers: g.Select(v => v.PersonId).Distinct(StringComparer.Ordinal).Count(),
                Ratings: best.Count, Average: best.Count == 0 ? (double?)null : best.Average() / 2.0, Latest: g.Max(v => v.SeenDate));
        }).ToList();
        WrappedFilm Film((int MovieId, int Visits, int Viewers, int Ratings, double? Average, DateTimeOffset Latest) f) =>
            new(movie(f.MovieId), f.Visits, f.Viewers, f.Ratings, f.Average);
        var topRated = films.Where(f => f.Average is not null).OrderByDescending(f => f.Average).ThenByDescending(f => f.Ratings)
            .ThenByDescending(f => f.Visits).ThenByDescending(f => f.Latest).ThenBy(f => f.MovieId).Take(TopCount).Select(Film).ToList();
        var mostWatched = films.Where(f => f.Visits > 1).OrderByDescending(f => f.Viewers).ThenByDescending(f => f.Visits)
            .ThenByDescending(f => f.Latest).ThenBy(f => f.MovieId).Take(TopCount).Select(Film).ToList();

        var people = !members ? [] : list.GroupBy(v => v.PersonId, StringComparer.Ordinal).Select(g =>
        {
            var rated = g.Where(v => Rated(v.RatingHalfStars)).ToList();
            var favorite = rated.GroupBy(v => v.MovieId)
                .Select(m => (MovieId: m.Key, Best: m.Max(v => v.RatingHalfStars!.Value), Latest: m.Max(v => v.SeenDate)))
                .OrderByDescending(m => m.Best).ThenByDescending(m => m.Latest).ThenBy(m => m.MovieId).Select(m => (int?)m.MovieId)
                .FirstOrDefault();
            return new WrappedMember(g.Key, g.Last().PersonName, g.Count(), g.Select(v => v.MovieId).Distinct().Count(),
                rated.Count == 0 ? null : rated.Average(v => v.RatingHalfStars!.Value) / 2.0,
                favorite is { } id ? movie(id) : null);
        }).OrderByDescending(m => m.Visits).ThenByDescending(m => m.Films).ThenBy(m => order[m.IdentityId]).ToList();

        // Tallies read visits oldest first, so a label's first spelling doesn't depend on the caller's order.
        var chronological = list.OrderBy(v => v.SeenDate).ThenBy(v => v.UpdatedAt).ThenBy(v => v.ViewingId, StringComparer.Ordinal).ToList();
        var home = chronological.Where(v => IsHome(v.Location)).ToList();
        var ratings = list.Where(v => Rated(v.RatingHalfStars)).Select(v => v.RatingHalfStars!.Value).ToList();
        WrappedMoment? Moment(WrappedVisit? v) => v is null ? null : new(movie(v.MovieId), v.SeenDate, v.PersonName);
        var runtimes = list.Select(v => movie(v.MovieId).Runtime).Where(r => r > 0).Select(r => r!.Value).ToList();
        var genres = Tally(chronological.SelectMany(v => movie(v.MovieId).Genres ?? []), TopCount);

        return new Wrapped(year, list.Count, films.Count, months, list.Count - home.Count, home.Count,
            Tally(chronological.Where(v => !IsHome(v.Location)).Select(v => v.Location?.Trim()).Where(NamedCinema).Select(l => l!), PlaceCount),
            Tally(home.Select(v => HomeDetail(v.Location)).OfType<string>(), PlaceCount),
            ratings.Count, ratings.Count == 0 ? null : ratings.Average() / 2.0, topRated, mostWatched,
            list.Where(v => !string.IsNullOrWhiteSpace(v.Reaction)).GroupBy(v => v.Reaction!, StringComparer.Ordinal)
                .Select(g => new WrappedTally(g.Key, g.Count())).OrderByDescending(t => t.Count)
                .ThenBy(t => Array.IndexOf(ReactionOrder, t.Name) is var i && i >= 0 ? i : ReactionOrder.Length)
                .ThenBy(t => t.Name, StringComparer.Ordinal).ToList(),
            list.Count(v => !string.IsNullOrWhiteSpace(v.Review)), Moment(chronological.FirstOrDefault()),
            Moment(chronological.LastOrDefault()), people, runtimes.Count == 0 ? null : runtimes.Sum(), genres);
    }

    /// <summary>Every movie referenced by the summary's rankings and moments.</summary>
    public static IReadOnlySet<int> MovieIds(Wrapped wrapped) => wrapped.TopRated.Concat(wrapped.MostWatched).Select(f => f.Movie.Id)
        .Concat(wrapped.Members.Select(m => m.Favorite?.Id).OfType<int>())
        .Concat(new[] { wrapped.First?.Movie.Id, wrapped.Latest?.Movie.Id }.OfType<int>())
        .ToHashSet();

    /// <summary>"At home", "Home" or "At home · detail", matching how both apps store home viewings.</summary>
    public static bool IsHome(string? location)
    {
        var trimmed = location?.Trim();
        return string.Equals(trimmed, "At home", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "Home", StringComparison.OrdinalIgnoreCase) || HomeDetail(location) is not null;
    }

    public static string? HomeDetail(string? location)
    {
        const string prefix = "At home · ";
        var trimmed = location?.Trim();
        if (trimmed is null || !trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var detail = trimmed[prefix.Length..].Trim();
        return detail.Length == 0 ? null : detail;
    }

    private static bool Rated(int? halfStars) => halfStars is >= 1 and <= 10;

    private static bool NamedCinema(string? location) =>
        !string.IsNullOrEmpty(location) && !string.Equals(location, "Cinema", StringComparison.OrdinalIgnoreCase);

    /// <summary>Case-insensitive counts, labeled with the earliest spelling; ties sort by name.</summary>
    private static List<WrappedTally> Tally(IEnumerable<string> names, int limit) => names
        .Select(n => n.Trim()).Where(n => n.Length > 0)
        .GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
        .Select(g => new WrappedTally(g.First(), g.Count()))
        .OrderByDescending(t => t.Count).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Take(limit).ToList();
}
