import Foundation
import AVFoundation
import SwiftData
import Testing
import TheaterLogCore
@testable import TheaterLog

@Suite("Wrapped music") @MainActor
struct WrappedMusicTests {
    @Test func playbackMixesWithOtherAudioAndRestoresSession() {
        let session = AVAudioSession.sharedInstance()
        let previousCategory = session.category
        let previousMode = session.mode
        let previousOptions = session.categoryOptions
        let music = WrappedMusic()
        defer { music.stop() }

        music.start()
        #expect(session.category == .playback)
        #expect(session.categoryOptions.contains(.mixWithOthers))
        #expect(!music.isMuted)
        music.toggle()
        #expect(music.isMuted)
        music.toggle()
        #expect(!music.isMuted)

        music.stop()
        #expect(session.category == previousCategory)
        #expect(session.mode == previousMode)
        #expect(session.categoryOptions == previousOptions)
    }
}

@Suite("Recovery code identity") @MainActor
struct RecoveryCodeIdentityTests {
    @Test func createdAndRecoveredCodesCanBeRetrievedFromCredentialStorage() async throws {
        let store = try LocalStore(inMemory: true)
        let api = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: RecoveryTransport())
        var stored: String?
        let model = AppModel(store: store, apiClient: api, credentialReader: { stored }, credentialWriter: { stored = $0 })
        model.isOnline = false

        await model.authenticate()
        model.recoveryCode = nil
        let created = try #require(try model.savedRecoveryCode())
        #expect(created.identityId == "created-identity")
        #expect(created.code == "created-recovery-code")

        await model.authenticate(recovery: "old-code")
        model.recoveryCode = nil
        let recovered = try #require(try model.savedRecoveryCode())
        #expect(recovered.identityId == "recovered-identity")
        #expect(recovered.code == "new-recovery-code")
    }

    @Test func storedCodeIsHiddenForAnotherIdentityOrPendingReset() throws {
        let store = try LocalStore(inMemory: true)
        store.state.identityId = "active-identity"
        var credential = AppModel.Credential(identityId: "active-identity", token: "test-credential", recoveryCode: "stored-code")
        let model = AppModel(store: store, credentialReader: {
            String(decoding: try JSONEncoder().encode(credential), as: UTF8.self)
        }, credentialWriter: { _ in
            Issue.record("Reading a saved recovery code must not write credentials.")
        })
        model.isAuthenticated = true
        #expect(try model.savedRecoveryCode()?.code == "stored-code")

        credential.identityId = "other-identity"
        #expect(try model.savedRecoveryCode() == nil)

        credential.identityId = "active-identity"
        credential.requiresReset = true
        #expect(try model.savedRecoveryCode() == nil)
    }

    @Test(arguments: [1, 2])
    func recoveryCodeStaysPairedWithResponseWhenCredentialWriteFails(_ failingWrite: Int) async throws {
        let store = try LocalStore(inMemory: true)
        store.state.identityId = "previous-identity"
        try store.context.save()
        let api = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: RecoveryTransport())
        var writes = 0
        let model = AppModel(store: store, isolated: true, apiClient: api, credentialWriter: { _ in
            writes += 1
            if writes == failingWrite { throw CocoaError(.fileWriteUnknown) }
        })
        model.isOnline = false

        await model.authenticate(recovery: "old-code")

        #expect(writes == failingWrite)
        #expect(model.recoveryCode?.identityId == "recovered-identity")
        #expect(model.recoveryCode?.code == "new-recovery-code")
        #expect(model.errorMessage != nil)
        if failingWrite == 1 { #expect(model.identityId == "previous-identity") }
    }
}

private struct RecoveryTransport: HTTPTransport {
    func data(for request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        let url = try #require(request.url)
        let body: String
        switch (request.httpMethod, url.path) {
        case ("POST", "/api/v1/identity"):
            body = #"{"identityId":"created-identity","credential":"first-credential","recoveryCode":"created-recovery-code"}"#
        case ("POST", "/api/v1/identity/recover"):
            body = #"{"identityId":"recovered-identity","credential":"test-credential","recoveryCode":"new-recovery-code"}"#
        default:
            throw URLError(.unsupportedURL)
        }
        return (Data(body.utf8), HTTPURLResponse(url: url, statusCode: 200, httpVersion: nil, headerFields: nil)!)
    }
}

@Suite("Multiple circles on one device") @MainActor
struct CirclePersistenceTests {
    let a = DemoCatalog.group
    let b = DemoCatalog.family
    let movie = DemoCatalog.movies[0]

