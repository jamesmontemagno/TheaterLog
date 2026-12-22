import Foundation
import Testing
@testable import TheaterLogCore

@Suite("Shared wishlist contract and durable intents")
struct WishlistTests {
    @Test func uncheckedUnknownCircleRequiresRemovalButConfirmedOrPendingRemovalDoesNot() throws {
        var snapshot = SharedWishlist(scope: WishlistScope(identityId: "me", group: try group()))
        #expect(snapshot.needsIntent(for: 42, shared: false))
        snapshot.remember(WishlistState(movieId: 42, membershipId: "membership", shared: false))
        #expect(!snapshot.needsIntent(for: 42, shared: false))
        snapshot.outbox.append(WishlistIntent(movieId: 42, shared: true))
        #expect(snapshot.needsIntent(for: 42, shared: false))
        snapshot.outbox.append(WishlistIntent(movieId: 42, shared: false))
        #expect(!snapshot.needsIntent(for: 42, shared: false))
    }

    private func group(_ membership: String = "membership") throws -> Group {
        try Wire.decoder().decode(Group.self, from: Data("""
        {"id":"circle","name":"Friends","ownerId":"me","membershipId":"\(membership)","members":[]}
        """.utf8))
    }

    @Test func writesExplicitNullAndNoViewingFields() throws {
        var intent = WishlistIntent(movieId: 42, shared: true)
        #expect(intent.write == nil)
        intent.prepare(state: WishlistState(movieId: 42, membershipId: "membership", shared: false))
        let write = try #require(intent.write)
        let object = try #require(JSONSerialization.jsonObject(with: Wire.encoder().encode(write)) as? [String: Any])
        #expect(Set(object.keys) == ["membershipId", "shared", "expectedVersion", "mutationId"])
        #expect(object["expectedVersion"] is NSNull)
        #expect(object["shared"] as? Bool == true)
        #expect(UUID(uuidString: write.mutationId) != nil)
    }

    @Test func preparedPayloadSurvivesPersistenceLostResponseAndRetry() throws {
        var snapshot = SharedWishlist(scope: WishlistScope(identityId: "me", group: try group()))
        var intent = WishlistIntent(movieId: 42, shared: true)
        intent.prepare(state: WishlistState(movieId: 42, membershipId: "membership", shared: false, version: "v1"))
        let original = try Wire.encoder().encode(intent.write)
        intent.failed("Response lost", retryable: true)
        snapshot.outbox.append(intent)
        var restored = try Wire.decoder().decode(SharedWishlist.self, from: Wire.encoder().encode(snapshot))
        restored.outbox[0].retry()
        restored.outbox[0].prepare(state: WishlistState(movieId: 42, membershipId: "different", shared: true, version: "v2"))
        #expect(try Wire.encoder().encode(restored.outbox[0].write) == original)
        #expect(restored.outbox[0].id == intent.id)
        #expect(restored.states.isEmpty)
    }

    @Test func explicitConflictRetryCreatesNewDecisionAndPreservesSuccessor() throws {
        var snapshot = SharedWishlist(scope: WishlistScope(identityId: "me", group: try group()))
        var add = WishlistIntent(movieId: 42, shared: true)
        add.prepare(state: WishlistState(movieId: 42, membershipId: "membership", shared: false, version: "v1"))
        add.status = .conflict
        let oldId = add.id
        snapshot.outbox = [add, WishlistIntent(movieId: 42, shared: false)]
        snapshot.outbox[0].retry()
        #expect(snapshot.outbox[0].write == nil)
        #expect(snapshot.outbox[0].id != oldId)
        #expect(snapshot.intent(for: 42)?.shared == true)
        #expect(snapshot.outbox.last?.shared == false)
    }

