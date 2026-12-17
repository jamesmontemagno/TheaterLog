import Foundation

/// One member's best qualifying rating for a Circle Match.
public struct CircleMatchRating: Codable, Sendable, Hashable, Identifiable {
    public var identityId: String
    public var displayName: String
    public var ratingHalfStars: Int
    public var id: String { identityId }
    public init(identityId: String, displayName: String, ratingHalfStars: Int) {
        self.identityId = identityId; self.displayName = displayName; self.ratingHalfStars = ratingHalfStars
    }
}

/// A movie other current circle members rated 4+ stars on a shared visit, which you haven't logged.
public struct CircleMatch: Codable, Sendable, Hashable, Identifiable {
    public var movie: Movie
    public var ratings: [CircleMatchRating]
    public var latestAt: Date
    public var id: Int { movie.id }
    public init(movie: Movie, ratings: [CircleMatchRating], latestAt: Date) {
        self.movie = movie; self.ratings = ratings; self.latestAt = latestAt
    }
}

public struct CircleMatchPage: Codable, Sendable {
    public var items: [CircleMatch]
    public var nextCursor: String?
    public init(items: [CircleMatch], nextCursor: String? = nil) { self.items = items; self.nextCursor = nextCursor }
}

public enum CircleMatches {
    /// Four stars, matching the backend `CircleMatchRules`.
    public static let minimumRatingHalfStars = 8

    /// Hides movies with any local visit, including private and unsynced ones, before the server learns about them.
    public static func unlogged(_ matches: [CircleMatch], entries: [Viewing]) -> [CircleMatch] {
        let logged = Set(entries.filter { !$0.deleted }.map(\.movieId))
        return matches.filter { !logged.contains($0.movie.id) }
    }

    /// Appends a page, keeping one card per movie.
    public static func merging(_ existing: [CircleMatch], _ page: [CircleMatch]) -> [CircleMatch] {
        var seen = Set(existing.map(\.id))
        return existing + page.filter { seen.insert($0.id).inserted }
    }

    /// Builds matches from loaded circle visits; demo mode uses this in place of the server query.
    public static func from(feed: [FeedItem], excluding logged: Set<Int>, me: String) -> [CircleMatch] {
        let qualifying = feed.filter {
            $0.identityId != me && !logged.contains($0.movie.id) && ($0.ratingHalfStars ?? 0) >= minimumRatingHalfStars
        }
        return Dictionary(grouping: qualifying, by: \.movie.id).values.map { visits in
            var best: [String: CircleMatchRating] = [:]
            for visit in visits where (best[visit.identityId]?.ratingHalfStars ?? 0) < visit.ratingHalfStars! {
                best[visit.identityId] = CircleMatchRating(identityId: visit.identityId, displayName: visit.displayName,
                                                           ratingHalfStars: visit.ratingHalfStars!)
            }
            let ratings = best.values.sorted {
                $0.ratingHalfStars != $1.ratingHalfStars ? $0.ratingHalfStars > $1.ratingHalfStars : $0.displayName < $1.displayName
            }
            return CircleMatch(movie: visits[0].movie, ratings: ratings, latestAt: visits.map(\.updatedAt).max()!)
        }.sorted { $0.latestAt != $1.latestAt ? $0.latestAt > $1.latestAt : $0.movie.id < $1.movie.id }
    }

    public static func stars(_ halfStars: Int) -> String {
        halfStars.isMultiple(of: 2) ? "\(halfStars / 2)" : "\(halfStars / 2).5"
    }

    /// For example "Priya ★5 · Sam ★4.5 +1 more".
    public static func attribution(_ match: CircleMatch, shown: Int = 2) -> String {
        let text = match.ratings.prefix(shown).map { "\($0.displayName) ★\(stars($0.ratingHalfStars))" }.joined(separator: " · ")
        return match.ratings.count > shown ? "\(text) +\(match.ratings.count - shown) more" : text
    }

    public static func accessibilityLabel(_ match: CircleMatch) -> String {
        "Rated " + match.ratings.map { "\(stars($0.ratingHalfStars)) stars by \($0.displayName)" }.joined(separator: ", ")
    }
}
