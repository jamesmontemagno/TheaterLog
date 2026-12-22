using System.Globalization;

namespace TheaterLog.Client;

/// <summary>Local filtering and text for Discover's Circle Matches.</summary>
public static class CircleMatchPresentation
{
    /// <summary>Identity and circle access that loaded matches belong to; empty when matches are unavailable.</summary>
    public static string Scope(SessionState state) => state.CanEdit && state.Group is { } group
        ? $"{state.IdentityId}|{state.IsDemo}|{state.CircleRevision}|{DiaryMath.SharingSignature(group)}" : "";

    /// <summary>
    /// Hides movies with any local visit, including private and unsynced ones, before the server learns about them.
    /// </summary>
    public static IReadOnlyList<CircleMatch> Unlogged(IEnumerable<CircleMatch> matches, SessionState state)
    {
        var logged = state.Diary.Select(entry => entry.Value.MovieId).ToHashSet();
        logged.UnionWith(state.Outbox.Where(item => !item.IsDelete).Select(item => item.MovieId));
        return matches.Where(match => !logged.Contains(match.Movie.Id)).ToList();
    }

    public static string Stars(int halfStars) => (halfStars / 2.0).ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>For example "Priya ★5 · Sam ★4.5 +1 more".</summary>
    public static string Attribution(CircleMatch match, int shown = 2)
    {
        var text = string.Join(" · ", match.Ratings.Take(shown).Select(r => $"{r.DisplayName} \u2605{Stars(r.RatingHalfStars)}"));
        return match.Ratings.Count > shown ? $"{text} +{match.Ratings.Count - shown} more" : text;
    }

    public static string AccessibilityText(CircleMatch match) =>
        "Rated " + string.Join(", ", match.Ratings.Select(r => $"{Stars(r.RatingHalfStars)} stars by {r.DisplayName}"));
}