    private func model(_ transport: any HTTPTransport, isolated: Bool = true) throws -> AppModel {
        let store = try LocalStore(inMemory: true)
        store.state.identityId = DemoCatalog.identityId
        try store.setDirectory(DemoCatalog.directory)
        try store.context.save()
        let api = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: transport)
        let model = AppModel(store: store, isolated: isolated, apiClient: api)
        model.isAuthenticated = true
        try model.reload()
        return model
    }

    private func watchedVisits() throws -> [FeedItem] {
        let sample = try #require(DemoCatalog.friendFeed().first)
        return (0..<31).map { index in
            var item = sample
            item.id = "visit-\(index)"
            item.updatedAt = sample.updatedAt.addingTimeInterval(-Double(index))
            return item
        }
    }

    @Test func watchedPagesSurviveAutomaticSyncUntilRefreshOrExit() async throws {
        let visits = try watchedVisits()
        let transport = DirectoryTransport(groups: [a, b], feed: visits)
        let model = try model(transport, isolated: false)
        await model.retryFeed()
        #expect(await transport.requests == ["/api/v1/groups/\(a.id)/feed"])
        #expect(model.feed.count == 15)
        await model.loadMoreFeed()
        #expect(model.feed.count == 30)
        await model.loadMoreFeed()
        #expect(model.feed.map(\.id) == visits.map(\.id))
        #expect(model.feedCursor == nil)

        await model.sync()
        #expect(model.completedSyncs == 1)
        #expect(model.feed.count == 31)
        #expect(await transport.feedQueries == ["limit=15", "limit=15&cursor=15", "limit=15&cursor=30"])
        await model.sync(refreshWatched: true)
        #expect(model.feed.count == 15)
        await model.loadMoreFeed()
        #expect(model.feed.count == 30)
        model.endFeedBrowsing()
        await model.sync()
        #expect(model.feed.count == 15)
    }

    @Test func failedWatchedRefreshPreservesEarlierVisitsAndCursor() async throws {
        let transport = try DirectoryTransport(groups: [a, b], feed: watchedVisits())
        let model = try model(transport)
        await model.retryFeed()
        await model.loadMoreFeed()
        await transport.failNextFeed()
        await model.retryFeed()
        #expect(model.feedError != nil)
        #expect(model.feed.count == 30)
        #expect(model.feedCursor == "30")
        await model.loadMoreFeed()
        #expect(model.feed.count == 31)
        #expect(model.feedError == nil)
        await model.retryFeed()
        #expect(model.feed.count == 15)
        #expect(model.feedCursor == "15")
    }

    @Test func switchingRefreshesACircleOnlyWhenItsWatchedFeedIsStale() async throws {
        let transport = try DirectoryTransport(groups: [a, b], feed: watchedVisits())
        let model = try model(transport)
        await model.retryFeed()
        #expect(!model.needsCircleRefresh(a))
        #expect(model.needsCircleRefresh(b))

        #expect(model.selectCircle(b))
        await model.refreshCircleIfStale()
        #expect(await transport.requests.filter { $0.hasSuffix("/feed") }
            == ["/api/v1/groups/\(a.id)/feed", "/api/v1/groups/\(b.id)/feed"])
        #expect(await transport.requests.contains { $0.hasSuffix("/groups/\(b.id)/wishlist") })
        #expect(model.feed.count == 15)
        #expect(!model.isRefreshingCircle)

        // Switching back within five minutes keeps the saved pages without another request.
        #expect(model.selectCircle(a))
        await model.refreshCircleIfStale()
        #expect(await transport.requests.filter { $0.hasSuffix("/feed") }.count == 2)
        #expect(model.needsCircleRefresh(a, now: .now.addingTimeInterval(AppModel.circleRefreshInterval)))
    }

    @Test func inactiveWritesSurviveRestartAndUseOriginalMembershipOnReconnect() async throws {
        let transport = MultiCircleTransport()
        let model = try model(transport)
        model.isOnline = false
        let entry = Viewing(movieId: movie.id, groupId: a.id, membershipId: a.membershipId)
        try model.save(entry, movie: movie)
        let pending = try #require(model.pending.first)
        await model.setWishlistShare(movie, shared: true)
        let firstIntent = try #require(model.sharedWishlist?.intent(for: movie.id))
        #expect(model.selectCircle(b))
        #expect(model.sharedWishlist?.outbox.isEmpty == true)
        await model.setWishlistShare(movie, shared: true)
        let secondIntent = try #require(model.sharedWishlist?.intent(for: movie.id))
        #expect(model.pendingCount == 3)
        #expect(model.pending == [pending])
        #expect(await transport.requests.isEmpty)

        // Run the real sync loop against the fixture without starting Keychain or path monitoring.
        let reopened = AppModel(store: model.store, apiClient: model.api)
        reopened.isAuthenticated = true
        try reopened.reload()
        #expect(reopened.group == b)
        await reopened.sync()
        #expect(reopened.pendingCount == 0)
        #expect(reopened.group == b)
        #expect(reopened.liveEntries.first?.membershipId == a.membershipId)
        #expect(await transport.visitWrites == [pending.write])
        let wishlist = await transport.wishlistWrites
        #expect(wishlist.map(\.membershipId) == [a.membershipId, b.membershipId])
        #expect(wishlist.map(\.mutationId) == [firstIntent.id, secondIntent.id])
        #expect(await transport.requests.contains("/api/v1/groups/\(b.id)/feed"))
        #expect(await !transport.requests.contains("/api/v1/groups/\(a.id)/feed"))
    }

    @Test func logSharedWithSeveralCirclesQueuesLinkedCopiesEditsAndDeletesThemTogether() throws {
        let model = try model(MultiCircleTransport())
        model.isOnline = false
        let id = try model.save(Viewing(movieId: movie.id, review: "Both"), movie: movie, circles: [a, b])
        #expect(model.liveEntries.count == 2)
        let entry = try #require(model.diaryEntries.first)
        #expect(model.diaryEntries.count == 1)
        #expect(model.circles(of: entry) == [a, b])
        let set = try #require(model.liveEntries.first?.shareSetId)
        #expect(Set(model.pending.compactMap(\.write.groupId)) == [a.id, b.id])
        #expect(model.pending.allSatisfy { $0.write.shareSetId == set })

        let original = try #require(model.liveEntries.first { $0.id == id })
        let edit = try model.beginViewingEdit(original)
        var edited = original
        edited.review = "Only A"
        try model.save(edited, movie: movie, circles: [a], editing: edit)
        #expect(model.liveEntries.map(\.review) == ["Only A"])
        #expect(model.liveEntries.first?.groupId == a.id)
        #expect(model.pending.filter(\.isDelete).count == 1)

        model.deleteViewing(try #require(model.diaryEntries.first))
        #expect(model.diaryEntries.isEmpty)
    }

    @Test(arguments: ["primary", "linked", "staged deletion", "new remote version", "new copy"])
    func staleVisitEditorDoesNotSaveOrDeleteAnyCopy(_ change: String) throws {
        let model = try model(MultiCircleTransport())
        model.isOnline = false
        let id = try model.save(Viewing(movieId: movie.id, review: "Both"), movie: movie, circles: [a, b])
        let original = try #require(model.liveEntries.first { $0.id == id })
        let linked = try #require(model.liveEntries.first { $0.id != id })
        let edit = try model.beginViewingEdit(original)
        let row = try #require(try model.store.entry(change == "primary" ? original.id : linked.id))
        var updated = try row.value()
        if change == "new copy" {
            updated.id = UUID().uuidString.lowercased()
            model.store.context.insert(try LocalEntry(viewing: updated))
            try model.store.context.save()
        } else if change == "staged deletion" {
            updated.deleted = true
            try model.store.saveDraft(updated, movie: movie, deleting: true)
        } else {
            updated.version = "new-version"
            if change == "new remote version" { row.server = try Wire.encoder().encode(updated) }
            else { try row.set(updated) }
            try model.store.context.save()
        }
        try model.reload()
        let persisted = model.entries
        let pending = model.pending
        var draft = original
        draft.review = "Stale edit"
        #expect(throws: APIError.self) {
            try model.save(draft, movie: movie, circles: [a], editing: edit)
        }
        try model.reload()
        #expect(model.entries == persisted)
        #expect(model.pending == pending)
    }

    @Test(arguments: [false, true])
    func keepingOneLinkedConflictPrivateDetachesItFromTheOtherCopy(remoteDeleted: Bool) async throws {
        let model = try model(MultiCircleTransport())
        model.isOnline = false
        let id = try model.save(Viewing(movieId: movie.id, review: "Keep my edit"), movie: movie, circles: [a, b])
        let mutation = try #require(model.pending.first { $0.entryId == id })
        let row = try #require(try model.store.entry(id))
        var remote = try row.value()
        remote.version = "server-version"
        remote.deleted = remoteDeleted
        row.server = try Wire.encoder().encode(remote)
        if remoteDeleted { try row.set(remote) }
        try model.store.context.save()

        await model.resolve(mutation, keepLocal: true)

        let privateVisit = try #require(model.liveEntries.first { $0.groupId == nil })
        #expect(privateVisit.shareSetId == nil)
        #expect((privateVisit.id != id) == remoteDeleted)
        #expect(model.diaryEntries.count == 2)
        let privateWrite = try #require(model.pending.first { $0.entryId == privateVisit.id })
        #expect(privateWrite.write.shareSetId == nil)
        #expect(privateWrite.write.membershipId == nil)
        #expect(privateWrite.write.expectedVersion == (remoteDeleted ? nil : "server-version"))
        if remoteDeleted { #expect(try model.store.entry(id)?.value().deleted == true) }
    }

    @Test func wishlistPickerQueuesOneIntentPerChangedCircle() async throws {
        let model = try model(MultiCircleTransport())
        model.isOnline = false
        let audience = try #require(model.wishlistAudience)
        await model.setWishlistShare(movie, selected: [a.id, b.id], audience: audience)
        #expect(model.wishlistPendingCount == 2)
        #expect(model.wishlistShares(for: movie.id).map(\.desired) == [true, true])
        await model.setWishlistShare(movie, selected: [b.id], audience: audience)
        #expect(model.wishlistShares(for: movie.id).map(\.desired) == [false, true])
        await model.setWishlistShare(movie, selected: [b.id], audience: audience)
        #expect(model.wishlistPendingCount == 3)
    }

    @Test(arguments: [false, true])
    func wishlistPickerRemovesAnUncheckedUnknownShareButSkipsConfirmedUnshared(confirmed: Bool) async throws {
        let transport = MultiCircleTransport()
        let model = try model(transport)
        let audience = try #require(model.wishlistAudience)
        await transport.setWishlistState(in: b, shared: !confirmed)
        if confirmed { await model.loadWishlistStates(movie.id) }
        model.toggleWishlist(movie)

        await model.setWishlistShare(movie, selected: [a.id], audience: audience)

        let writes = await transport.wishlistWrites
        #expect(writes.map(\.membershipId) == (confirmed ? [a.membershipId] : [a.membershipId, b.membershipId]))
        #expect(writes.map(\.shared) == (confirmed ? [true] : [true, false]))
        #expect(model.wishlistShares(for: movie.id).map { $0.state?.shared } == [true, false])
        #expect(model.wishlist == [movie])
    }

    @Test func wishlistPickerRejectsChangesEvenToAnUncheckedCircle() async throws {
        let transport = MultiCircleTransport()
        let model = try model(transport)
        let offered = try #require(model.wishlistAudience)
        var directory = model.directory
        directory.retire(b.key)
        try model.store.setDirectory(directory)
        try model.reload()

        #expect(!model.isCurrentWishlistAudience(offered))
        await model.setWishlistShare(movie, selected: [a.id], audience: offered)
        #expect(model.wishlistPendingCount == 0)
        #expect(await transport.requests.isEmpty)
    }

    @Test(arguments: [false, true])
    func heldInactiveWishlistLookupOnlyYieldsToNewerChangesInItsOwnCircle(sameCircle: Bool) async throws {
        let transport = MultiCircleTransport()
        let model = try model(transport)
        await transport.holdWishlistState(in: b)
        let lookup = Task { await model.loadWishlistStates(movie.id) }
        await transport.waitForHeldWishlistState()

        let share = try #require(model.wishlistShares(for: movie.id).first { $0.group == (sameCircle ? b : a) })
        await model.setWishlistShare(movie, shared: true, in: share)
        await transport.releaseWishlistState()
        await lookup.value

        let inactive = try #require(model.wishlistShares(for: movie.id).first { $0.group == b })
        #expect(inactive.state?.shared == sameCircle)
        #expect(await transport.wishlistWrites.map(\.membershipId) == [(sameCircle ? b : a).membershipId])
        #expect(model.group == a)
    }

    @Test func inactiveWishlistConflictRecoversOnlyThatCircleWithFreshVersion() async throws {
        let transport = MultiCircleTransport()
        let model = try model(transport)
        let audience = try #require(model.wishlistAudience)
        await transport.conflictNextWishlistWrite(in: a)
        await transport.conflictNextWishlistWrite(in: b)
        await model.setWishlistShare(movie, selected: [a.id, b.id], audience: audience)
        let shares = model.wishlistShares(for: movie.id)
        let inactive = try #require(shares.first { $0.group == b })
        let conflict = try #require(inactive.pending)
        #expect(conflict.status == .conflict)
        #expect(inactive.state?.version == "other-device")
        #expect(shares.first { $0.group == a }?.pending?.status == .conflict)

        await model.retryWishlistShare(movie.id, scope: inactive.scope, intentId: conflict.id)

        let writes = await transport.wishlistWrites
        #expect(writes.map(\.membershipId) == [a.membershipId, b.membershipId, b.membershipId])
        #expect(writes.last?.mutationId != conflict.id)
        #expect(writes.last?.expectedVersion == "other-device")
        #expect(model.wishlistShares(for: movie.id).first { $0.group == b }?.pending == nil)
        #expect(model.wishlistShares(for: movie.id).first { $0.group == a }?.pending?.status == .conflict)
        #expect(model.group == a)
    }

    @Test func legacyUpgradeAndRemovalKeepUnrelatedPendingWorkAndRequireSelection() async throws {
        let transport = MultiCircleTransport()
        let model = try model(transport)
        try model.store.setGroup(a)
        try model.reload()
        #expect(!model.directory.canAdd)
        try await model.refreshDirectory()
        #expect(model.group == a)
        model.isOnline = false
        for circle in [a, b] {
            model.selectCircle(circle)
            try model.save(Viewing(movieId: movie.id, groupId: circle.id, membershipId: circle.membershipId), movie: movie)
            await model.setWishlistShare(movie, shared: true)
        }
        model.selectCircle(a)
        await transport.removeCrew()
        try await model.refreshDirectory()
        try model.reload()
        try await model.refreshDirectory()
        #expect(model.group == nil && model.directory.needsSelection)
        #expect(model.liveEntries.count == 2)
        #expect(model.pending.first(where: { $0.write.groupId == a.id })?.status == .blocked)
        #expect(model.pending.first(where: { $0.write.groupId == b.id })?.status == .queued)
        #expect(model.wishlistPendingCount == 1)
        #expect(!model.selectCircle(a))
        #expect(model.selectCircle(b))
        #expect(model.sharedWishlist?.outbox.count == 1)
    }

    @Test(arguments: [200, 403])
    func switchingBackRejectsStaleStats(_ status: Int) async throws {
        let transport = CrewStatsTransport(status: status, held: true)
        let model = try model(transport)
        let request = Task { try await model.stats(for: movie) }
        await transport.waitForHeldRequest()
        model.selectCircle(b)
        model.selectCircle(a)
        await transport.releaseRequest()
        #expect(try await request.value == nil)
        #expect(model.errorMessage == nil)
        #expect(await transport.paths().count == 1)
    }

    @Test func independentConsentAndInactiveManagementNeverSelectTheTarget() async throws {
        let transport = MultiCircleTransport()
        let model = try model(transport)
        model.pushCredentialFingerprint = "original"
        model.pushPreferences = [a, b].map { circle in
            PushPreferences(identityId: DemoCatalog.identityId, groupId: circle.id, membershipId: circle.membershipId,
                            credentialFingerprint: "original", logs: circle == a, replies: circle == b)
        }
        let registration = model.registration(token: "token")
        #expect(registration.subscriptions?.map(\.logs) == [true, false])
        #expect(registration.subscriptions?.map(\.replies) == [false, true])
        #expect(await model.verifiedPushTarget(b.membershipId) == b)
        #expect(model.group == a)
        model.selectCircle(b)
        #expect(model.registration(token: "token") == registration)
        await model.leaveGroup(delete: true, target: a)
        #expect(await transport.requests.contains("/api/v1/groups/\(a.id)"))
        #expect(model.group == b)
        #expect(await model.verifiedPushTarget(a.membershipId) == nil)
        #expect(model.registration(token: "token").subscriptions?.map(\.membershipId) == [b.membershipId])
        model.pushCredentialFingerprint = "recovered"
        #expect(model.registration(token: "token").subscriptions == [])
    }

    @Test func pulledVisitForMembershipAddedAfterDirectoryReadKeepsItsAudience() async throws {
        let transport = DirectoryTransport(groups: [a], afterSync: [a, b],
            visit: Viewing(movieId: movie.id, groupId: b.id, membershipId: b.membershipId, version: "server"))
        let store = try LocalStore(inMemory: true)
        store.state.identityId = DemoCatalog.identityId
        try store.setDirectory(CircleDirectory(legacy: a))
        try store.context.save()
        let model = AppModel(store: store, apiClient: APIClient(baseURL: URL(string: "https://example.com/api/v1")!,
                                                                transport: transport))
        model.isAuthenticated = true
        try model.reload()

        await model.sync()

        let visit = try #require(model.liveEntries.first)
        #expect(visit.groupId == b.id && visit.membershipId == b.membershipId)
        #expect(model.directory.audience(of: visit) == b)
        #expect(model.group == a)
        #expect(await transport.requests.filter { $0.hasSuffix("/me") }.count == 2)
    }

    @Test func retiredAudienceStaysStoredButIsPrivateAndCanOnlyJoinTheActiveCircle() async throws {
        let model = try model(DirectoryTransport(groups: [a]))
        let shared = Viewing(movieId: movie.id, groupId: b.id, membershipId: b.membershipId, version: "server")
        model.store.context.insert(try LocalEntry(viewing: shared))
        try model.store.context.save()
        try model.reload()
        try await model.refreshDirectory()

        let stored = try #require(model.liveEntries.first)
        #expect(stored.groupId == b.id && stored.membershipId == b.membershipId)
        #expect(model.directory.audience(of: stored) == nil)
        #expect(throws: APIError.self) { try model.save(stored, movie: movie) }
        var reshared = stored
        reshared.groupId = a.id; reshared.membershipId = a.membershipId
        try model.save(reshared, movie: movie)
        #expect(model.pending.first?.write.groupId == a.id)
    }

    @Test func notificationTargetSurvivesRosterRefreshButNotExplicitSelection() async throws {
        var grown = a
        grown.members.append(try Wire.decoder().decode(Member.self, from: Data(#"{"identityId":"riley","displayName":"Riley"}"#.utf8)))
        let transport = DirectoryTransport(groups: [grown, b])
        let model = try model(transport)
        let epoch = model.circleEpoch
        #expect(await model.verifiedPushTarget(b.membershipId) == b)
        #expect(model.circleEpoch != epoch)
        #expect(model.group == grown)

        await transport.holdDirectoryReads()
        let tap = Task { await model.verifiedPushTarget(b.membershipId) }
        await transport.waitForHeldRequest()
        #expect(model.selectCircle(b))
        await transport.releaseRequest()
        #expect(await tap.value == nil)
    }
}

/// Serves `/me` and one sync page. `afterSync` replaces the directory once the sync page was read,
/// as if another device joined a circle in between.
private actor DirectoryTransport: HTTPTransport {
    private(set) var requests: [String] = []
    private(set) var feedQueries: [String] = []
    private let feed: [FeedItem]
    private var failFeed = false
    private var groups: [Group]
    private let afterSync: [Group]?
    private let visit: Viewing?
    private var holding = false
    private var gate: CheckedContinuation<Void, Never>?
    private var observer: CheckedContinuation<Void, Never>?

    init(groups: [Group], afterSync: [Group]? = nil, visit: Viewing? = nil, feed: [FeedItem] = []) {
        self.groups = groups; self.afterSync = afterSync; self.visit = visit; self.feed = feed
    }
    func failNextFeed() { failFeed = true }
    func holdDirectoryReads() { holding = true }
    func waitForHeldRequest() async {
        if gate != nil { return }
        await withCheckedContinuation { observer = $0 }
    }
    func releaseRequest() { holding = false; gate?.resume(); gate = nil }

    func data(for request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        let url = try #require(request.url)
        requests.append(url.path)
        var status = 200
        let data: Data
        if url.lastPathComponent == "me" {
            if holding {
                await withCheckedContinuation { continuation in
                    gate = continuation
                    observer?.resume(); observer = nil
                }
            }
            let list = String(decoding: try Wire.encoder().encode(groups), as: UTF8.self)
            data = Data("{\"identityId\":\"\(DemoCatalog.identityId)\",\"group\":null,\"groups\":\(list)}".utf8)
        } else if url.lastPathComponent == "sync" {
            let first = !(url.query ?? "").contains("cursor=")
            let items = first ? visit.map { [$0] } ?? [] : []
            let list = String(decoding: try Wire.encoder().encode(items), as: UTF8.self)
            data = Data("{\"items\":\(list),\"nextCursor\":\"sync-1\",\"hasMore\":false}".utf8)
            if first, let afterSync { groups = afterSync }
        } else if url.lastPathComponent == "feed" {
            feedQueries.append(url.query ?? "")
            if failFeed { failFeed = false; throw URLError(.notConnectedToInternet) }
            let query = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems ?? []
            let offset = Int(query.first { $0.name == "cursor" }?.value ?? "0") ?? 0
            let limit = try #require(Int(query.first { $0.name == "limit" }?.value ?? ""))
            let items = Array(feed.dropFirst(offset).prefix(limit))
            let list = String(decoding: try Wire.encoder().encode(items), as: UTF8.self)
            let next = offset + items.count
            let cursor = next < feed.count ? "\"\(next)\"" : "null"
            data = Data("{\"items\":\(list),\"nextCursor\":\(cursor)}".utf8)
        } else if url.lastPathComponent == "wishlist" {
            data = Data(#"{"items":[],"nextCursor":null}"#.utf8)
        } else {
            status = 404
            data = Data(#"{"code":"not_found","message":"Not in this fixture."}"#.utf8)
        }
        return (data, HTTPURLResponse(url: url, statusCode: status, httpVersion: nil, headerFields: nil)!)
    }
}

private actor MultiCircleTransport: HTTPTransport {
    private(set) var requests: [String] = []
    private(set) var visitWrites: [ViewingWrite] = []
    private(set) var wishlistWrites: [WishlistWrite] = []
    private var groups = DemoCatalog.directory.groups
    private var wishlistState: [String: (shared: Bool, version: String?)] = [:]
    private var conflictMemberships: Set<String> = []
    private var holdMembership: String?
    private var wishlistGate: CheckedContinuation<Void, Never>?
    private var wishlistObserver: CheckedContinuation<Void, Never>?
    func removeCrew() { groups.removeAll { $0.id == DemoCatalog.group.id } }
    func setWishlistState(in group: Group, shared: Bool) { wishlistState[group.membershipId] = (shared, "initial") }
    func conflictNextWishlistWrite(in group: Group) { conflictMemberships.insert(group.membershipId) }
    func holdWishlistState(in group: Group) { holdMembership = group.membershipId }
    func waitForHeldWishlistState() async {
        if wishlistGate != nil { return }
        await withCheckedContinuation { wishlistObserver = $0 }
    }
    func releaseWishlistState() { wishlistGate?.resume(); wishlistGate = nil }

    func data(for request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        let url = try #require(request.url)
        requests.append(url.path)
        var data = Data()
        if request.httpMethod == "DELETE" {
            removeCrew()
        } else if url.lastPathComponent == "me" {
            let list = String(decoding: try Wire.encoder().encode(groups), as: UTF8.self)
            data = Data("{\"identityId\":\"demo-alex\",\"group\":null,\"groups\":\(list)}".utf8)
        } else if url.lastPathComponent == "sync" {
            data = Data(#"{"items":[],"nextCursor":"sync-1","hasMore":false}"#.utf8)
        } else if url.lastPathComponent == "feed" || url.lastPathComponent == "wishlist" {
            data = Data(#"{"items":[],"nextCursor":null}"#.utf8)
        } else if url.path.contains("/viewings/") {
            let write = try Wire.decoder().decode(ViewingWrite.self, from: #require(request.httpBody))
            visitWrites.append(write)
            data = try Wire.encoder().encode(Viewing(id: url.lastPathComponent, movieId: write.movieId,
                groupId: write.groupId, membershipId: write.membershipId, version: "synced"))
        } else {
            let circle = try #require(groups.first { url.path.contains("/groups/\($0.id)/wishlist/") })
            let membership = circle.membershipId
            if let body = request.httpBody {
                let write = try Wire.decoder().decode(WishlistWrite.self, from: body)
                wishlistWrites.append(write)
                if conflictMemberships.remove(membership) != nil {
                    wishlistState[membership] = (false, "other-device")
                    return (Data(#"{"code":"conflict","message":"Changed on another device"}"#.utf8),
                            HTTPURLResponse(url: url, statusCode: 409, httpVersion: nil, headerFields: nil)!)
                }
                wishlistState[membership] = (write.shared, "v\(wishlistWrites.count)")
            }
            let state = wishlistState[membership] ?? (false, nil)
            data = try Wire.encoder().encode(WishlistState(movieId: try #require(Int(url.lastPathComponent)),
                membershipId: membership, shared: state.shared, version: state.version))
            if request.httpMethod == "GET", holdMembership == membership {
                holdMembership = nil
                await withCheckedContinuation {
                    wishlistGate = $0
                    wishlistObserver?.resume()
                    wishlistObserver = nil
                }
            }
        }
        return (data, HTTPURLResponse(url: url, statusCode: data.isEmpty ? 204 : 200, httpVersion: nil, headerFields: nil)!)
    }
}

@Suite("Background sync error presentation") @MainActor
struct BackgroundSyncErrorTests {
    private func makeModel() throws -> AppModel {
        let store = try LocalStore(inMemory: true)
        store.state.identityId = "viewer"
        try store.saveDraft(Viewing(movieId: 42, review: "Unsynced work"), movie: Movie(id: 42, title: "Film"))
        let model = AppModel(store: store, isolated: true)
        model.isAuthenticated = true
        try model.reload()
        return model
    }

    @Test(arguments: [URLError.Code.networkConnectionLost, .notConnectedToInternet, .timedOut])
    func transientSyncFailureKeepsCredentialAndExactPendingWorkWithoutPopup(_ code: URLError.Code) async throws {
        let model = try makeModel()
        let before = try Wire.encoder().encode(model.pending)

        await model.handle(URLError(code), backgroundSync: true)

        #expect(model.errorMessage == nil)
        #expect(model.syncError?.contains("saved on this device") == true)
        #expect(model.isAuthenticated)
        #expect(model.identityId == "viewer")
        #expect(try Wire.encoder().encode(model.pending) == before)
        #expect(model.liveEntries.first?.review == "Unsynced work")
    }

    @Test func retryableServerFailureIsVisibleWithoutModalAlert() async throws {
        let model = try makeModel()
        await model.handle(APIError(status: 503, code: "unavailable", message: "Try again later."), backgroundSync: true)
        #expect(model.syncError?.contains("Try again later.") == true)
        #expect(model.errorMessage == nil)
        #expect(model.isAuthenticated)
    }

    @Test func actualRevocationStillRequiresRecoveryAndKeepsLocalDiary() async throws {
        let model = try makeModel()
        await model.handle(URLError(.networkConnectionLost), backgroundSync: true)
        await model.handle(APIError(status: 401, code: "revoked", message: "Revoked."), backgroundSync: true)
        #expect(!model.isAuthenticated)
        #expect(model.syncError == nil)
        #expect(model.errorMessage == AppModel.revokedCredentialMessage)
        #expect(model.identityId == "viewer")
        #expect(model.pending.count == 1)
        #expect(model.liveEntries.first?.review == "Unsynced work")
    }

    @Test func cancellationDoesNotPresentAnError() async throws {
        let model = try makeModel()
        await model.handle(CancellationError(), backgroundSync: true)
        await model.handle(URLError(.cancelled), backgroundSync: true)
        #expect(model.syncError == nil)
        #expect(model.errorMessage == nil)
        #expect(model.isAuthenticated)
    }

    @Test func interactiveAndSecurityFailuresRemainActionable() async throws {
        let model = try makeModel()
        await model.handle(URLError(.networkConnectionLost))
        #expect(model.errorMessage != nil)
        #expect(model.syncError == nil)
        model.errorMessage = nil
        await model.handle(URLError(.serverCertificateUntrusted), backgroundSync: true)
        #expect(model.errorMessage != nil)
        #expect(model.syncError == nil)
    }
}

@Suite("Wrapped membership reconciliation") @MainActor
struct WrappedMembershipTests {
    @Test(arguments: [200, 503])
    func conflictClearsEveryCachedYearAndRefreshesDirectory(_ directoryStatus: Int) async throws {
        let transport = WrappedMembershipTransport(directoryStatus: directoryStatus)
        let store = try LocalStore(inMemory: true)
        store.state.identityId = "viewer"
        try store.setGroup(WishlistTestTransport.group())
        try store.context.save()
        let api = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: transport)
        let model = AppModel(store: store, isolated: true, apiClient: api)
        model.isAuthenticated = true
        try model.reload()

        _ = try await model.circleWrapped(year: 2024)
        _ = try await model.circleWrapped(year: 2025)
        #expect(model.cachedCircleWrapped(year: 2024) != nil)
        #expect(model.cachedCircleWrapped(year: 2025) != nil)
        do {
            _ = try await model.circleWrapped(year: 2025)
            Issue.record("Expected a membership conflict")
        } catch { #expect(error is APIError) }

        #expect(model.cachedCircleWrapped(year: 2024) == nil)
        #expect(model.cachedCircleWrapped(year: 2025) == nil)
        #expect(await transport.paths().contains("/api/v1/me"))
        if directoryStatus == 200 {
            #expect(model.group?.membershipId == "new-membership")
            _ = try await model.circleWrapped(year: 2025)
            #expect(await transport.queries().last?.contains("membershipId=new-membership") == true)
        } else {
            #expect(model.group?.membershipId == "membership")
        }
    }

    @Test func transientWrappedFailureRetainsCachedSummary() async throws {
        let transport = WrappedMembershipTransport(wrappedFailure: 503)
        let store = try LocalStore(inMemory: true)
        store.state.identityId = "viewer"
        try store.setGroup(WishlistTestTransport.group())
        try store.context.save()
        let api = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: transport)
        let model = AppModel(store: store, isolated: true, apiClient: api)
        model.isAuthenticated = true
        try model.reload()

        _ = try await model.circleWrapped(year: 2024)
        _ = try await model.circleWrapped(year: 2025)
        do {
            _ = try await model.circleWrapped(year: 2025)
            Issue.record("Expected a transient failure")
        } catch { #expect(error is APIError) }
        #expect(model.cachedCircleWrapped(year: 2025) != nil)
        #expect(!(await transport.paths()).contains("/api/v1/me"))
    }

    @Test func inFlightSummaryCannotRestoreCacheAfterConflict() async throws {
        let transport = WrappedMembershipTransport(directoryStatus: 503, holdSecond: true)
        let store = try LocalStore(inMemory: true)
        store.state.identityId = "viewer"
        try store.setGroup(WishlistTestTransport.group())
        try store.context.save()
        let api = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: transport)
        let model = AppModel(store: store, isolated: true, apiClient: api)
        model.isAuthenticated = true
        try model.reload()

        _ = try await model.circleWrapped(year: 2024)
        let oldRequest = Task { try await model.circleWrapped(year: 2024) }
        await transport.waitForHeldRequest()
        do {
            _ = try await model.circleWrapped(year: 2025)
            Issue.record("Expected a membership conflict")
        } catch { #expect(error is APIError) }
        await transport.releaseRequest()
        do {
            _ = try await oldRequest.value
            Issue.record("Expected the old request to be cancelled")
        } catch { #expect(error is CancellationError) }
        #expect(model.cachedCircleWrapped(year: 2024) == nil)
    }
}

private actor WrappedMembershipTransport: HTTPTransport {
    private let directoryStatus: Int
    private let wrappedFailure: Int
    private let holdSecond: Bool
    private var requestedPaths: [String] = []
    private var requestedQueries: [String] = []
    private var wrappedCalls = 0
    private var gate: CheckedContinuation<Void, Never>?
    private var observer: CheckedContinuation<Void, Never>?

    init(directoryStatus: Int = 200, wrappedFailure: Int = 409, holdSecond: Bool = false) {
        self.directoryStatus = directoryStatus
        self.wrappedFailure = wrappedFailure
        self.holdSecond = holdSecond
    }

    func paths() -> [String] { requestedPaths }
    func queries() -> [String] { requestedQueries }
    func waitForHeldRequest() async {
        if gate != nil { return }
        await withCheckedContinuation { observer = $0 }
    }
    func releaseRequest() { gate?.resume(); gate = nil }

    func data(for request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        let url = try #require(request.url)
        requestedPaths.append(url.path)
        func response(_ data: Data, _ status: Int = 200) -> (Data, HTTPURLResponse) {
            (data, HTTPURLResponse(url: url, statusCode: status, httpVersion: nil, headerFields: nil)!)
        }
        if url.lastPathComponent == "me" {
            guard directoryStatus == 200 else {
                return response(Data(#"{"code":"unavailable","message":"Try again"}"#.utf8), directoryStatus)
            }
            let group = try Wire.encoder().encode(WishlistTestTransport.group("new-membership"))
            return response(Data("{\"identityId\":\"viewer\",\"group\":\(String(decoding: group, as: UTF8.self))}".utf8))
        }
        requestedQueries.append(url.query ?? "")
        wrappedCalls += 1
        let call = wrappedCalls
        if call == 2 && holdSecond {
            await withCheckedContinuation { continuation in
                gate = continuation
                observer?.resume(); observer = nil
            }
        }
        if call == 3 {
            return response(Data(#"{"code":"conflict","message":"Membership changed"}"#.utf8), wrappedFailure)
        }
        let yearValue = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems?
            .first { $0.name == "year" }?.value ?? ""
        let year = Int(yearValue) ?? 2025
        let wrapped = WrappedPresentation.circle(feed: [], group: try WishlistTestTransport.group(), year: year)
        return response(try Wire.encoder().encode(wrapped))
    }
}

@Suite("Wishlist crew statistics isolation") @MainActor
struct CrewStatisticsTests {
    private let movie = Movie(id: 42, title: "Wishlist movie")

    private func makeModel(_ transport: CrewStatsTransport) throws -> AppModel {
        let store = try LocalStore(inMemory: true)
        store.state.identityId = "viewer"
        try store.setGroup(WishlistTestTransport.group())
        try store.setWishlistMovies([movie])
        try store.context.save()
        let api = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: transport)
        let model = AppModel(store: store, isolated: true, apiClient: api)
        model.isAuthenticated = true
        try model.reload()
        return model
    }

    @Test func authorizedStatsWorkWithoutFeedPagesAndDoNotPublishPrivateWishlist() async throws {
        let transport = CrewStatsTransport()
        let model = try makeModel(transport)
        let stats = try #require(try await model.stats(for: movie))
        let group = try #require(model.group)
        let summary = CrewViewingSummary(stats: stats, identityId: "viewer", group: group)
        #expect(summary.viewers.map(\.identityId) == ["friend"])
        #expect(model.feed.isEmpty)
        #expect(model.wishlist == [movie])
        #expect(model.sharedWishlist?.outbox.isEmpty == true)
        #expect(model.pending.isEmpty)
        #expect(await transport.paths() == ["/api/v1/groups/circle/movies/42/stats"])
    }

    @Test(arguments: ["identity", "membership", "circle", "roster"], [200, 401, 403])
    func staleSuccessOrFailureCannotAffectNewScope(_ boundary: String, _ status: Int) async throws {
        let transport = CrewStatsTransport(status: status, held: true)
        let model = try makeModel(transport)
        let request = Task { try await model.stats(for: movie) }
        await transport.waitForHeldRequest()
        var group = try #require(model.group)
        switch boundary {
        case "identity": model.store.state.identityId = "another-viewer"
        case "membership": group.membershipId = "rejoined"
        case "circle": group.id = "another-circle"
        default: group.members.removeAll { $0.identityId == "friend" }
        }
        try model.store.setGroup(group)
        try model.reload()
        await transport.releaseRequest()
        let stats = try await request.value
        #expect(stats == nil)
        #expect(model.group == group)
        #expect(model.isAuthenticated)
        #expect(model.errorMessage == nil)
    }

    @Test func unavailableOfflineDoesNotBecomeAnEmptySeenList() async throws {
        let transport = CrewStatsTransport()
        let model = try makeModel(transport)
        model.isOnline = false
        let stats = try await model.stats(for: movie)
        #expect(stats == nil)
        #expect(await transport.paths().isEmpty)
    }

    @Test func refreshingAfterCrewViewingDeletionClearsTheBadgeWithoutRemovingWishlistMovie() async throws {
        let transport = CrewStatsTransport()
        let model = try makeModel(transport)
        let group = try #require(model.group)
        let first = try #require(try await model.stats(for: movie))
        #expect(CrewViewingSummary(stats: first, identityId: "viewer", group: group).label != nil)
        await transport.removeFriendViewing()
        let refreshed = try #require(try await model.stats(for: movie))
        #expect(CrewViewingSummary(stats: refreshed, identityId: "viewer", group: group).label == nil)
        #expect(model.wishlist == [movie])
    }

    @Test(arguments: [401, 403])
    func onlyRevocationDropsAccessWhenMembershipRefreshFails(_ status: Int) async throws {
        let model = try makeModel(CrewStatsTransport(status: status))
        do {
            _ = try await model.stats(for: movie)
            Issue.record("Expected an authorization failure")
        } catch { #expect(error is APIError) }
        #expect((model.group == nil) == (status == 401))
        #expect(model.isAuthenticated == (status != 401))
        #expect(model.errorMessage != nil)
        #expect(model.wishlist == [movie])
    }

    @Test func failedLookupIsInlineAndDoesNotRaiseDisconnectedPopup() async throws {
        let transport = CrewStatsTransport(status: 503)
        let model = try makeModel(transport)
        do {
            _ = try await model.stats(for: movie)
            Issue.record("Expected a failed crew lookup")
        } catch { #expect(error is APIError) }
        #expect(model.errorMessage == nil)
        #expect(model.isAuthenticated)
        #expect(model.wishlist == [movie])
    }
}

private actor CrewStatsTransport: HTTPTransport {
    private let status: Int
    private let held: Bool
    private var friendHasSeen = true
    private var requestedPaths: [String] = []
    private var gate: CheckedContinuation<Void, Never>?
    private var observer: CheckedContinuation<Void, Never>?

    init(status: Int = 200, held: Bool = false) { self.status = status; self.held = held }
    func paths() -> [String] { requestedPaths }
    func removeFriendViewing() { friendHasSeen = false }
    func waitForHeldRequest() async {
        if gate != nil { return }
        await withCheckedContinuation { observer = $0 }
    }
    func releaseRequest() { gate?.resume(); gate = nil }
    func data(for request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        let url = try #require(request.url)
        requestedPaths.append(url.path)
        if held {
            await withCheckedContinuation { continuation in
                gate = continuation
                observer?.resume(); observer = nil
            }
        }
        let seen = friendHasSeen ?
            #"[{"identityId":"viewer","displayName":"Me"},{"identityId":"friend","displayName":"Friend"}]"# :
            #"[{"identityId":"viewer","displayName":"Me"}]"#
        let json = status == 200 ?
            #"{"averageRating":null,"seen":\#(seen),"notSeen":[],"reviews":[]}"# :
            #"{"code":"lookup_failed","message":"Crew lookup failed."}"#
        return (Data(json.utf8), HTTPURLResponse(url: url, statusCode: status, httpVersion: nil, headerFields: nil)!)
    }
}

@Suite("Local-first persistence") @MainActor
struct PersistenceTests {
    @Test func credentialWrittenBeforeRecoveryCodesWereStoredCanRetainAReplacementCode() throws {
        let legacy = Data(#"{"identityId":"fixture","token":"fixture-token","requiresReset":false}"#.utf8)
        var credential = try JSONDecoder().decode(AppModel.Credential.self, from: legacy)
        #expect(credential.recoveryCode == nil)

        credential.recoveryCode = "fixture-replacement-code"
        let restored = try JSONDecoder().decode(AppModel.Credential.self, from: JSONEncoder().encode(credential))
        #expect(restored.identityId == "fixture")
        #expect(restored.recoveryCode == "fixture-replacement-code")
    }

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
        let scope = WishlistScope(identityId: "old", group: group)
        var shared = SharedWishlist(scope: scope)
        shared.apply(WishlistPage(items: [WishlistItem(movie: item.movie, members: [])]), replacing: true)
        shared.remember(WishlistState(movieId: item.movie.id, membershipId: group.membershipId, shared: true))
        shared.outbox.append(WishlistIntent(movieId: item.movie.id, shared: false))
        try store.saveSharedWishlist(shared)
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
        let cleared = try store.sharedWishlist(scope: scope)
        #expect(cleared.items.isEmpty && cleared.states.isEmpty && cleared.outbox.isEmpty)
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
        _ = try await model.search("Tideglass")
        _ = try await model.search("Quiet Orbit")
        _ = try await model.search("Tideglass")
        #expect(model.cachedRecentSearchMovies().map(\.title) == ["Tideglass", "The Quiet Orbit"])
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
        let withdrawn = try #require(model.liveEntries.first)
        #expect(withdrawn.membershipId == original.membershipId)
        #expect(model.directory.audience(of: withdrawn) == nil)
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
        var shared = SharedWishlist(scope: WishlistScope(identityId: "owner", group: group))
        shared.apply(WishlistPage(items: [WishlistItem(movie: item.movie, members: [group.members[1]])]),
                     replacing: true)
        try store.saveSharedWishlist(shared)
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
        #expect(model.sharedWishlist?.items.isEmpty == true)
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

@Suite("Circle wishlist privacy and persistence") @MainActor
struct SharedWishlistAppTests {
    private func makeModel(transport: WishlistTestTransport = WishlistTestTransport(),
                           wishlistURL: URL? = nil) throws -> AppModel {
        let store = try LocalStore(inMemory: true, wishlistURL: wishlistURL)
        store.state.identityId = "viewer"
        try store.setGroup(WishlistTestTransport.group())
        try store.context.save()
        let api = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: transport)
        let model = AppModel(store: store, isolated: true, apiClient: api)
        model.isAuthenticated = true
        try model.reload()
        return model
    }
    private let movie = Movie(id: 42, title: "Film")

    @Test func personalWishlistNeverPublishesAndWorksOffline() async throws {
        let transport = WishlistTestTransport()
        let model = try makeModel(transport: transport)
        model.isOnline = false
        model.toggleWishlist(movie)
        #expect(model.wishlist == [movie])
        #expect(model.sharedWishlist?.outbox.isEmpty == true)
        #expect(await transport.bodies().isEmpty)
        #expect(await transport.requests().isEmpty)
        model.toggleWishlist(movie)
        #expect(model.wishlist.isEmpty)
    }

    @Test func favoritingUnloggedMovieCachesMetadataForFavoritesList() throws {
        let model = try makeModel()
        let unlogged = Movie(id: 314, title: "Never logged")
        model.toggleFavorite(unlogged)
        #expect(model.favorites == [314])
        #expect(model.favoriteMovies == [unlogged])
        #expect(model.wishlist.isEmpty)
        try model.store.pruneMetadata(limit: 0)
        try model.reload()
        #expect(model.favoriteMovies == [unlogged])
        model.toggleFavorite(unlogged)
        #expect(model.favoriteMovies.isEmpty)
    }

    @Test func identityResetKeepsPrivateWishlistsIsolatedAndDiscardsSharing() throws {
        let model = try makeModel()
        model.toggleWishlist(movie)
        let scope = try #require(model.wishlistScope)
        var snapshot = SharedWishlist(scope: scope)
        snapshot.outbox.append(WishlistIntent(movieId: movie.id, shared: true))
        try model.store.saveSharedWishlist(snapshot)
        try model.store.clearPrivateData(preservingWishlist: true)
        model.store.state.identityId = "other-viewer"
        try model.store.setGroup(WishlistTestTransport.group())
        try model.reload()
        #expect(model.wishlist.isEmpty)
        #expect(model.sharedWishlist?.outbox.isEmpty == true)
        try model.store.setWishlistMovies([Movie(id: 7, title: "Other identity's movie")])
        try model.store.clearPrivateData(preservingWishlist: true)
        model.store.state.identityId = "viewer"
        try model.store.setGroup(WishlistTestTransport.group("rejoined"))
        try model.reload()
        #expect(model.wishlist == [movie])
        #expect(model.sharedWishlist?.items.isEmpty == true)
        #expect(model.sharedWishlist?.outbox.isEmpty == true)
    }

    @Test func shareConfirmationRejectsChangedCrewScope() async throws {
        let transport = WishlistTestTransport()
        let model = try makeModel(transport: transport)
        model.toggleWishlist(movie)
        let offered = try #require(model.wishlistScope)
        try model.store.setGroup(WishlistTestTransport.group("other-crew"))
        try model.reload()
        let current = try #require(model.wishlistScope)
        #expect(current != offered)
        await model.setWishlistShare(movie, shared: true, expectedScope: offered)
        #expect(await transport.bodies().isEmpty)
        #expect(model.sharedWishlist?.outbox.isEmpty ?? true)
        #expect(model.sharedWishlist?.state(for: movie.id) == nil)
        #expect(model.wishlist == [movie])
    }

    @Test func offlineAddThenRemoveSerializesAndKeepsPersonalWishlist() async throws {
        let transport = WishlistTestTransport()
        let model = try makeModel(transport: transport)
        model.isOnline = false
        model.toggleWishlist(movie)
        await model.setWishlistShare(movie, shared: true)
        await model.setWishlistShare(movie, shared: false)
        #expect(model.sharedWishlist?.outbox.count == 2)
        #expect(model.sharedWishlist?.outbox.allSatisfy { $0.write == nil } == true)
        #expect(model.sharedWishlist?.intent(for: 42)?.label == "Waiting to share")
        try model.reload()
        #expect(model.sharedWishlist?.outbox.count == 2)
        model.isOnline = true
        await model.syncWishlist()
        let bodies = await transport.bodies()
        #expect(bodies.count == 2)
        let writes = try bodies.map { try Wire.decoder().decode(WishlistWrite.self, from: $0) }
        #expect(writes.map(\.shared) == [true, false])
        #expect(writes[0].expectedVersion == nil)
        #expect(writes[1].expectedVersion == "v1")
        #expect(model.sharedWishlist?.outbox.isEmpty == true)
        #expect(model.sharedWishlist?.state(for: 42)?.shared == false)
        #expect(model.wishlist == [movie])
        #expect(try model.store.pending().isEmpty)
    }

    @Test func lostResponseRetriesExactDurableBodyWithoutFalseSuccess() async throws {
        let transport = WishlistTestTransport(loseResponse: true)
        let model = try makeModel(transport: transport)
        await model.setWishlistShare(movie, shared: true)
        let failed = try #require(model.sharedWishlist?.intent(for: 42))
        #expect(failed.status == .failed)
        #expect(failed.write != nil)
        try model.reload()
        #expect(model.sharedWishlist?.intent(for: 42)?.id == failed.id)
        let scope = try #require(model.wishlistScope)
        await model.retryWishlistShare(42, scope: scope, intentId: failed.id)
        let bodies = await transport.bodies()
        #expect(bodies.count == 2)
        #expect(bodies.first == bodies.last)
        #expect(model.sharedWishlist?.outbox.isEmpty == true)
        #expect(model.sharedWishlist?.state(for: 42)?.shared == true)
    }

    @Test func conflictRequiresExplicitRetryWithRefreshedVersion() async throws {
        let transport = WishlistTestTransport(conflict: true)
        let model = try makeModel(transport: transport)
        await model.setWishlistShare(movie, shared: true)
        let conflict = try #require(model.sharedWishlist?.intent(for: 42))
        #expect(conflict.status == .conflict)
        #expect(await transport.bodies().count == 1)
        await model.syncWishlist()
        #expect(await transport.bodies().count == 1)
        let scope = try #require(model.wishlistScope)
        await model.retryWishlistShare(42, scope: scope, intentId: conflict.id)
        let bodies = await transport.bodies()
        let writes = try bodies.map { try Wire.decoder().decode(WishlistWrite.self, from: $0) }
        #expect(writes.count == 2)
        #expect(writes[0].mutationId != writes[1].mutationId)
        #expect(writes[1].expectedVersion == "other-device")
        #expect(model.sharedWishlist?.outbox.isEmpty == true)
    }

    @Test func historicalReplayCannotFalselyConfirmCurrentSharing() async throws {
        let transport = WishlistTestTransport(superseded: true)
        let model = try makeModel(transport: transport)
        await model.setWishlistShare(movie, shared: true)
        #expect(model.sharedWishlist?.intent(for: 42)?.status == .conflict)
        #expect(model.sharedWishlist?.state(for: 42)?.shared == false)
        #expect(model.sharedWishlist?.outbox.count == 1)
    }

    @Test func unrelatedMovieConfirmationDoesNotDiscardHeldStateLookup() async throws {
        let transport = WishlistTestTransport(holdStateMovieId: 7)
        let model = try makeModel(transport: transport)
        let lookup = Task { await model.loadWishlistState(7) }
        await transport.waitForHeldRequest()
        await model.setWishlistShare(movie, shared: true)
        await transport.releaseRequest()
        await lookup.value
        #expect(model.sharedWishlist?.state(for: 42)?.shared == true)
        #expect(model.sharedWishlist?.state(for: 7)?.shared == true)
    }

    @Test func sameMovieConfirmationRejectsOlderHeldLookup() async throws {
        let transport = WishlistTestTransport(holdStateMovieId: 42)
        let model = try makeModel(transport: transport)
        let lookup = Task { await model.loadWishlistState(42) }
        await transport.waitForHeldRequest()
        await model.setWishlistShare(movie, shared: true)
        await transport.releaseRequest()
        await lookup.value
        #expect(model.sharedWishlist?.state(for: 42)?.shared == true)
    }

    @Test func confirmedRemovalPrunesCachedCallerEvenWhenPageRefreshFails() async throws {
        let transport = WishlistTestTransport()
        let model = try makeModel(transport: transport)
        await model.setWishlistShare(movie, shared: true)
        #expect(model.sharedWishlist?.items.first?.members.count == 2)
        await transport.failPages()
        await model.setWishlistShare(movie, shared: false)
        try model.reload()
        #expect(model.sharedWishlist?.outbox.isEmpty == true)
        #expect(model.sharedWishlist?.state(for: 42)?.shared == false)
        #expect(model.sharedWishlist?.items.first?.members.map(\.identityId) == ["friend"])
        #expect(model.wishlistError != nil)
    }

    @Test func atomicFileSurvivesStoreRecreationAndRejectsOtherScopes() throws {
        let directory = try FileManager.default.url(for: .applicationSupportDirectory,
            in: .userDomainMask, appropriateFor: nil, create: true)
        let url = directory.appendingPathComponent("wishlist-test-\(UUID().uuidString).json")
        defer { try? FileManager.default.removeItem(at: url) }
        let first = try makeModel(wishlistURL: url)
        let scope = try #require(first.wishlistScope)
        var snapshot = SharedWishlist(scope: scope)
        snapshot.apply(WishlistPage(items: [WishlistItem(movie: movie, members: [])], nextCursor: "page-two"),
                       replacing: true)
        snapshot.remember(WishlistState(movieId: 42, membershipId: scope.membershipId, shared: true, version: "known"))
        var intent = WishlistIntent(movieId: 42, shared: true)
        intent.prepare(state: WishlistState(movieId: 42, membershipId: scope.membershipId, shared: false))
        snapshot.outbox.append(intent)
        // Upgrade a legacy single snapshot without rewriting its prepared mutation.
        try Wire.encoder().encode(snapshot).write(to: url, options: .atomic)
        let secondScope = WishlistScope(identityId: "viewer", group: DemoCatalog.family)
        try first.store.saveSharedWishlist(SharedWishlist(scope: secondScope))
        let reopened = try makeModel(wishlistURL: url)
        #expect(try reopened.store.sharedWishlists().count == 2)
        #expect(try Wire.encoder().encode(reopened.sharedWishlist) == Wire.encoder().encode(snapshot))
        reopened.store.state.identityId = "other-viewer"
        try reopened.reload()
        #expect(reopened.sharedWishlist?.items.isEmpty == true)
        #expect(reopened.sharedWishlist?.states.isEmpty == true)
        #expect(reopened.sharedWishlist?.outbox.isEmpty == true)
        #expect(!FileManager.default.fileExists(atPath: url.path))
    }

    @Test func pagesAndCompleteAttributionSurviveReload() async throws {
        let transport = WishlistTestTransport(paged: true)
        let model = try makeModel(transport: transport)
        await model.syncWishlist()
        #expect(model.sharedWishlist?.items.map(\.id) == [42])
        #expect(model.sharedWishlist?.items.first?.members.map(\.displayName) == ["Me", "Friend"])
        try model.reload()
        #expect(model.sharedWishlist?.nextCursor == "page-two")
        await model.syncWishlist(loadMore: true)
        #expect(model.sharedWishlist?.items.map(\.id) == [7, 42])
        #expect(model.sharedWishlist?.items.last?.members.count == 2)
        #expect(model.sharedWishlist?.nextCursor == nil)
        #expect(await transport.queries().last?.contains("cursor=page-two") == true)
        #expect(await transport.queries().allSatisfy { $0.contains("membershipId=membership") })
    }

    @Test func withdrawalClearsPendingAndCacheButRetainsPrivateWishlist() async throws {
        let model = try makeModel()
        model.isOnline = false
        model.toggleWishlist(movie)
        await model.setWishlistShare(movie, shared: true)
        await model.withdrawShares()
        #expect(model.group?.membershipId == "new-membership")
        #expect(model.sharedWishlist?.outbox.isEmpty == true)
        #expect(model.sharedWishlist?.items.isEmpty == true)
        #expect(model.wishlist == [movie])
    }

    @Test(arguments: [false, true])
    func leavingOrDeletingCircleDropsOldSharingButKeepsPrivateWishlist(delete: Bool) async throws {
        let model = try makeModel()
        if !delete {
            var member = try #require(model.group)
            member.ownerId = "friend"
            try model.store.setGroup(member)
            try model.reload()
        }
        model.isOnline = false
        model.toggleWishlist(movie)
        await model.setWishlistShare(movie, shared: true)
        await model.leaveGroup(delete: delete)
        #expect(model.group == nil)
        #expect(model.sharedWishlist == nil)
        #expect(model.wishlist == [movie])
    }

    @Test(arguments: [false, true])
    func stalePageOrWriteCannotRestoreWithdrawnMembershipData(holdWrite: Bool) async throws {
        let transport = WishlistTestTransport(holdPage: !holdWrite, holdWrite: holdWrite)
        let model = try makeModel(transport: transport)
        model.toggleWishlist(movie)
        let request = Task {
            if holdWrite { await model.setWishlistShare(movie, shared: true) }
            else { await model.syncWishlist() }
        }
        await transport.waitForHeldRequest()
        await model.withdrawShares()
        await transport.releaseRequest()
        await request.value
        #expect(model.group?.membershipId == "new-membership")
        #expect(model.sharedWishlist?.items.isEmpty == true)
        #expect(model.sharedWishlist?.states.isEmpty == true)
        #expect(model.sharedWishlist?.outbox.isEmpty == true)
        #expect(model.wishlist == [movie])
    }

    @Test func stalePageCannotCrossIdentityBoundary() async throws {
        let transport = WishlistTestTransport(holdPage: true)
        let model = try makeModel(transport: transport)
        let request = Task { await model.syncWishlist() }
        await transport.waitForHeldRequest()
        model.store.state.identityId = "other-viewer"
        try model.reload()
        await transport.releaseRequest()
        await request.value
        #expect(model.sharedWishlist?.scope.identityId == "other-viewer")
        #expect(model.sharedWishlist?.items.isEmpty == true)
    }

    @Test func membershipErrorRefreshesMeAndInvalidatesOutbox() async throws {
        let transport = WishlistTestTransport(denied: true)
        let model = try makeModel(transport: transport)
        model.toggleWishlist(movie)
        await model.setWishlistShare(movie, shared: true)
        #expect(model.group == nil)
        #expect(model.sharedWishlist == nil)
        #expect(model.wishlist == [movie])
        #expect(await transport.requests().contains("/api/v1/me"))
    }
}

private actor WishlistTestTransport: HTTPTransport {
    private var writes: [Data] = []
    private var paths: [String] = []
    private var requestedQueries: [String] = []
    private var current = WishlistState(movieId: 42, membershipId: "membership", shared: false)
    private var results: [String: WishlistState] = [:]
    private var loseResponse: Bool
    private var conflict: Bool
    private let superseded: Bool
    private let denied: Bool
    private let paged: Bool
    private var holdPage: Bool
    private var holdWrite: Bool
    private var holdStateMovieId: Int?
    private var failPage = false
    private var withdrawn = false
    private var gate: CheckedContinuation<Void, Never>?
    private var observer: CheckedContinuation<Void, Never>?
    init(loseResponse: Bool = false, conflict: Bool = false, superseded: Bool = false,
         holdPage: Bool = false, holdWrite: Bool = false, denied: Bool = false, paged: Bool = false,
         holdStateMovieId: Int? = nil) {
        self.loseResponse = loseResponse; self.conflict = conflict; self.superseded = superseded
        self.holdPage = holdPage; self.holdWrite = holdWrite; self.denied = denied; self.paged = paged
        self.holdStateMovieId = holdStateMovieId
    }
    nonisolated static func group(_ membership: String = "membership") throws -> Group {
        try Wire.decoder().decode(Group.self, from: Data("""
        {"id":"circle","name":"Friends","ownerId":"viewer","membershipId":"\(membership)","members":[{"identityId":"viewer","displayName":"Me"},{"identityId":"friend","displayName":"Friend"}]}
        """.utf8))
    }
    func bodies() -> [Data] { writes }
    func requests() -> [String] { paths }
    func queries() -> [String] { requestedQueries }
    func failPages() { failPage = true }
    func waitForHeldRequest() async {
        if gate != nil { return }
        await withCheckedContinuation { observer = $0 }
    }
    func releaseRequest() { gate?.resume(); gate = nil }
    private func hold() async {
        await withCheckedContinuation { continuation in
            gate = continuation
            observer?.resume(); observer = nil
        }
    }
    func data(for request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        let url = try #require(request.url)
        paths.append(url.path)
        func response(_ data: Data, _ status: Int = 200) -> (Data, HTTPURLResponse) {
            (data, HTTPURLResponse(url: url, statusCode: status, httpVersion: nil, headerFields: nil)!)
        }
        if request.httpMethod == "DELETE" {
            withdrawn = true
            return response(Data(), 204)
        }
        if url.lastPathComponent == "me" {
            let groupJSON: String
            if denied { groupJSON = "null" }
            else {
                groupJSON = String(decoding: try Wire.encoder().encode(Self.group(withdrawn ? "new-membership" : "membership")),
                                   as: UTF8.self)
            }
            return response(Data("{\"identityId\":\"viewer\",\"group\":\(groupJSON)}".utf8))
        }
        if denied { return response(Data(#"{"code":"forbidden","message":"No active membership"}"#.utf8), 403) }
        if url.lastPathComponent == "wishlist" {
            if failPage { throw URLError(.notConnectedToInternet) }
            requestedQueries.append(url.query ?? "")
            if holdPage { holdPage = false; await hold() }
            let secondPage = url.query?.contains("cursor=page-two") == true
            let item = WishlistItem(movie: Movie(id: secondPage ? 7 : 42, title: "Film"),
                                    members: try Self.group().members)
            let page = WishlistPage(items: withdrawn ? [] : [item],
                                    nextCursor: paged && !secondPage ? "page-two" : nil)
            return response(try Wire.encoder().encode(page))
        }
        if request.httpMethod == "PUT" {
            let data = try #require(request.httpBody)
            writes.append(data)
            if holdWrite { holdWrite = false; await hold() }
            let write = try Wire.decoder().decode(WishlistWrite.self, from: data)
            if conflict {
                conflict = false; current.version = "other-device"
                return response(Data(#"{"code":"conflict","message":"Changed on another device"}"#.utf8), 409)
            }
            if let replay = results[write.mutationId] {
                return response(try Wire.encoder().encode(replay))
            }
            current.shared = write.shared; current.version = "v\(results.count + 1)"
            results[write.mutationId] = current
            let result = current
            if superseded { current.shared = false; current.version = "later-remove" }
            if loseResponse { loseResponse = false; throw URLError(.networkConnectionLost) }
            return response(try Wire.encoder().encode(result))
        }
        var state = current
        state.movieId = Int(url.lastPathComponent) ?? 42
        if state.movieId == 7 { state.shared = true }
        if holdStateMovieId == state.movieId {
            holdStateMovieId = nil
            await hold()
        }
        return response(try Wire.encoder().encode(state))
    }
}
