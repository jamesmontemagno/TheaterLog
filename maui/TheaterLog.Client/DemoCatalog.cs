namespace TheaterLog.Client;

/// <summary>Fictional sample data for demo mode. Mirrors the iOS DemoCatalog so both apps demo identically.</summary>
public static class DemoCatalog
{
    public const string IdentityId = "demo-alex";

    public static readonly Group Group = new("demo-movie-night-crew", "Movie Night Crew", IdentityId, "DEMO-ONLY",
        "demo-alex-membership",
        [
            new Member(IdentityId, "Alex"),
            new Member("demo-sam", "Sam"),
            new Member("demo-priya", "Priya"),
            new Member("demo-jordan", "Jordan")
        ]);

    public static readonly Group Family = new("demo-family", "Family Matinees", "demo-lee", null,
        "demo-family-alex", [new Member(IdentityId, "Alex"), new Member("demo-lee", "Lee")]);
    public static readonly IReadOnlyList<Group> Groups = [Group, Family];

    public static readonly IReadOnlyList<Movie> Movies =
    [
        new(329865, "Tideglass", "A lighthouse keeper follows a strange signal carried in on the tide.",
            "2025-06-13", "/fictional/tideglass.webp", "/fictional/tideglass.webp", 116, ["Drama", "Mystery"]),
        new(129, "The Quiet Orbit", "An astronomer spots a wandering star above an abandoned mountain observatory.",
            "2024-08-16", "/fictional/quiet-orbit.webp", "/fictional/quiet-orbit.webp"),
        new(120467, "Glass Garden", "A night gardener discovers flowers that bloom only under moonlight.",
            "2023-04-21", "/fictional/glass-garden.webp", "/fictional/glass-garden.webp"),
        new(545611, "Lantern House", "A projectionist finds a handwritten message hidden inside an old film reel.",
            "2022-10-28", "/fictional/lantern-house.webp", "/fictional/lantern-house.webp"),
        new(569094, "Blue Hour", "A desert radio operator hears a voice repeating tomorrow's weather.",
            "2026-03-06", "/fictional/blue-hour.webp", "/fictional/blue-hour.webp"),
        new(105, "Paper Moons", "A quiet harbor town gathers beneath a sky full of drifting lanterns.",
            "2024-09-20", "/fictional/paper-moons.webp", "/fictional/paper-moons.webp"),
        new(496243, "Winter Platform", "A late-night train makes one unexpected stop in a snowbound mountain pass.",
            "2021-12-03", "/fictional/winter-platform.webp", "/fictional/winter-platform.webp"),
        new(27205, "The Deep Dream", "A traveler follows a staircase through a world suspended among the clouds.",
            "2022-02-11", "/fictional/deep-dream.webp", "/fictional/deep-dream.webp")
    ];

    public static IReadOnlyList<Viewing> Viewings(DateTimeOffset now) =>
    [
        Entry("alex-arrival-rewatch", 329865, 2, now, 10, "amazing", "Noticed so much more on this visit.", "Cinema"),
        Entry("alex-spirited", 129, 12, now, 9, "amazing", "A wonderful pick for our movie night.", "Moonbeam Picture House"),
        Entry("alex-budapest", 120467, 35, now, 8, "liked", null, "Lantern Screen Theater"),
        Entry("alex-everything", 545611, 68, now, 9, "amazing", "Saving these thoughts just for me.", "Cinema", shared: false),
        Entry("alex-spiderverse", 569094, 110, now, null, "liked", null, "Cinema"),
        Entry("alex-future", 105, 180, now, 8, "liked", "Still a cheerful weekend watch.", "Starlight Repertory Cinema"),
        Entry("alex-arrival-first", 329865, 410, now, 8, "liked", "The quiet moments stayed with me.", "Cinema"),
        Entry("alex-spirited-first", 129, 780, now, 8, "liked", null, "Moonbeam Picture House", shared: false),
        Entry("alex-future-first", 105, 900, now, 7, "fine", null, "Outdoor screening")
    ];

