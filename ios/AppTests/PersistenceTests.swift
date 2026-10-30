import Foundation
import SwiftData
import Testing
import TheaterLogCore
@testable import TheaterLog

@Suite("Local-first persistence") @MainActor
struct PersistenceTests {
    @Test func diarySortIsTransientForIsolatedAndDemoStores() throws {
        let first = try LocalStore(inMemory: true)
        let second = try LocalStore(inMemory: true)
        #expect(first.diarySort == .newestSeen)
        first.diarySort = .lowestRating
        #expect(first.diarySort == .lowestRating)
        first.diarySort = .favorites
        #expect(first.diarySort == .favorites)
        #expect(second.diarySort == .newestSeen)
        try first.clearPrivateData()
        #expect(first.diarySort == .newestSeen)
    }

    @Test func draftAndMutationAreCommittedTogether() throws {
        let store = try LocalStore(inMemory: true)
        let visit = Viewing(movieId: 42, ratingHalfStars: 7, reaction: .liked, review: "Lovely.")
        try store.saveDraft(visit, movie: Movie(id: 42, title: "A film"))
        let entries = try store.entries()
        let pending = try store.pending()
        #expect(entries.count == 1)
        #expect(pending.count == 1)
        #expect(try entries[0].value().review == "Lovely.")
        #expect(try pending[0].value().entryId == visit.id)
        #expect(try pending[0].value().write.ratingHalfStars == 7)
        #expect(!store.context.hasChanges)
    }

    @Test func repeatedVisitsAndEditQueueRemainDistinct() throws {
        let store = try LocalStore(inMemory: true)
        let movie = Movie(id: 1, title: "Encore")
        var first = Viewing(movieId: 1)
        let second = Viewing(movieId: 1)
        try store.saveDraft(first, movie: movie)
        try store.saveDraft(second, movie: movie)
        first.review = "Updated offline"
        try store.saveDraft(first, movie: movie)
        #expect(try store.entries().count == 2)
        let pending = try store.pending().map { try $0.value() }
        #expect(pending.count == 3)
        #expect(Set(pending.map(\.id)).count == 3)
        #expect(pending.filter { $0.entryId == first.id }.count == 2)
    }

    @Test func committedDraftAndPreparedMutationSurviveContextReload() throws {
        let store = try LocalStore(inMemory: true)
        let visit = Viewing(movieId: 42, review: "Durable draft")
        try store.saveDraft(visit, movie: Movie(id: 42, title: "Film"))
        let queued = try #require(store.pending().first)
        var mutation = try queued.value()
        mutation.prepare(serverVersion: nil)
        mutation.retry()
        try queued.set(mutation)
        try store.context.save()

        let reloaded = ModelContext(store.container)
        reloaded.autosaveEnabled = false
        let entries = try reloaded.fetch(FetchDescriptor<LocalEntry>())
        let pending = try reloaded.fetch(FetchDescriptor<PendingWrite>())
        #expect(entries.count == 1)
        #expect(pending.count == 1)
        #expect(try entries[0].value().review == "Durable draft")
        let restored = try pending[0].value()
        #expect(restored.id == mutation.id)
        #expect(restored.prepared)
        #expect(restored.attempts == 1)
        #expect(try Wire.encoder().encode(restored.write) == Wire.encoder().encode(mutation.write))
    }

