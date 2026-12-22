import Foundation

public enum DemoCatalog {
    public static let identityId = "demo-alex"

    public static let group = Group(
        id: "demo-movie-night-crew", name: "Movie Night Crew", ownerId: identityId,
        joinCode: "DEMO-ONLY", membershipId: "demo-alex-membership",
        members: [
            Member(identityId: identityId, displayName: "Alex"),
            Member(identityId: "demo-sam", displayName: "Sam"),
            Member(identityId: "demo-priya", displayName: "Priya"),
            Member(identityId: "demo-jordan", displayName: "Jordan")
        ]
    )

    public static let family = Group(
        id: "demo-family", name: "Family", ownerId: "demo-jo",
        joinCode: nil, membershipId: "demo-family-alex",
        members: [Member(identityId: "demo-jo", displayName: "Jo"),
                  Member(identityId: identityId, displayName: "Lex")]
    )

    public static var directory: CircleDirectory {
        var directory = CircleDirectory(legacy: group)
        directory.reconcile(MeResponse(identityId: identityId, group: group, groups: [group, family]))
        return directory
    }

    public static var familyVisit: FeedItem {
        FeedItem(id: "demo-jo-inception", identityId: "demo-jo", displayName: "Jo", movie: movies[7],
                 seenDate: .now, ratingHalfStars: 9, review: "Still thinking about that ending.", updatedAt: .now)
    }

    public static let movies: [Movie] = [
        Movie(id: 329865, title: "Arrival",
              overview: "A linguist searches for understanding when mysterious visitors arrive on Earth.",
              releaseDate: "2016-11-10", posterPath: "/pEzNVQfdzYDzVK0XqxERIw2x2se.jpg",
              backdropPath: "/8MUZz7oPXQftFTslZpRP3CVMOoq.jpg",
              runtime: 116, genres: ["Drama", "Science Fiction", "Mystery"]),
        Movie(id: 129, title: "Spirited Away",
              overview: "A girl finds courage and unexpected allies in a strange world of spirits.",
              releaseDate: "2001-07-20", posterPath: "/jUo8cNmU400WtZiJss45HNXlQ2e.jpg",
              backdropPath: "/dyJvKsNs2KP8qQnAXbRwDjblViy.jpg"),
        Movie(id: 120467, title: "The Grand Budapest Hotel",
              overview: "A hotel concierge and his young colleague are swept into an elaborate adventure.",
              releaseDate: "2014-02-26", posterPath: "/eWdyYQreja6JGCzqHWXpWHDrrPo.jpg",
              backdropPath: "/jK65srQczOKTpW62wPxwwKztGgE.jpg"),
        Movie(id: 545611, title: "Everything Everywhere All at Once",
              overview: "A family crisis becomes a journey through wildly different possible lives.",
              releaseDate: "2022-03-24", posterPath: "/u68AjlvlutfEIcpmbYpKcdi09ut.jpg",
              backdropPath: "/fIwiFha3WPu5nHkBeMQ4GzEk0Hv.jpg"),
        Movie(id: 569094, title: "Spider-Man: Across the Spider-Verse",
              overview: "Miles Morales meets new heroes while questioning what his own story can be.",
              releaseDate: "2023-05-31", posterPath: "/8Vt6mWEReuy4Of61Lnj5Xj704m8.jpg",
              backdropPath: "/kVd3a9YeLGkoeR50jGEXM6EqseS.jpg"),
        Movie(id: 105, title: "Back to the Future",
              overview: "A teenager's accidental trip into the past puts his family's future in doubt.",
              releaseDate: "1985-07-03", posterPath: "/vN5B5WgYscRGcQpVhHl6p9DDTP0.jpg",
              backdropPath: "/5bzPWQ2dFUl2aZKkp7ILJVVkRed.jpg"),
        Movie(id: 496243, title: "Parasite",
              overview: "Two households become entangled in an increasingly tense clash of circumstances.",
              releaseDate: "2019-05-30", posterPath: "/7IiTTgloJzvGI1TAYymCfbfl3vT.jpg",
              backdropPath: "/TU9NIjwzjoKPwQHoHshkFcQUCG.jpg"),
        Movie(id: 27205, title: "Inception",
              overview: "A team ventures into layered dreams for a risky mission shaped by memory.",
              releaseDate: "2010-07-15", posterPath: "/xlaY2zyzMfkhk0HSC5VUwzoZPU1.jpg",
              backdropPath: "/8ZTVqvKDQ8emSGUEMjsS4yHAwrp.jpg")
    ]

