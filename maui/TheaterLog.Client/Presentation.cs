using System.Globalization;

namespace TheaterLog.Client;

public enum StatusKind { Demo, Revoked, MissingCredential, Offline, Attention, Syncing, Pending }

/// <summary>The single app-wide status line, in priority order. Null when there is nothing to report.</summary>
public sealed record StatusBanner(StatusKind Kind, string Text)
{
    public static StatusBanner? For(SessionState state)
    {
        if (state.IsDemo) return new(StatusKind.Demo, "Demo mode · sample data · resets on launch");
        switch (state.Status)
        {
            case AccountStatus.Revoked:
                return new(StatusKind.Revoked, "Credential revoked · diary kept on this device");
            case AccountStatus.MissingCredential:
                return new(StatusKind.MissingCredential, "Credential missing · diary kept on this device");
            case AccountStatus.Onboarding:
                return null;
        }
        if (!state.Sync.IsOnline) return new(StatusKind.Offline, "Offline · saved visits will sync when connected");
        if (state.AttentionCount > 0)
            return new(StatusKind.Attention, Changes(state.AttentionCount) + (state.AttentionCount == 1 ? " needs" : " need") + " your decision");
        if (state.PendingCount > 0)
            return state.Sync.IsSyncing
                ? new(StatusKind.Syncing, Changes(state.PendingCount) + " syncing")
                : new(StatusKind.Pending, Changes(state.PendingCount) + " saved on device");
        return null;
    }

    private static string Changes(int count) => count.ToString("N0", CultureInfo.CurrentCulture) + (count == 1 ? " change" : " changes");
}

public sealed record DiaryCounts(int Visits, int Films);

public sealed record DiaryYear(int Year, DiaryCounts Counts, IReadOnlyList<DiaryEntry> Entries);

public enum DiarySort { NewestSeen, OldestSeen, HighestRating, LowestRating, Favorites }

/// <summary>
/// The Favorites list: every favorited movie once, logged or not, by title. Unlike the diary's Favorites sort,
/// this browses unique movies rather than reordering visits.
/// </summary>
public static class FavoritesPresentation
{
    public static IReadOnlyList<Movie> Movies(SessionState state) => state.Favorites.Distinct()
        .Select(state.MovieOrPlaceholder)
        .OrderBy(m => m.IsPlaceholder())
        .ThenBy(m => m.Title, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(m => m.Id)
        .ToList();
}

public static class DiaryPresentation
{
    public static string SortTitle(DiarySort sort) => sort switch
    {
        DiarySort.NewestSeen => "Date seen: newest first",
        DiarySort.OldestSeen => "Date seen: oldest first",
        DiarySort.HighestRating => "Rating: highest first",
        DiarySort.LowestRating => "Rating: lowest first",
        DiarySort.Favorites => "Favorites first",
        _ => throw new ArgumentOutOfRangeException(nameof(sort))
    };

    public static IReadOnlyList<DiaryEntry> Sort(IEnumerable<DiaryEntry> diary, DiarySort sort,
        IReadOnlySet<int>? favorites = null)
    {
        var live = diary.Where(e => !e.Value.Deleted);
        IOrderedEnumerable<DiaryEntry> ordered = sort switch
        {
            DiarySort.NewestSeen => live.OrderByDescending(e => e.Value.SeenDate),
            DiarySort.OldestSeen => live.OrderBy(e => e.Value.SeenDate),
            DiarySort.HighestRating => live.OrderBy(e => DiaryMath.Stars(e.Value.RatingHalfStars) is null)
                .ThenByDescending(e => DiaryMath.Stars(e.Value.RatingHalfStars)).ThenByDescending(e => e.Value.SeenDate),
            DiarySort.LowestRating => live.OrderBy(e => DiaryMath.Stars(e.Value.RatingHalfStars) is null)
                .ThenBy(e => DiaryMath.Stars(e.Value.RatingHalfStars)).ThenByDescending(e => e.Value.SeenDate),
            DiarySort.Favorites => live.OrderByDescending(e => favorites?.Contains(e.Value.MovieId) == true)
                .ThenByDescending(e => e.Value.SeenDate).ThenByDescending(e => e.Value.UpdatedAt),
            _ => throw new ArgumentOutOfRangeException(nameof(sort))
        };
        return ordered.ThenBy(e => e.Id, StringComparer.Ordinal).ToList();
    }

    public static DiaryCounts Counts(IEnumerable<Viewing> viewings)
    {
        var live = viewings.Where(v => !v.Deleted).ToList();
        return new(live.Count, live.Select(v => v.MovieId).Distinct().Count());
    }

    /// <summary>Groups diary visits into calendar years and applies the selected order within each year.</summary>
    public static IReadOnlyList<DiaryYear> Years(IReadOnlyList<DiaryEntry> diary, TimeZoneInfo zone,
        DiarySort sort = DiarySort.NewestSeen, IReadOnlySet<int>? favorites = null) => diary
        .Where(e => !e.Value.Deleted)
        .GroupBy(e => TimeZoneInfo.ConvertTime(e.Value.SeenDate, zone).Year)
        .OrderBy(g => sort == DiarySort.OldestSeen ? g.Key : -g.Key)
        .Select(g => new DiaryYear(g.Key, Counts(g.Select(e => e.Value)),
            Sort(g, sort, favorites)))
        .ToList();

    /// <summary>
    /// The calendar date a visit was seen, in <paramref name="zone"/>; editors show and change only this date.
    /// </summary>
    public static DateOnly LocalDate(DateTimeOffset seen, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(seen, zone).DateTime);

    /// <summary>
    /// Converts an edited calendar date back to an instant. An unchanged date keeps the original instant so the
    /// diary order is stable; a new date is stored at local noon so it stays on that day across nearby time zones.
    /// </summary>
    public static DateTimeOffset SeenDateFor(DateOnly date, DateTimeOffset? original, TimeZoneInfo zone)
    {
        if (original is { } existing && LocalDate(existing, zone) == date) return existing;
        var noon = date.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Unspecified);
        return new DateTimeOffset(noon, zone.GetUtcOffset(noon));
    }
}

public static class MovieReleaseDate
{
    /// <summary>
    /// Keeps films with a valid <c>yyyy-MM-dd</c> release date no earlier than two weeks before today in
    /// <paramref name="zone"/>, matching the iOS Upcoming filter.
    /// </summary>
    public static IReadOnlyList<Movie> FilterCurrentAndUpcoming(IEnumerable<Movie> movies, DateTimeOffset now, TimeZoneInfo zone)
    {
        var cutoff = DiaryPresentation.LocalDate(now, zone).AddDays(-14);
        return movies.Where(m => DateOnly.TryParseExact(m.ReleaseDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) && date >= cutoff).ToList();
    }
}
