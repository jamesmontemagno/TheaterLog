using System.Globalization;
using System.Text.Json.Serialization;

namespace TheaterLog.Client;

public static class MoviePresentation
{
    public static string Year(this Movie movie) =>
        movie.ReleaseDate is { Length: >= 4 } date ? date[..4] : "Unknown year";

    public static string? PosterUrl(this Movie movie, string size = "w500") => ImageUrl(movie.PosterPath, size);

    public static string? BackdropUrl(this Movie movie) => ImageUrl(movie.BackdropPath, "w1280");

    /// <summary>Genres are only present on a full TMDB details response.</summary>
    public static bool HasDetails(this Movie movie) => movie.Genres is not null;

    public static string? ReleaseText(this Movie movie) =>
        DateOnly.TryParseExact(movie.ReleaseDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("MMMM d, yyyy", CultureInfo.CurrentCulture) : null;

    public static string? RuntimeText(this Movie movie)
    {
        if (movie.Runtime is not > 0) return null;
        var hours = movie.Runtime.Value / 60;
        var minutes = movie.Runtime.Value % 60;
        return hours == 0 ? $"{minutes} min" : minutes == 0 ? $"{hours} hr" : $"{hours} hr {minutes} min";
    }

    public static Movie Placeholder(int id) => new(id, "Movie unavailable", "", null, null, null);

    public static bool IsPlaceholder(this Movie movie) => movie == Placeholder(movie.Id);

    private static string? ImageUrl(string? path, string size)
    {
        if (path is null || !path.StartsWith('/') || path.Contains("..") || path.Contains('?') ||
            path.Contains('#') || path.Contains('\\'))
            return null;

        return path.StartsWith("/fictional/", StringComparison.Ordinal)
            ? $"https://theaterlog.app/images{path}"
            : $"https://image.tmdb.org/t/p/{size}{path}";
    }
}

public static class DiaryMath
{
    public static readonly IReadOnlyList<string> Reactions = ["amazing", "liked", "fine", "disliked"];

    public static string ReactionLabel(string? reaction) => reaction switch
    {
        "amazing" => "Amazing",
        "liked" => "Liked it",
        "fine" => "It was fine",
        "disliked" => "Not for me",
        _ => ""
    };

    public static double? Stars(int? halfStars) => halfStars is >= 1 and <= 10 ? halfStars.Value / 2.0 : null;

    public static string StarsText(int? halfStars) => Stars(halfStars) is { } stars
        ? stars.ToString("0.#", CultureInfo.CurrentCulture) + (stars == 1 ? " star" : " stars") : "Not rated";

    public const string HomeLocation = "At home";
    public const string CinemaLocation = "Cinema";
    /// <summary>Suggested ways to watch at home; any other text is allowed too.</summary>
    public static readonly IReadOnlyList<string> HomeSuggestions = ["TV", "Blu-ray/DVD", "Netflix", "Hulu", "Disney+", "Apple TV+"];
    private const string HomeDetailPrefix = HomeLocation + " · ";
    /// <summary>Keeps <c>At home · detail</c> within the location limit.</summary>
    public const int MaxHomeDetailLength = ClientSession.MaxLocationLength - 10;