    public static func viewings(now: Date = .now) -> [Viewing] {
        [
            entry("alex-arrival-rewatch", movieId: 329865, daysAgo: 2, now: now,
                  rating: 10, reaction: .amazing, review: "Noticed so much more on this visit.", location: "Cinema"),
            entry("alex-spirited", movieId: 129, daysAgo: 12, now: now,
                  rating: 9, reaction: .amazing, review: "A wonderful pick for our movie night.", location: "Moonbeam Picture House"),
            entry("alex-budapest", movieId: 120467, daysAgo: 35, now: now,
                  rating: 8, reaction: .liked, location: "Lantern Screen Theater"),
            entry("alex-everything", movieId: 545611, daysAgo: 68, now: now,
                  rating: 9, reaction: .amazing, review: "Saving these thoughts just for me.", location: "Cinema", shared: false),
            entry("alex-spiderverse", movieId: 569094, daysAgo: 110, now: now,
                  reaction: .liked, location: "Cinema"),
            entry("alex-future", movieId: 105, daysAgo: 180, now: now,
                  rating: 8, reaction: .liked, review: "Still a cheerful weekend watch.", location: "Starlight Repertory Cinema"),
            entry("alex-arrival-first", movieId: 329865, daysAgo: 410, now: now,
                  rating: 8, reaction: .liked, review: "The quiet moments stayed with me.", location: "Cinema"),
            entry("alex-spirited-first", movieId: 129, daysAgo: 780, now: now,
                  rating: 8, reaction: .liked, location: "Moonbeam Picture House", shared: false),
            entry("alex-future-first", movieId: 105, daysAgo: 900, now: now,
                  rating: 7, reaction: .fine, location: "Outdoor screening")
        ]
    }

    public static func friendFeed(now: Date = .now) -> [FeedItem] {
        let samples: [(String, Viewing)] = [
            ("demo-sam", entry("sam-arrival", movieId: 329865, daysAgo: 1, now: now,
                               rating: 9, reaction: .amazing,
                               review: "Glad the crew suggested this one. The quiet pacing gave us room to notice the small details, and the ending stayed with us long after the credits. We kept talking about it all the way home.",
                               location: "Cinema")),
            ("demo-priya", entry("priya-parasite", movieId: 496243, daysAgo: 3, now: now,
                                 rating: 10, reaction: .amazing, review: "We had plenty to discuss afterward.", location: "Lantern Screen Theater")),
            ("demo-jordan", entry("jordan-spiderverse", movieId: 569094, daysAgo: 5, now: now,
                                  rating: 9, reaction: .amazing, location: "Cinema")),
            ("demo-sam", entry("sam-spirited", movieId: 129, daysAgo: 12, now: now,
                               rating: 10, reaction: .amazing, review: "A lovely repertory screening.", location: "Moonbeam Picture House")),
            ("demo-priya", entry("priya-arrival", movieId: 329865, daysAgo: 20, now: now,
                                 reaction: .liked, location: "Starlight Repertory Cinema")),
            ("demo-jordan", entry("jordan-budapest", movieId: 120467, daysAgo: 28, now: now,
                                  rating: 7, reaction: .liked, review: "The little details made this fun.", location: "Lantern Screen Theater")),
            ("demo-sam", entry("sam-arrival-first", movieId: 329865, daysAgo: 400, now: now,
                               rating: 7, reaction: .liked, location: "Cinema"))
        ]
        return samples.compactMap { identity, viewing in
            guard let member = group.members.first(where: { $0.identityId == identity }),
                  let movie = movies.first(where: { $0.id == viewing.movieId }) else { return nil }
            var item = feedItem(for: viewing, movie: movie, now: now)
            item.identityId = member.identityId
            item.displayName = member.displayName
            return item
        }
    }

    public static func feedItem(for viewing: Viewing, movie: Movie, now: Date = .now) -> FeedItem {
        FeedItem(id: viewing.id, identityId: identityId, displayName: "Alex", movie: movie,
                 seenDate: viewing.seenDate, ratingHalfStars: viewing.ratingHalfStars,
                 reaction: viewing.reaction, review: viewing.review, location: viewing.location,
                 updatedAt: viewing.updatedAt, reactions: sampleReactions[viewing.id] ?? [],
                 comments: sampleComments(now: now)[viewing.id] ?? [])
    }