    public static IReadOnlyList<FeedItem> FriendFeed(DateTimeOffset now)
    {
        (string Identity, Viewing Viewing)[] samples =
        [
            ("demo-sam", Entry("sam-arrival", 329865, 1, now, 9, "amazing",
                "Glad the crew suggested this one. The quiet pacing gave us room to notice the small details, and the ending stayed with us long after the credits. We kept talking about it all the way home.",
                "Cinema")),
            ("demo-priya", Entry("priya-parasite", 496243, 3, now, 10, "amazing", "We had plenty to discuss afterward.", "Lantern Screen Theater")),
            ("demo-jordan", Entry("jordan-spiderverse", 569094, 5, now, 9, "amazing", null, "Cinema")),
            ("demo-sam", Entry("sam-spirited", 129, 12, now, 10, "amazing", "A lovely repertory screening.", "Moonbeam Picture House")),
            ("demo-priya", Entry("priya-arrival", 329865, 20, now, null, "liked", null, "Starlight Repertory Cinema")),
            ("demo-jordan", Entry("jordan-budapest", 120467, 28, now, 7, "liked", "The little details made this fun.", "Lantern Screen Theater")),
            ("demo-sam", Entry("sam-arrival-first", 329865, 400, now, 7, "liked", null, "Cinema"))
        ];
        return samples.Select(sample =>
        {
            var member = Group.Members.First(m => m.IdentityId == sample.Identity);
            var movie = Movies.First(m => m.Id == sample.Viewing.MovieId);
            return FeedItem(sample.Viewing, movie) with { IdentityId = member.IdentityId, DisplayName = member.DisplayName };
        }).ToList();
    }

    public static FeedItem FeedItem(Viewing viewing, Movie movie) => new(viewing.Id, IdentityId, "Alex", movie,
        viewing.SeenDate, viewing.RatingHalfStars, viewing.Reaction, viewing.Review, viewing.Location, viewing.UpdatedAt);

    /// <summary>Circle emoji reactions seeded on sample visits, keyed by visit ID.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<FeedReaction>> SampleReactions =
        new Dictionary<string, IReadOnlyList<FeedReaction>>
        {
            ["demo-sam-arrival"] = [new("demo-priya", "Priya", ReactionKinds.Popcorn), new("demo-jordan", "Jordan", ReactionKinds.Heart)],
            ["demo-priya-parasite"] = [new("demo-sam", "Sam", ReactionKinds.Wow)],
            ["demo-alex-arrival-rewatch"] = [new("demo-sam", "Sam", ReactionKinds.Clap), new("demo-priya", "Priya", ReactionKinds.Clap)]
        };

    /// <summary>Circle replies seeded on sample visits, keyed by visit ID, oldest first.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<FeedComment>> SampleComments(DateTimeOffset now) =>
        new Dictionary<string, IReadOnlyList<FeedComment>>
        {
            ["demo-sam-arrival"] =
            [
                new("demo-comment-priya-arrival", "demo-priya", "Priya", "That ending got me too. Rewatch together soon?", now.AddHours(-20)),
                new("demo-comment-jordan-arrival", "demo-jordan", "Jordan", "I'm in! Bringing tissues this time.", now.AddHours(-18))
            ],
            ["demo-alex-arrival-rewatch"] =
                [new("demo-comment-sam-rewatch", "demo-sam", "Sam", "Told you it gets better the second time!", now.AddDays(-1).AddHours(-6))]
        };

    public static MoviePage Search(string query, int page = 1)
    {
        var trimmed = query.Trim();
        var matches = page == 1
            ? Movies.Where(m => trimmed.Length == 0 || m.Title.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase)).ToList()
            : [];
        return new MoviePage(matches, page, false);
    }

    public static MovieStats Stats(int movieId, IEnumerable<FeedItem> feed, Group? group = null)
    {
        group ??= Group;
        var memberIds = group.Members.Select(m => m.IdentityId).ToHashSet();
        var entries = feed.Where(f => f.Movie.Id == movieId && memberIds.Contains(f.IdentityId))
            .OrderByDescending(f => f.SeenDate).ThenByDescending(f => f.UpdatedAt).ThenBy(f => f.Id, StringComparer.Ordinal)
            .ToList();
        var seenIds = entries.Select(e => e.IdentityId).ToHashSet();
        var ratings = new Dictionary<string, double>();
        foreach (var entry in entries)
            if (!ratings.ContainsKey(entry.IdentityId) && DiaryMath.Stars(entry.RatingHalfStars) is { } stars)
                ratings[entry.IdentityId] = stars;
        var values = group.Members.Where(m => ratings.ContainsKey(m.IdentityId)).Select(m => ratings[m.IdentityId]).ToList();
        return new MovieStats(values.Count == 0 ? null : values.Average(),
            group.Members.Where(m => seenIds.Contains(m.IdentityId)).ToList(),
            group.Members.Where(m => !seenIds.Contains(m.IdentityId)).ToList(),
            entries.Where(e => !string.IsNullOrWhiteSpace(e.Review)).ToList());
    }

    private static Viewing Entry(string id, int movieId, int daysAgo, DateTimeOffset now, int? rating = null,
        string? reaction = null, string? review = null, string? location = null, bool shared = true)
    {
        var date = now.AddDays(-daysAgo);
        return new Viewing("demo-" + id, movieId, date, rating, reaction, review, location,
            shared ? Group.Id : null, shared ? Group.MembershipId : null, "demo-v1", date, false);
    }
}
