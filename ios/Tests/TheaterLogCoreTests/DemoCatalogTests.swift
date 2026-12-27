import Foundation
import Testing
@testable import TheaterLogCore

@Suite("Demo catalog")
struct DemoCatalogTests {
    private let now = Date(timeIntervalSince1970: 1_780_000_000)

    @Test func catalogIncludesArtworkAndDemoRoster() {
        #expect((6...8).contains(DemoCatalog.movies.count))
        #expect(Set(DemoCatalog.movies.map(\.id)).count == DemoCatalog.movies.count)
        let allMoviesHaveArtwork = DemoCatalog.movies.allSatisfy {
            !$0.overview.isEmpty && $0.posterPath != nil && $0.backdropPath != nil
                && $0.artworkURL() != nil && $0.artworkURL(backdrop: true) != nil
        }
        #expect(allMoviesHaveArtwork)
        #expect(DemoCatalog.group.name == "Movie Night Crew")
        #expect(DemoCatalog.group.joinCode?.contains("DEMO") == true)
        #expect(DemoCatalog.group.members.count == 4)
        #expect(DemoCatalog.group.members.first { $0.identityId == DemoCatalog.identityId }?.displayName == "Alex")
    }

    @Test func searchTrimsAndIgnoresCaseWithoutPagination() {
        #expect(DemoCatalog.search(" \n tIdEgLaSs \t").items.map(\.title) == ["Tideglass"])
        #expect(DemoCatalog.search("blue hour").items.map(\.id) == [569094])
        #expect(DemoCatalog.search("not a sample title").items.isEmpty)
        #expect(DemoCatalog.search(" \n ").items == DemoCatalog.movies)
        for page in [0, 2, 10] {
            let result = DemoCatalog.search("Tideglass", page: page)
            #expect(result.items.isEmpty)
            #expect(result.page == page)
            #expect(!result.hasMore)
        }
        #expect(DemoCatalog.search("Tideglass").page == 1)
        #expect(!DemoCatalog.search("").hasMore)
    }

    @Test func diaryHasStableRepeatVisitsAcrossYearsAndPrivateEntries() throws {
        let entries = DemoCatalog.viewings(now: now)
        #expect(entries == DemoCatalog.viewings(now: now))
        #expect(Set(entries.map(\.id)).count == entries.count)
        let counts = DiaryMath.counts(entries)
        #expect(counts.visits > counts.movies)
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = try #require(TimeZone(secondsFromGMT: 0))
        #expect(Set(entries.map { calendar.component(.year, from: $0.seenDate) }).count >= 3)
        #expect(entries.contains { $0.groupId == nil && $0.membershipId == nil })
        #expect(entries.contains { $0.groupId == DemoCatalog.group.id && $0.membershipId == DemoCatalog.group.membershipId })
        #expect(entries.contains { $0.ratingHalfStars == nil })
        #expect(entries.contains { $0.review == nil })
        #expect(entries.contains { $0.review != nil })
        #expect(Set(entries.compactMap(\.location)).count > 1)
        #expect(entries.allSatisfy { $0.seenDate <= now && !$0.deleted })
        #expect(entries.allSatisfy { entry in DemoCatalog.movies.contains { $0.id == entry.movieId } })
        let shifted = DemoCatalog.viewings(now: now.addingTimeInterval(86_400))
        #expect(shifted.map(\.id) == entries.map(\.id))
        #expect(shifted[0].seenDate.timeIntervalSince(entries[0].seenDate) == 86_400)
        var edited = entries
        edited[0].review = "A local edit"
        #expect(DemoCatalog.viewings(now: now) == entries)
    }

    @Test func friendFeedContainsOnlyFriendsAndNeverPrivateDiaryEntries() throws {
        let friends = DemoCatalog.friendFeed(now: now)
        let entries = DemoCatalog.viewings(now: now)
        let ownIDs = Set(entries.map(\.id))
        let friendIDs = Set(DemoCatalog.group.members.map(\.identityId)).subtracting([DemoCatalog.identityId])
        #expect(!friends.isEmpty)
        #expect(friends.allSatisfy { friendIDs.contains($0.identityId) && !ownIDs.contains($0.id) })
        #expect(Set(friends.map(\.id)).count == friends.count)
        #expect(try Wire.encoder().encode(friends) == Wire.encoder().encode(DemoCatalog.friendFeed(now: now)))
        let shared = entries.filter { $0.groupId == DemoCatalog.group.id && !$0.deleted }
        let feed = friends + shared.compactMap { viewing in
            DemoCatalog.movies.first { $0.id == viewing.movieId }.map {
                DemoCatalog.feedItem(for: viewing, movie: $0)
            }
        }
        let privateIDs = Set(entries.filter { $0.groupId == nil }.map(\.id))
        #expect(feed.allSatisfy { !privateIDs.contains($0.id) })
    }

