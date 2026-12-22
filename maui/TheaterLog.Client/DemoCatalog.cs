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
        new(329865, "Arrival", "A linguist searches for understanding when mysterious visitors arrive on Earth.",
            "2016-11-10", "/pEzNVQfdzYDzVK0XqxERIw2x2se.jpg", "/8MUZz7oPXQftFTslZpRP3CVMOoq.jpg",
            116, ["Drama", "Science Fiction", "Mystery"]),
        new(129, "Spirited Away", "A girl finds courage and unexpected allies in a strange world of spirits.",
            "2001-07-20", "/jUo8cNmU400WtZiJss45HNXlQ2e.jpg", "/dyJvKsNs2KP8qQnAXbRwDjblViy.jpg"),
        new(120467, "The Grand Budapest Hotel", "A hotel concierge and his young colleague are swept into an elaborate adventure.",
            "2014-02-26", "/eWdyYQreja6JGCzqHWXpWHDrrPo.jpg", "/jK65srQczOKTpW62wPxwwKztGgE.jpg"),
        new(545611, "Everything Everywhere All at Once", "A family crisis becomes a journey through wildly different possible lives.",
            "2022-03-24", "/u68AjlvlutfEIcpmbYpKcdi09ut.jpg", "/fIwiFha3WPu5nHkBeMQ4GzEk0Hv.jpg"),
        new(569094, "Spider-Man: Across the Spider-Verse", "Miles Morales meets new heroes while questioning what his own story can be.",
            "2023-05-31", "/8Vt6mWEReuy4Of61Lnj5Xj704m8.jpg", "/kVd3a9YeLGkoeR50jGEXM6EqseS.jpg"),
        new(105, "Back to the Future", "A teenager's accidental trip into the past puts his family's future in doubt.",
            "1985-07-03", "/vN5B5WgYscRGcQpVhHl6p9DDTP0.jpg", "/5bzPWQ2dFUl2aZKkp7ILJVVkRed.jpg"),
        new(496243, "Parasite", "Two households become entangled in an increasingly tense clash of circumstances.",
            "2019-05-30", "/7IiTTgloJzvGI1TAYymCfbfl3vT.jpg", "/TU9NIjwzjoKPwQHoHshkFcQUCG.jpg"),
        new(27205, "Inception", "A team ventures into layered dreams for a risky mission shaped by memory.",
            "2010-07-15", "/xlaY2zyzMfkhk0HSC5VUwzoZPU1.jpg", "/8ZTVqvKDQ8emSGUEMjsS4yHAwrp.jpg")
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
