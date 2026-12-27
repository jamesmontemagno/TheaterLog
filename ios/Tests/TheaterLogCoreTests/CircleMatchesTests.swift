import Foundation
import Testing
@testable import TheaterLogCore

@Suite("Circle Matches contract and presentation")
struct CircleMatchesTests {
    @Test func decodesTheBackendContract() throws {
        let page = try Wire.decoder().decode(CircleMatchPage.self, from: Data("""
        {"items":[{"movie":{"id":7,"title":"Film","overview":"","releaseDate":null,"posterPath":null,"backdropPath":null},
        "ratings":[{"identityId":"jo","displayName":"Jo","ratingHalfStars":10},{"identityId":"sam","displayName":"Sam","ratingHalfStars":9}],
        "latestAt":"2026-01-20T12:00:01.1234567+00:00"}],"nextCursor":"next"}
        """.utf8))
        let match = try #require(page.items.first)
        #expect(match.id == 7)
        #expect(page.nextCursor == "next")
        #expect(CircleMatches.attribution(match) == "Jo ★5 · Sam ★4.5")
        #expect(CircleMatches.accessibilityLabel(match) == "Rated 5 stars by Jo, 4.5 stars by Sam")
        let more = CircleMatch(movie: match.movie, ratings: match.ratings + [
            CircleMatchRating(identityId: "cy", displayName: "Cy", ratingHalfStars: 8)
        ], latestAt: match.latestAt)
        #expect(CircleMatches.attribution(more) == "Jo ★5 · Sam ★4.5 +1 more")
    }

    @Test func localPrivateAndPendingLogsHideMatchesButDeletedOnesDoNot() {
        let matches = [1, 2, 3].map { CircleMatch(movie: Movie(id: $0, title: "Film \($0)"), ratings: [], latestAt: .now) }
        let entries = [
            Viewing(movieId: 1),
            Viewing(movieId: 2, deleted: true)
        ]
        #expect(CircleMatches.unlogged(matches, entries: entries).map(\.id) == [2, 3])
        #expect(CircleMatches.merging(Array(matches.prefix(2)), Array(matches.suffix(2))).map(\.id) == [1, 2, 3])
    }

    @Test func demoMatchesUseFourStarsOrMoreFromOthersOncePerMovie() {
        let now = Date(timeIntervalSince1970: 1_000_000)
        let logged = Set(DemoCatalog.viewings(now: now).filter { !$0.deleted }.map(\.movieId))
        let matches = CircleMatches.from(feed: DemoCatalog.friendFeed(now: now), excluding: logged, me: DemoCatalog.identityId)
        #expect(matches.map(\.movie.title) == ["Winter Platform"])
        #expect(matches.first?.ratings.map(\.displayName) == ["Priya"])

        let movie = Movie(id: 9, title: "Shared")
        func visit(_ id: String, _ who: String, _ rating: Int?, _ seconds: Double) -> FeedItem {
            FeedItem(id: id, identityId: who, displayName: who.capitalized, movie: movie, seenDate: now,
                     ratingHalfStars: rating, updatedAt: now.addingTimeInterval(seconds))
        }
        let built = CircleMatches.from(feed: [
            visit("a", "sam", 9, 1), visit("b", "sam", 6, 5), visit("c", "jo", 10, 2),
            visit("d", "me", 10, 9), visit("e", "kai", 7, 8), visit("f", "lee", nil, 9)
        ], excluding: [], me: "me")
        let only = built.first
        #expect(built.count == 1)
        #expect(only?.ratings.map(\.identityId) == ["jo", "sam"])
        #expect(only?.ratings.map(\.ratingHalfStars) == [10, 9])
        #expect(only?.latestAt == now.addingTimeInterval(2))
    }
}