    @Test func ownFeedMappingPreservesEveryField() throws {
        let viewing = try #require(DemoCatalog.viewings(now: now).first)
        let movie = try #require(DemoCatalog.movies.first { $0.id == viewing.movieId })
        let item = DemoCatalog.feedItem(for: viewing, movie: movie)
        #expect(item.id == viewing.id)
        #expect(item.identityId == DemoCatalog.identityId)
        #expect(item.displayName == "Alex")
        #expect(item.movie == movie)
        #expect(item.seenDate == viewing.seenDate)
        #expect(item.updatedAt == viewing.updatedAt)
        #expect(item.ratingHalfStars == viewing.ratingHalfStars)
        #expect(item.reaction == viewing.reaction)
        #expect(item.review == viewing.review)
        #expect(item.location == viewing.location)
    }

    @Test func statsUseLatestRatedVisitPerMemberNotLatestUpdateOrVisitCount() {
        let alex = DemoCatalog.identityId
        let sam = DemoCatalog.group.members[1].identityId
        let priya = DemoCatalog.group.members[2].identityId
        let feed = [
            item("old", identity: alex, seen: 1, updated: 100, rating: 2),
            item("latest", identity: alex, seen: 2, updated: 2, rating: 8),
            item("latest-edited", identity: alex, seen: 2, updated: 3, rating: 10),
            item("unrated-rewatch", identity: alex, seen: 3, updated: 4, rating: nil),
            item("sam", identity: sam, seen: 4, updated: 4, rating: 6),
            item("priya", identity: priya, seen: 4, updated: 4, rating: nil)
        ]
        let stats = DemoCatalog.stats(movieId: 329865, feed: feed)
        #expect(stats.averageRating == 4)
        #expect(stats.seen.map(\.identityId) == [alex, sam, priya])
        #expect(stats.notSeen.map(\.identityId) == [DemoCatalog.group.members[3].identityId])
        #expect(DemoCatalog.stats(movieId: 329865, feed: feed.reversed()).averageRating == 4)
    }

    @Test func statsFilterOtherMoviesOutsidersAndEmptyReviews() {
        let alex = DemoCatalog.identityId
        var otherMovie = item("other-movie", identity: alex, seen: 10, updated: 10, rating: 10, review: "Another film")
        otherMovie.movie = DemoCatalog.movies[1]
        let feed = [
            item("first-review", identity: alex, seen: 1, updated: 1, rating: 8, review: "First impression"),
            item("latest-review", identity: alex, seen: 3, updated: 3, rating: nil, review: "Rewatch thoughts"),
            item("blank-review", identity: alex, seen: 4, updated: 4, rating: nil, review: " \n "),
            item("outsider", identity: "not-a-member", seen: 5, updated: 5, rating: 2, review: "Outside the group"),
            otherMovie
        ]
        let stats = DemoCatalog.stats(movieId: 329865, feed: feed)
        #expect(stats.averageRating == 4)
        #expect(stats.seen.map(\.identityId) == [alex])
        #expect(stats.notSeen.count == 3)
        #expect(stats.reviews.map(\.id) == ["latest-review", "first-review"])
    }

    @Test func unratedAndUnseenMoviesHaveNoAverage() {
        let unrated = item("unrated", identity: DemoCatalog.identityId, seen: 1, updated: 1, rating: nil)
        let stats = DemoCatalog.stats(movieId: 329865, feed: [unrated])
        #expect(stats.averageRating == nil)
        #expect(stats.seen.count == 1)
        #expect(stats.notSeen.count == 3)
        #expect(stats.reviews.isEmpty)
        let unseen = DemoCatalog.stats(movieId: 27205, feed: [unrated])
        #expect(unseen.averageRating == nil)
        #expect(unseen.seen.isEmpty)
        #expect(unseen.notSeen == DemoCatalog.group.members)
        #expect(unseen.reviews.isEmpty)
    }

    private func item(
        _ id: String, identity: String, seen: TimeInterval, updated: TimeInterval,
        rating: Int?, review: String? = nil
    ) -> FeedItem {
        FeedItem(id: id, identityId: identity, displayName: identity, movie: DemoCatalog.movies[0],
                 seenDate: now.addingTimeInterval(seen), ratingHalfStars: rating, reaction: nil,
                 review: review, location: nil, updatedAt: now.addingTimeInterval(updated))
    }
}
