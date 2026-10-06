import Foundation
import SwiftData
import Testing
import TheaterLogCore
@testable import TheaterLog

@Suite("Local-first persistence") @MainActor
struct PersistenceTests {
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

    @Test func identityResetClearsEveryPrivateTableAndCursor() throws {
        let store = try LocalStore(inMemory: true)
        store.state.identityId = "old"
        store.state.cursor = "private-cursor"
        let group = try Wire.decoder().decode(Group.self, from: Data(#"{"id":"g","name":"Circle","ownerId":"old","joinCode":"invite","membershipId":"m","members":[]}"#.utf8))
        try store.setGroup(group)
        let item = try Wire.decoder().decode(FeedItem.self, from: Data(#"{"id":"f","identityId":"old","displayName":"Friend","movie":{"id":1,"title":"Film","overview":"","releaseDate":null,"posterPath":null,"backdropPath":null},"seenDate":"2026-01-01T00:00:00Z","ratingHalfStars":null,"reaction":null,"review":null,"location":null,"updatedAt":"2026-01-01T00:00:00Z"}"#.utf8))
        store.context.insert(try CachedFeed(item: item, group: group))
        try store.saveDraft(Viewing(movieId: 1), movie: item.movie)
        try store.clearPrivateData()
        #expect(try store.entries().isEmpty)
        #expect(try store.pending().isEmpty)
        #expect(try store.movies().isEmpty)
        #expect(try store.feed().isEmpty)
        #expect(store.state.cursor == nil)
        #expect(store.state.identityId == nil)
        #expect(try store.group() == nil)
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
