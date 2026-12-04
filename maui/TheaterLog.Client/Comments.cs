using System.Globalization;

namespace TheaterLog.Client;

/// <summary>Replies on shared visits, ready for display. Anyone in the circle may reply, including the visit's author.</summary>
public static class CommentPresentation
{
    /// <summary>How many of the newest replies a collapsed thread shows.</summary>
    public const int Collapsed = 3;

    /// <summary>The trimmed reply text the server will store, or null if it is empty or too long.</summary>
    public static string? Normalize(string? text)
    {
        var trimmed = text?.Trim() ?? "";
        return trimmed.Length is 0 or > CommentLimits.MaxLength ? null : trimmed;
    }

    public static string Author(FeedComment comment, string? me) => comment.IdentityId == me ? "You" : comment.DisplayName;

    /// <summary>A reply's author, and the author of the visit it replies to, may delete it.</summary>
    public static bool CanDelete(FeedItem item, FeedComment comment, string? me) =>
        me is not null && (comment.IdentityId == me || item.IdentityId == me);

    /// <summary>The whole thread when expanded or short, otherwise its newest <see cref="Collapsed"/> replies.</summary>
    public static IReadOnlyList<FeedComment> Visible(IReadOnlyList<FeedComment> comments, bool expanded) =>
        expanded || comments.Count <= Collapsed ? comments : comments.Skip(comments.Count - Collapsed).ToList();

    /// <summary>A compact age such as "now", "5m", "3h", "2d", or a date for older replies.</summary>
    public static string Age(DateTimeOffset at, DateTimeOffset now)
    {
        var elapsed = now - at;
        if (elapsed < TimeSpan.FromMinutes(1)) return "now";
        if (elapsed < TimeSpan.FromHours(1)) return $"{(int)elapsed.TotalMinutes}m";
        if (elapsed < TimeSpan.FromDays(1)) return $"{(int)elapsed.TotalHours}h";
        if (elapsed < TimeSpan.FromDays(7)) return $"{(int)elapsed.TotalDays}d";
        var local = at.ToLocalTime();
        return local.ToString(local.Year == now.ToLocalTime().Year ? "MMM d" : "MMM d, yyyy", CultureInfo.CurrentCulture);
    }

    /// <summary>Adds or replaces <paramref name="comment"/>, keeping the thread oldest first.</summary>
    public static IReadOnlyList<FeedComment> Insert(IReadOnlyList<FeedComment> comments, FeedComment comment) =>
        comments.Where(c => c.Id != comment.Id).Append(comment)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();

    public static IReadOnlyList<FeedComment> Remove(IReadOnlyList<FeedComment> comments, string commentId) =>
        comments.Where(c => c.Id != commentId).ToList();
}

/// <summary>
/// Unsent reply text per visit. Each draft keeps one comment ID while its text is unchanged, so retrying a reply whose
/// response was lost cannot post it twice.
/// </summary>
public sealed class ReplyDrafts
{
    private readonly Dictionary<string, (string Text, string Id)> drafts = new(StringComparer.Ordinal);

    public string Text(string itemId) => drafts.TryGetValue(itemId, out var draft) ? draft.Text : "";

    /// <summary>Records <paramref name="text"/> as the draft for a visit and returns the comment ID to send it with.</summary>
    public string Prepare(string itemId, string text)
    {
        if (drafts.TryGetValue(itemId, out var draft) && draft.Text == text) return draft.Id;
        var id = Guid.NewGuid().ToString("D");
        drafts[itemId] = (text, id);
        return id;
    }

    /// <summary>Forgets the draft once the reply sent with <paramref name="commentId"/> is stored.</summary>
    public void Sent(string itemId, string commentId)
    {
        if (drafts.TryGetValue(itemId, out var draft) && draft.Id == commentId) drafts.Remove(itemId);
    }
}