    @Test func pageMergingGroupsMoviesWithEveryMemberAndPersistsCursor() throws {
        var snapshot = SharedWishlist(scope: WishlistScope(identityId: "me", group: try group()))
        let first = try Wire.decoder().decode(WishlistPage.self, from: Data(#"""
        {"items":[{"movie":{"id":42,"title":"Film","overview":""},"members":[{"identityId":"a","displayName":"Alex"}]}],"nextCursor":"opaque"}
        """#.utf8))
        let second = try Wire.decoder().decode(WishlistPage.self, from: Data(#"""
        {"items":[{"movie":{"id":42,"title":"Film","overview":""},"members":[{"identityId":"b","displayName":"Bea"}]},{"movie":{"id":7,"title":"Earlier","overview":""},"members":[{"identityId":"c","displayName":"Chris"}]}],"nextCursor":null}
        """#.utf8))
        snapshot.apply(first, replacing: true)
        #expect(snapshot.nextCursor == "opaque")
        snapshot.apply(second, replacing: false)
        snapshot.apply(second, replacing: false)
        #expect(snapshot.items.map(\.id) == [7, 42])
        #expect(snapshot.items[1].members.map(\.displayName).sorted() == ["Alex", "Bea"])
        #expect(snapshot.nextCursor == nil)
        let restored = try Wire.decoder().decode(SharedWishlist.self, from: Wire.encoder().encode(snapshot))
        #expect(try Wire.encoder().encode(restored) == Wire.encoder().encode(snapshot))
        snapshot.apply(WishlistPage(items: []), replacing: true)
        #expect(snapshot.items.isEmpty)
    }

    @Test func scopeIncludesIdentityCircleAndIncarnation() throws {
        let original = WishlistScope(identityId: "me", group: try group())
        #expect(original != WishlistScope(identityId: "other", group: try group()))
        #expect(original != WishlistScope(identityId: "me", group: try group("rejoined")))
        var otherCircle = try group()
        otherCircle.id = "other-circle"
        #expect(original != WishlistScope(identityId: "me", group: otherCircle))
    }

    @Test func shareOfferSkipsSharedAndPendingShareButNeverQueuesAnything() throws {
        var snapshot = SharedWishlist(scope: WishlistScope(identityId: "me", group: try group()))
        #expect(snapshot.shouldOfferShare(for: 42))
        snapshot.remember(WishlistState(movieId: 42, membershipId: "membership", shared: true))
        #expect(!snapshot.shouldOfferShare(for: 42))
        snapshot.outbox.append(WishlistIntent(movieId: 42, shared: false))
        #expect(snapshot.shouldOfferShare(for: 42))
        snapshot.outbox.append(WishlistIntent(movieId: 42, shared: true))
        #expect(!snapshot.shouldOfferShare(for: 42))
        snapshot.outbox.removeAll()
        snapshot.remember(WishlistState(movieId: 42, membershipId: "membership", shared: false))
        #expect(snapshot.shouldOfferShare(for: 42))
        #expect(snapshot.outbox.isEmpty)
    }

    @Test func confirmedRemovalUpdatesCachedAttributionAndSurvivesPersistence() throws {
        var snapshot = SharedWishlist(scope: WishlistScope(identityId: "me", group: try group()))
        let members = try Wire.decoder().decode([Member].self, from: Data(#"""
        [{"identityId":"me","displayName":"Me"},{"identityId":"friend","displayName":"Friend"}]
        """#.utf8))
        snapshot.apply(WishlistPage(items: [
            WishlistItem(movie: Movie(id: 42, title: "Shared"), members: members),
            WishlistItem(movie: Movie(id: 7, title: "Mine"), members: [members[0]])
        ]), replacing: true)
        snapshot.remember(WishlistState(movieId: 42, membershipId: "membership", shared: false, version: "removed"))
        snapshot.remember(WishlistState(movieId: 7, membershipId: "membership", shared: false, version: "removed"))
        let restored = try Wire.decoder().decode(SharedWishlist.self, from: Wire.encoder().encode(snapshot))
        #expect(restored.items.map(\.id) == [42])
        #expect(restored.items[0].members.map(\.identityId) == ["friend"])
        #expect(restored.state(for: 42)?.shared == false)
    }

    @Test func confirmedRemovalPreservesOrderAndOtherMoviesAttribution() throws {
        var snapshot = SharedWishlist(scope: WishlistScope(identityId: "me", group: try group()))
        let members = try Wire.decoder().decode([Member].self, from: Data(#"""
        [{"identityId":"me","displayName":"Me"},{"identityId":"friend","displayName":"Friend"}]
        """#.utf8))
        snapshot.apply(WishlistPage(items: [
            WishlistItem(movie: Movie(id: 3, title: "First"), members: members),
            WishlistItem(movie: Movie(id: 5, title: "Second"), members: members),
            WishlistItem(movie: Movie(id: 9, title: "Third"), members: members)
        ]), replacing: true)
        snapshot.remember(WishlistState(movieId: 5, membershipId: "membership", shared: false))
        #expect(snapshot.items.map(\.id) == [3, 5, 9])
        #expect(snapshot.items[0].members.map(\.identityId) == ["me", "friend"])
        #expect(snapshot.items[1].members.map(\.identityId) == ["friend"])
        #expect(snapshot.items[2].members.map(\.identityId) == ["me", "friend"])
        snapshot.remember(WishlistState(movieId: 9, membershipId: "other-membership", shared: false))
        #expect(snapshot.items[2].members.count == 2)
    }
}