    /// <summary>The free-text detail of a home viewing, such as "Netflix" or "TV", if one was given.</summary>
    public static string? HomeDetailFor(string? location)
    {
        var trimmed = location?.Trim();
        if (trimmed is null || !trimmed.StartsWith(HomeDetailPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        var detail = trimmed[HomeDetailPrefix.Length..].Trim();
        return detail.Length == 0 ? null : detail;
    }

    public static bool IsHome(string? location) =>
        string.Equals(location?.Trim(), HomeLocation, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(location?.Trim(), "Home", StringComparison.OrdinalIgnoreCase) ||
        HomeDetailFor(location) is not null;

    public static string NormalizeVenue(bool atHome, string? venue, string? homeDetail = null)
    {
        if (atHome)
        {
            var detail = homeDetail?.Trim();
            return string.IsNullOrEmpty(detail) ? HomeLocation : HomeDetailPrefix + detail;
        }
        var trimmed = venue?.Trim();
        return string.IsNullOrEmpty(trimmed) ? CinemaLocation : trimmed;
    }

    public static string SharingSignature(Group? group) => group is null ? "" :
        string.Join('|', [group.Id, group.MembershipId, .. group.Members
            .OrderBy(m => m.IdentityId, StringComparer.Ordinal).Select(m => m.IdentityId + "=" + m.DisplayName)]);

    /// <summary>"A", "A and B", "A, B and C".</summary>
    public static string JoinNames(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count <= 1 ? string.Concat(list) : string.Join(", ", list[..^1]) + " and " + list[^1];
    }

    public static bool IsShared(this Viewing viewing, Group? group) =>
        group is not null && viewing.GroupId == group.Id && viewing.MembershipId == group.MembershipId;

}

public enum AccountStatus
{
    /// <summary>No credential and no local diary.</summary>
    Onboarding,
    Active,
    /// <summary>The server rejected the stored credential. Local work is retained for export or recovery.</summary>
    Revoked,
    /// <summary>The secure credential is missing but a local diary exists. Nothing is erased.</summary>
    MissingCredential
}

public enum MutationStatus { Queued, Conflict, Blocked }

public enum EntryStatus { Synced, Pending, Conflict, Blocked }

public sealed record OutboxItem(string MutationId, string ViewingId, int MovieId, bool IsDelete, PutViewing Write,
    bool Prepared, MutationStatus Status, int Attempts, DateTimeOffset NextAttemptAt, DateTimeOffset CreatedAt,
    DateTimeOffset? LastAttemptAt, string? Error, long Sequence)
{
    public static TimeSpan RetryDelay(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(300, Math.Pow(2, Math.Min(8, Math.Max(0, attempt)))));

    /// <summary>True when the request can be sent for <paramref name="group"/>; deletions never share anything.</summary>
    public bool Shares(Group? group) => IsDelete ||
        Write.GroupId is null || (Write.GroupId == group?.Id && Write.MembershipId == group?.MembershipId);
}

public sealed record DiaryEntry(Viewing Value, Viewing? Server, EntryStatus Status, string? Message, string? MutationId)
{
    private readonly IReadOnlyList<DiaryEntry>? copies;
    public string Id => Value.Id;
    public bool IsPending => Status != EntryStatus.Synced;
    /// <summary>
    /// Every live copy of this log, including this one. A log shared with several circles is stored as one linked
    /// viewing (same <see cref="Viewing.ShareSetId"/>) per circle; the diary shows them as a single entry.
    /// </summary>
    public IReadOnlyList<DiaryEntry> Copies { get => copies ?? [this]; init => copies = value; }

    public bool Equals(DiaryEntry? other) => other is not null && Value == other.Value && Server == other.Server &&
        Status == other.Status && Message == other.Message && MutationId == other.MutationId &&
        (copies ?? []).SequenceEqual(other.copies ?? []);
    public override int GetHashCode() => HashCode.Combine(Value, Server, Status, Message, MutationId);
}

/// <param name="Share">Shares with the visit's current circles, or the active circle for a new visit. Ignored when
/// <paramref name="Audiences"/> is set.</param>
/// <param name="BaseVersion">The synced version the editor started from; null for new visits or pending drafts.</param>
/// <param name="Audiences">The circles the user picked, as displayed (see <see cref="SessionState.AudienceFor(Group, DiaryEntry?)"/>).
/// Empty keeps the visit private; each circle gets its own linked copy.</param>
/// <param name="CopyBaseVersions">The editor's starting version for each existing copy, including the original.</param>
public sealed record ViewingInput(string? ViewingId, Movie Movie, DateTimeOffset SeenDate, int? RatingHalfStars,
    string? Reaction, string? Review, string? Location, bool Share, string? BaseVersion = null, VisitAudience? Audience = null,
    IReadOnlyList<VisitAudience>? Audiences = null, IReadOnlyDictionary<string, string?>? CopyBaseVersions = null);

/// <param name="Revision">The circle revision a new share was reviewed at; -1 when the visit is already shared there.</param>
/// <param name="Roster">The circle's roster signature a new share was reviewed with; null when not checked.</param>
public sealed record VisitAudience(string IdentityId, string? GroupId, string? MembershipId, string? Name, long Revision,
    string? Roster = null);

/// <summary>Unsubmitted editor state, persisted so process death does not lose it.</summary>
public sealed record EditorDraft(string? ViewingId, int MovieId, DateTimeOffset SeenDate, int? RatingHalfStars,
    string? Reaction, string? Review, bool AtHome, string? Venue, bool Share, DateTimeOffset UpdatedAt, VisitAudience? Audience = null,
    IReadOnlyList<VisitAudience>? Audiences = null, IReadOnlyDictionary<string, string?>? CopyBaseVersions = null,
    string? HomeDetail = null);

/// <param name="RefreshingCircle">The membership ID of a circle being refreshed right after it was selected.</param>
public sealed record SyncStatus(bool IsSyncing, bool IsOnline, DateTimeOffset? LastSyncedAt, string? LastError,
    string? FeedError, string? RefreshingCircle = null)
{
    public static readonly SyncStatus Initial = new(false, true, null, null, null);
}

public sealed record OrphanedDiary(string IdentityId, int Visits, int Pending);

public sealed record ExportEntry(Viewing Viewing, string MovieTitle, string? ReleaseDate, string SyncState);

public sealed record DiaryExport(DateTimeOffset ExportedAt, string Format, IReadOnlyList<ExportEntry> Entries);

/// <summary>Immutable view of committed local state; replaced only after the corresponding SQLite commit.</summary>
public sealed record SessionState
{
    public static readonly SessionState Empty = new();

    public AccountStatus Status { get; init; } = AccountStatus.Onboarding;
    public string? IdentityId { get; init; }
    public Group? Group { get; init; }
    public IReadOnlyList<Group> Groups { get; init; } = [];
    public bool SupportsCircles { get; init; }
    public bool NeedsSelection { get; init; }
    public long CircleRevision { get; init; }
    public bool FeedLoaded { get; init; }
    public int PendingWishlistCount { get; init; }
    public bool HasUnsyncedWork => Outbox.Count + PendingWishlistCount > 0;
    public bool CanAddCircle => CanEdit && !IsDemo && (Groups.Count == 0 || SupportsCircles && Groups.Count < 5);
    public Group? Destination(Viewing? visit) => visit is null ? null : Groups.FirstOrDefault(g => visit.IsShared(g));
    public string CircleLabel(Group group)
    {
        var duplicates = Groups.Where(g => string.Equals(group.Name, g.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (duplicates.Count < 2) return group.Name;
        var roster = string.Join(", ", group.Members.OrderByDescending(m => m.IdentityId == group.OwnerId).Take(3).Select(m => m.DisplayName));
        return $"{group.Name} · {roster} (#{duplicates.FindIndex(g => g.Id == group.Id) + 1})";
    }
    /// <summary>The diary entry (with all linked copies) that contains <paramref name="viewingId"/>.</summary>
    public DiaryEntry? LogFor(string? viewingId) =>
        viewingId is null ? null : Diary.FirstOrDefault(e => e.Copies.Any(c => c.Id == viewingId));
    /// <summary>The circles at least one copy of this log is shared with, in directory order.</summary>
    public IReadOnlyList<Group> Destinations(DiaryEntry? log) =>
        log is null ? [] : Groups.Where(g => log.Copies.Any(c => c.Value.IsShared(g))).ToList();
    /// <summary>How sharing <paramref name="log"/> (null for a new visit) with <paramref name="group"/> is displayed and confirmed.</summary>
    public VisitAudience AudienceFor(Group group, DiaryEntry? log)
    {
        var shared = log?.Copies.Any(c => c.Value.IsShared(group)) == true;
        return new(IdentityId ?? "", group.Id, group.MembershipId, CircleLabel(group), shared ? -1 : CircleRevision,
            shared ? null : DiaryMath.SharingSignature(group));
    }
    /// <summary>The circles pre-selected in the editor: the log's current circles, or the active circle for a new visit.</summary>
    public IReadOnlyList<VisitAudience> DefaultAudiences(DiaryEntry? log) =>
        (log is null ? (Group is null ? [] : [Group]) : Destinations(log)).Select(g => AudienceFor(g, log)).ToList();
    public VisitAudience AudienceFor(Viewing? visit)
    {
        var original = Destination(visit);
        var target = original ?? Group;
        return new(IdentityId ?? "", target?.Id, target?.MembershipId, target is null ? null : CircleLabel(target),
            original is null ? CircleRevision : -1);
    }
    public IReadOnlyList<DiaryEntry> Diary { get; init; } = [];
    /// <summary>Visits (including pending deletions) whose changes need an explicit decision.</summary>
    public IReadOnlyList<DiaryEntry> Attention { get; init; } = [];
    public bool IsDemo { get; init; }
    public IReadOnlyList<OutboxItem> Outbox { get; init; } = [];
    public IReadOnlyDictionary<int, Movie> Movies { get; init; } = new Dictionary<int, Movie>();
    public IReadOnlyList<FeedItem> Feed { get; init; } = [];
    public bool FeedHasMore { get; init; }
    public IReadOnlyList<int> Wishlist { get; init; } = [];
    public SharedWishlistData SharedWishlist { get; init; } = new();
    public IReadOnlyList<int> Favorites { get; init; } = [];
    public IReadOnlyList<int> RecentResults { get; init; } = [];
    public IReadOnlyList<OrphanedDiary> OrphanedDiaries { get; init; } = [];
    public SyncStatus Sync { get; init; } = SyncStatus.Initial;

    public bool IsOwner => Group is not null && Group.OwnerId == IdentityId;
    public int PendingCount => Outbox.Count(m => m.Status == MutationStatus.Queued);
    public int AttentionCount => Attention.Count;
    public bool CanEdit => Status == AccountStatus.Active;

    public Movie MovieOrPlaceholder(int id) => Movies.TryGetValue(id, out var movie) ? movie : MoviePresentation.Placeholder(id);

    public IReadOnlyList<string> RecentVenues(int limit = 6) => Diary
        .Select(e => e.Value.Location?.Trim())
        .Where(l => !string.IsNullOrEmpty(l) && !DiaryMath.IsHome(l) && l != DiaryMath.CinemaLocation)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Take(limit).ToList()!;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(IdentityResult))]
[JsonSerializable(typeof(Me))]
[JsonSerializable(typeof(Group))]
[JsonSerializable(typeof(CircleDirectory))]
[JsonSerializable(typeof(Movie))]
[JsonSerializable(typeof(MovieDetails))]
[JsonSerializable(typeof(MoviePage))]
[JsonSerializable(typeof(MovieStats))]
[JsonSerializable(typeof(Viewing))]
[JsonSerializable(typeof(Page<Viewing>), TypeInfoPropertyName = "DiaryPage")]
[JsonSerializable(typeof(SyncPage))]
[JsonSerializable(typeof(Page<FeedItem>), TypeInfoPropertyName = "FeedPage")]
[JsonSerializable(typeof(FeedItem))]
[JsonSerializable(typeof(PutViewing))]
[JsonSerializable(typeof(DeleteViewing))]
[JsonSerializable(typeof(CreateIdentityInput))]
[JsonSerializable(typeof(RecoverInput))]
[JsonSerializable(typeof(CreateGroupInput))]
[JsonSerializable(typeof(JoinInput))]
[JsonSerializable(typeof(OwnerInput))]
[JsonSerializable(typeof(InviteInput))]
[JsonSerializable(typeof(GroupNameInput))]
[JsonSerializable(typeof(ApiError))]
[JsonSerializable(typeof(EmptyRequest))]
[JsonSerializable(typeof(ReactionInput))]
[JsonSerializable(typeof(ReactionsResult))]
[JsonSerializable(typeof(CommentInput))]
[JsonSerializable(typeof(CommentsResult))]
[JsonSerializable(typeof(EditorDraft))]
[JsonSerializable(typeof(DiaryExport))]
[JsonSerializable(typeof(WishlistState))]
[JsonSerializable(typeof(WishlistItem))]
[JsonSerializable(typeof(PutWishlist))]
[JsonSerializable(typeof(Page<WishlistItem>), TypeInfoPropertyName = "WishlistPage")]
[JsonSerializable(typeof(Page<CircleMatch>), TypeInfoPropertyName = "CircleMatchPage")]
[JsonSerializable(typeof(Wrapped))]
[JsonSerializable(typeof(SharedWishlistData))]
[JsonSerializable(typeof(PushConfiguration))]
[JsonSerializable(typeof(PutPushDevice))]
[JsonSerializable(typeof(PushLocalState))]
public partial class ClientJson : JsonSerializerContext;