    /// Circle replies seeded on sample visits, keyed by visit ID, oldest first.
    public static func sampleComments(now: Date = .now) -> [String: [FeedComment]] {
        [
            "demo-sam-arrival": [
                FeedComment(id: "demo-comment-priya-arrival", identityId: "demo-priya", displayName: "Priya",
                            text: "That ending got me too. Rewatch together soon?", createdAt: now.addingTimeInterval(-20 * 3_600)),
                FeedComment(id: "demo-comment-jordan-arrival", identityId: "demo-jordan", displayName: "Jordan",
                            text: "I'm in! Bringing tissues this time.", createdAt: now.addingTimeInterval(-18 * 3_600))
            ],
            "demo-alex-arrival-rewatch": [
                FeedComment(id: "demo-comment-sam-rewatch", identityId: "demo-sam", displayName: "Sam",
                            text: "Told you it gets better the second time!", createdAt: now.addingTimeInterval(-30 * 3_600))
            ]
        ]
    }

    /// Circle emoji seeded on sample visits, keyed by visit ID.
    public static let sampleReactions: [String: [FeedReaction]] = [
        "demo-sam-arrival": [FeedReaction(identityId: "demo-priya", displayName: "Priya", kind: ReactionKind.popcorn.rawValue),
                             FeedReaction(identityId: "demo-jordan", displayName: "Jordan", kind: ReactionKind.heart.rawValue)],
        "demo-priya-parasite": [FeedReaction(identityId: "demo-sam", displayName: "Sam", kind: ReactionKind.wow.rawValue)],
        "demo-alex-arrival-rewatch": [FeedReaction(identityId: "demo-sam", displayName: "Sam", kind: ReactionKind.clap.rawValue),
                                      FeedReaction(identityId: "demo-priya", displayName: "Priya", kind: ReactionKind.clap.rawValue)]
    ]

    public static func search(_ query: String, page: Int = 1) -> SearchPage {
        let query = query.trimmingCharacters(in: .whitespacesAndNewlines)
        let matches = page == 1 ? movies.filter {
            query.isEmpty || $0.title.range(of: query, options: .caseInsensitive) != nil
        } : []
        return SearchPage(items: matches, page: page, hasMore: false)
    }

    public static func stats(movieId: Int, feed: [FeedItem], group: Group = DemoCatalog.group) -> MovieStats {
        let memberIDs = Set(group.members.map(\.identityId))
        let entries = feed.filter { $0.movie.id == movieId && memberIDs.contains($0.identityId) }.sorted {
            if $0.seenDate != $1.seenDate { return $0.seenDate > $1.seenDate }
            if $0.updatedAt != $1.updatedAt { return $0.updatedAt > $1.updatedAt }
            return $0.id < $1.id
        }
        let seenIDs = Set(entries.map(\.identityId))
        var ratings: [String: Double] = [:]
        for entry in entries where ratings[entry.identityId] == nil {
            if let rating = DiaryMath.stars(entry.ratingHalfStars) {
                ratings[entry.identityId] = rating
            }
        }
        let values = group.members.compactMap { ratings[$0.identityId] }
        return MovieStats(
            averageRating: values.isEmpty ? nil : values.reduce(0, +) / Double(values.count),
            seen: group.members.filter { seenIDs.contains($0.identityId) },
            notSeen: group.members.filter { !seenIDs.contains($0.identityId) },
            reviews: entries.filter { !($0.review?.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ?? true) }
        )
    }

    private static func entry(
        _ id: String, movieId: Int, daysAgo: Int, now: Date, rating: Int? = nil,
        reaction: Reaction? = nil, review: String? = nil, location: String? = nil, shared: Bool = true
    ) -> Viewing {
        let date = now.addingTimeInterval(-Double(daysAgo) * 86_400)
        return Viewing(id: "demo-\(id)", movieId: movieId, seenDate: date, ratingHalfStars: rating,
                       reaction: reaction, review: review, location: location,
                       groupId: shared ? group.id : nil, membershipId: shared ? group.membershipId : nil,
                       version: "demo-v1", updatedAt: date)
    }
}