    @Test func identityResetClearsEveryPrivateTableAndCursor() throws {
        let store = try LocalStore(inMemory: true)
        store.state.identityId = "old"
        store.state.cursor = "private-cursor"
        let group = try Wire.decoder().decode(Group.self, from: Data(#"{"id":"g","name":"Circle","ownerId":"old","joinCode":"invite","membershipId":"m","members":[]}"#.utf8))
        try store.setGroup(group)
        let item = try Wire.decoder().decode(FeedItem.self, from: Data(#"{"id":"f","identityId":"old","displayName":"Friend","movie":{"id":1,"title":"Film","overview":"","releaseDate":null,"posterPath":null,"backdropPath":null},"seenDate":"2026-01-01T00:00:00Z","ratingHalfStars":null,"reaction":null,"review":null,"location":null,"updatedAt":"2026-01-01T00:00:00Z"}"#.utf8))
        store.context.insert(try CachedFeed(item: item, group: group))
        try store.setWishlistMovies([item.movie])
        try store.setFavoriteMovieIDs([1])
        try store.saveDraft(Viewing(movieId: 1), movie: item.movie)
        store.rememberSearch([item.movie])
        #expect(store.recentSearchIDs() == [1])
        try store.clearPrivateData()
        #expect(try store.entries().isEmpty)
        #expect(try store.pending().isEmpty)
        #expect(try store.movies().isEmpty)
        #expect(try store.feed().isEmpty)
        #expect(store.state.cursor == nil)
        #expect(store.state.identityId == nil)
        #expect(try store.group() == nil)
        #expect(store.recentSearchIDs().isEmpty)
        #expect(try store.wishlistMovies().isEmpty)
        #expect(try store.favoriteMovieIDs().isEmpty)
    }

    @Test func wishlistPreservesSavedMovieDetailsAndOrder() throws {
        let store = try LocalStore(inMemory: true)
        let first = Movie(id: 1, title: "First", overview: "Saved details")
        let second = Movie(id: 2, title: "Second")
        try store.setWishlistMovies([first, second])
        #expect(try store.wishlistMovies() == [first, second])
        try store.setWishlistMovies([second])
        #expect(try store.wishlistMovies() == [second])
    }

    @Test func favoritesAreIdentityScopedAndIndependentFromWishlistAndVisits() throws {
        let store = try LocalStore(inMemory: true)
        store.state.identityId = "viewer"
        let movie = Movie(id: 1, title: "Film")
        try store.setWishlistMovies([movie])
        try store.setFavoriteMovieIDs([2, 1, 2])
        try store.saveDraft(Viewing(movieId: movie.id), movie: movie)

        #expect(try store.favoriteMovieIDs() == [1, 2])
        #expect(try store.wishlistMovies() == [movie])
        try store.removeWishlistMovie(movie.id)
        #expect(try store.favoriteMovieIDs() == [1, 2])
        try store.setFavoriteMovieIDs([2])
        #expect(try store.favoriteMovieIDs() == [2])
    }

    @Test func savingViewingRemovesMovieFromWishlist() throws {
        let store = try LocalStore(inMemory: true)
        store.state.identityId = "viewer"
        let movie = Movie(id: 1, title: "Film")
        try store.setWishlistMovies([movie, Movie(id: 2, title: "Other film")])
        let model = AppModel(store: store, isolated: true)
        try model.reload()

        try model.save(Viewing(movieId: movie.id), movie: movie)

        #expect(model.wishlist.map(\.id) == [2])
    }

    @Test func recentSearchResultsAreDistinctAndMostRecentFirst() async throws {
        let model = try AppModel.demo()
        await model.start()
        #expect(model.cachedRecentSearchMovies().isEmpty)
        _ = try await model.upcoming()
        #expect(model.cachedRecentSearchMovies().isEmpty)
        _ = try await model.search("Arrival")
        _ = try await model.search("Spirited")
        _ = try await model.search("Arrival")
        #expect(model.cachedRecentSearchMovies().map(\.title) == ["Arrival", "Spirited Away"])
        try model.store.clearPrivateData()
        try model.reload()
        #expect(model.cachedRecentSearchMovies().isEmpty)
    }

    @Test func deletesKeepLocalTombstoneAndPendingDelete() throws {
        let store = try LocalStore(inMemory: true)
        var entry = Viewing(movieId: 1)
        let movie = Movie(id: 1, title: "Film")
        try store.saveDraft(entry, movie: movie)
        entry.deleted = true
        try store.saveDraft(entry, movie: movie, deleting: true)
        #expect(try store.entry(entry.id)?.value().deleted == true)
        #expect(try store.pending().last?.value().isDelete == true)
    }

    @Test func withdrawalAdoptsRotatedMembershipBeforeReturning() async throws {
        let store = try LocalStore(inMemory: true)
        let original = try Wire.decoder().decode(Group.self, from: Data(#"{"id":"circle","name":"Friends","ownerId":"owner","joinCode":null,"membershipId":"old-membership","members":[]}"#.utf8))
        store.state.identityId = "viewer"
        try store.setGroup(original)
        try store.saveDraft(Viewing(movieId: 1, groupId: original.id, membershipId: original.membershipId),
                            movie: Movie(id: 1, title: "Film"))
        let transport = WithdrawalTransport()
        let api = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: transport)
        let model = AppModel(store: store, isolated: true, apiClient: api)
        model.isAuthenticated = true
        try model.reload()
        await model.withdrawShares()
        #expect(model.group?.membershipId == "new-membership")
        #expect(model.pending.first?.status == .blocked)
        #expect(model.liveEntries.first?.groupId == nil)
        #expect(await transport.paths() == ["/api/v1/groups/circle/shares", "/api/v1/me"])
    }

    @Test func cachedFeedOrdersByNewestActivityNotViewingDate() throws {
        let store = try LocalStore(inMemory: true)
        let group = try Wire.decoder().decode(Group.self, from: Data(#"{"id":"g","name":"Circle","ownerId":"me","joinCode":null,"membershipId":"m","members":[]}"#.utf8))
        for (id, seen, updated) in [
            ("a", "2025-01-01", "2026-03-01"),
            ("b", "2026-02-01", "2026-02-01"),
            ("c", "2024-01-01", "2026-03-01")
        ] {
            let json = """
            {"id":"\(id)","identityId":"me","displayName":"Me","movie":{"id":1,"title":"Film","overview":""},
             "seenDate":"\(seen)T00:00:00Z","updatedAt":"\(updated)T00:00:00Z"}
            """
            let item = try Wire.decoder().decode(FeedItem.self, from: Data(json.utf8))
            store.context.insert(try CachedFeed(item: item, group: group))
        }
        try store.context.save()
        #expect(try store.feed().map(\.id) == ["c", "a", "b"])
    }

    @Test func metadataPruningPreservesDiaryAndPendingTitles() throws {
        let store = try LocalStore(inMemory: true)
        try store.saveDraft(Viewing(movieId: 1), movie: Movie(id: 1, title: "My diary film"))
        var pendingDelete = Viewing(movieId: 2)
        pendingDelete.deleted = true
        try store.saveDraft(pendingDelete, movie: Movie(id: 2, title: "Pending change"), deleting: true)
        for id in 3...7 { try store.cache(Movie(id: id, title: "Search result \(id)")) }
        try store.pruneMetadata(limit: 2)
        try store.context.save()
        let ids = Set(try store.movies().map(\.id))
        #expect(ids.contains(1))
        #expect(ids.contains(2))
        #expect(ids.count == 4)
    }

    @Test func successfulRemovalClearsFeedEvenWhenRosterRefreshFails() async throws {
        let store = try LocalStore(inMemory: true)
        let group = try Wire.decoder().decode(Group.self, from: Data(#"{"id":"g","name":"Circle","ownerId":"owner","joinCode":null,"membershipId":"m","members":[{"identityId":"owner","displayName":"Owner"},{"identityId":"removed","displayName":"Removed"}]}"#.utf8))
        let item = try Wire.decoder().decode(FeedItem.self, from: Data(#"{"id":"visit","identityId":"removed","displayName":"Removed","movie":{"id":1,"title":"Film","overview":""},"seenDate":"2026-01-01T00:00:00Z","updatedAt":"2026-01-01T00:00:00Z"}"#.utf8))
        store.state.identityId = "owner"
        try store.setGroup(group)
        store.context.insert(try CachedFeed(item: item, group: group))
        try store.context.save()
        let api = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: RemovalTransport())
        let model = AppModel(store: store, isolated: true, apiClient: api)
        model.isAuthenticated = true
        try model.reload()
        #expect(model.feed.count == 1)
        await model.removeMember(group.members[1])
        #expect(model.feed.isEmpty)
        #expect(try store.feed().isEmpty)
        #expect(model.group?.members.map(\.identityId) == ["owner"])
        #expect(model.errorMessage != nil)
    }
}

private actor RemovalTransport: HTTPTransport {
    func data(for request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        let url = try #require(request.url)
        if request.httpMethod == "DELETE" {
            return (Data(), HTTPURLResponse(url: url, statusCode: 204, httpVersion: nil, headerFields: nil)!)
        }
        let data = Data(#"{"code":"unavailable","message":"Roster refresh unavailable"}"#.utf8)
        return (data, HTTPURLResponse(url: url, statusCode: 503, httpVersion: nil, headerFields: nil)!)
    }
}

private actor WithdrawalTransport: HTTPTransport {
    private var requestedPaths: [String] = []
    func paths() -> [String] { requestedPaths }
    func data(for request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        let url = try #require(request.url)
        requestedPaths.append(url.path)
        if request.httpMethod == "DELETE" {
            return (Data(), HTTPURLResponse(url: url, statusCode: 204, httpVersion: nil, headerFields: nil)!)
        }
        let data = Data(#"{"identityId":"viewer","group":{"id":"circle","name":"Friends","ownerId":"owner","joinCode":null,"membershipId":"new-membership","members":[]}}"#.utf8)
        return (data, HTTPURLResponse(url: url, statusCode: 200, httpVersion: nil, headerFields: nil)!)
    }
}
