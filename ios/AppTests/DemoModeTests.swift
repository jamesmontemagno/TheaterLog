import Foundation
import Testing
import TheaterLogCore
@testable import TheaterLog

@Suite("Isolated demo mode") @MainActor
struct DemoModeTests {
    @Test func openingStatusClearsAfterLoadingTheSavedDiary() async throws {
        let model = try AppModel.demo()
        #expect(model.hasIdentity)
        #expect(model.isOpeningDiary)

        await model.start()

        #expect(!model.isOpeningDiary)
        #expect(!model.diaryEntries.isEmpty)
    }

    @Test func recoveryCodeAccountIsScopedToIdentity() {
        let first = PasswordManagerSave.accountName(for: "00000000-0000-0000-0000-000000000001")
        let second = PasswordManagerSave.accountName(for: "00000000-0000-0000-0000-000000000002")
        #expect(first == "TheaterLog recovery code · 00000000-0000-0000-0000-000000000001")
        #expect(first != second)
    }

    @Test func switchingDoesNotMoveExistingVisitsOrWishlistShares() async throws {
        let model = try AppModel.demo()
        await model.start()
        let a = DemoCatalog.group, b = DemoCatalog.family
        let movie = DemoCatalog.movies[0]
        var existing = try #require(model.liveEntries.first { $0.movieId == movie.id && $0.groupId == a.id })
        await model.setWishlistShare(movie, shared: true)
        #expect(model.selectCircle(b))
        #expect(model.feed.map(\.identityId) == ["demo-jo"])
        #expect(model.sharedWishlist?.desiredShared(for: movie.id) == false)
        await model.setWishlistShare(movie, shared: true)
        existing.review = "Still for the crew"
        try model.save(existing, movie: movie)
        #expect(!model.feed.contains { $0.id == existing.id })
        var redirected = existing
        redirected.groupId = b.id; redirected.membershipId = b.membershipId
        #expect(throws: APIError.self) { try model.save(redirected, movie: movie) }
        await model.setWishlistShare(movie, shared: false)
        #expect(model.selectCircle(a))
        #expect(model.feed.first(where: { $0.id == existing.id })?.review == existing.review)
        #expect(model.sharedWishlist?.desiredShared(for: movie.id) == true)
        #expect(model.pendingCount == 0)
    }

    @Test func pushRemainsIsolatedFromSecureStorageAndTheNotificationService() async throws {
        let model = try AppModel.demo()
        await model.start()
        await model.setCircleNotifications(logs: true, wishlist: true, replies: true, reactions: true)
        await model.receivePushToken(String(repeating: "a", count: 64))
        await model.refreshPushRegistration()
        #expect(!model.canUsePush)
        #expect(model.pushPreferences.isEmpty)
        #expect(model.pushTokens.current == nil)
        #expect(!model.isPushBusy)
    }
    @Test func startupSeedsAnAuthenticatedLocalExperience() async throws {
        let model = try AppModel.demo()
        await model.start()
        #expect(model.isDemo)
        #expect(model.isAuthenticated)
        #expect(model.identityId == DemoCatalog.identityId)
        #expect(model.group == DemoCatalog.group)
        #expect(!model.feed.isEmpty)
        #expect(!model.liveEntries.isEmpty)
        #expect(model.favorites == [129, 329865])
        #expect(model.pending.isEmpty)
        #expect(model.errorMessage == nil)
        let configurationsAreInMemoryOnly = model.store.container.configurations.allSatisfy { $0.isStoredInMemoryOnly }
        #expect(configurationsAreInMemoryOnly)

        let count = model.liveEntries.count
        await model.start()
        await model.sync()
        #expect(model.liveEntries.count == count)
        let movie = try #require(DemoCatalog.movies.first)
        #expect(try await model.search(movie.title).items.contains(movie))
        #expect(await model.movie(movie.id) == movie)
        #expect(try await model.stats(for: movie) != nil)
        #expect(model.errorMessage == nil)
    }

    @Test func localEditsUpdateFeedAndStatisticsWithoutAnOutbox() async throws {
        let model = try AppModel.demo()
        await model.start()
        let movie = try #require(DemoCatalog.movies.first)
        var viewing = Viewing(movieId: movie.id, ratingHalfStars: 9, reaction: .amazing,
                              review: "A demo visit", location: ViewingLocation.homeLocation("Netflix"),
                              groupId: DemoCatalog.group.id, membershipId: DemoCatalog.group.membershipId)
        try model.save(viewing, movie: movie)
        #expect(model.feed.contains { $0.id == viewing.id && $0.review == viewing.review })
        let stats = try #require(try await model.stats(for: movie))
        #expect(stats.seen.contains { $0.identityId == DemoCatalog.identityId })
        #expect(model.pending.isEmpty)
        #expect(!model.recentLocations.contains { ViewingLocation.isHome($0) })

        viewing.review = "Edited demo visit"
        try model.save(viewing, movie: movie)
        #expect(model.feed.filter { $0.id == viewing.id }.count == 1)
        #expect(model.feed.first { $0.id == viewing.id }?.review == viewing.review)

        viewing.groupId = nil
        viewing.membershipId = nil
        try model.save(viewing, movie: movie)
        #expect(!model.feed.contains { $0.id == viewing.id })
        #expect(model.liveEntries.contains { $0.id == viewing.id })

        model.deleteViewing(viewing)
        #expect(!model.liveEntries.contains { $0.id == viewing.id })
        #expect(model.pending.isEmpty)
        #expect(try model.store.pending().isEmpty)
    }

    @Test func resetAndNewSessionsDiscardChangesWithoutAffectingOtherStores() async throws {
        let other = try LocalStore(inMemory: true)
        other.state.identityId = "other-identity"
        let movie = try #require(DemoCatalog.movies.first)
        let realVisit = Viewing(movieId: movie.id, review: "Keep me")
        try other.saveDraft(realVisit, movie: movie)

        let model = try AppModel.demo()
        await model.start()
        let originalIDs = Set(model.entries.map(\.id))
        let added = Viewing(movieId: movie.id)
        try model.save(added, movie: movie)
        model.resetDemo()
        #expect(Set(model.entries.map(\.id)) == originalIDs)
        #expect(model.pending.isEmpty)
        let relaunched = try AppModel.demo()
        await relaunched.start()
        #expect(Set(relaunched.entries.map(\.id)) == originalIDs)
        #expect(other.state.identityId == "other-identity")
        #expect(try other.entries().count == 1)
        #expect(try other.entry(realVisit.id)?.value().review == "Keep me")
        #expect(try other.pending().count == 1)
    }

    @Test func administrationAndRecoveryCannotChangeDemoIdentity() async throws {
        let model = try AppModel.demo()
        await model.start()
        await model.authenticate()
        #expect(model.errorMessage?.contains("demo mode") == true)
        await model.authenticate(recovery: "not-a-real-recovery-code")
        await model.createGroup(name: "Other", displayName: "Other")
        await model.joinGroup(code: "DEMO", displayName: "Other")
        await model.rotateInvite(enabled: false)
        await model.leaveGroup(delete: true)
        await model.withdrawShares()
        await model.deleteIdentity()
        #expect(model.errorMessage?.contains("demo mode") == true)
        #expect(model.identityId == DemoCatalog.identityId)
        #expect(model.group == DemoCatalog.group)
        #expect(model.isAuthenticated)
        #expect(model.recoveryCode == nil)
    }

    @Test func demoTransportRejectsEvenAConfiguredServer() async throws {
        let api = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: DemoTransport())
        do {
            let _: MeResponse = try await api.get("me")
            Issue.record("Demo transport must never send requests")
        } catch let error as APIError {
            #expect(error.code == "demo_mode")
        }
    }

    @Test func explicitWishlistSharingDoesNotPublishPersonalSavesOrEraseOtherMembers() async throws {
        let model = try AppModel.demo()
        await model.start()
        let movie = DemoCatalog.movies[1]
        model.toggleWishlist(movie)
        #expect(model.wishlist == [movie])
        #expect(model.sharedWishlist?.items.first(where: { $0.id == movie.id })?.members.count == 2)
        await model.setWishlistShare(movie, shared: false)
        let remaining = try #require(model.sharedWishlist?.items.first(where: { $0.id == movie.id }))
        #expect(remaining.members.map(\.displayName) == ["Sam"])
        #expect(model.sharedWishlist?.state(for: movie.id)?.shared == false)
        #expect(model.wishlist == [movie])
        #expect(model.sharedWishlist?.outbox.isEmpty == true)
        await model.setWishlistShare(movie, shared: true)
        #expect(model.sharedWishlist?.items.filter { $0.id == movie.id }.count == 1)
        #expect(model.sharedWishlist?.items.first(where: { $0.id == movie.id })?.members.count == 2)
        #expect(model.errorMessage == nil)
    }
}
