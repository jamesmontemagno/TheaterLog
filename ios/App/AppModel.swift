import Foundation
import Network
import Observation
import TheaterLogCore
import CryptoKit

@MainActor @Observable final class AppModel {
    static let revokedCredentialMessage = "Your credential was revoked. Your private log and unsynced visits remain on this device. Open Settings to export any unsynced work before recovering; recovery replaces the local log. Personal wishlists are kept separately for each identity."
    let store: LocalStore
    let api: APIClient
    private(set) var isDemo = false
    var entries: [Viewing] = []
    var movies: [Int: Movie] = [:]
    var wishlist: [Movie] = []
    private(set) var sharedWishlist: SharedWishlist?
    private(set) var isWishlistSyncing = false
    private(set) var wishlistError: String?
    @ObservationIgnored private var wishlistEpoch = UUID()
    private struct WishlistStateKey: Hashable {
        let scope: WishlistScope
        let movieId: Int
    }
    @ObservationIgnored private var wishlistStateEpochs: [WishlistStateKey: UUID] = [:]
    @ObservationIgnored private var wishlistRetryTask: Task<Void, Never>?
    var favorites: Set<Int> = []
    var feed: [FeedItem] = []
    private(set) var directory = CircleDirectory()
    var groups: [Group] { directory.groups }
    var group: Group? { directory.active }
    var ownedGroups: [Group] { groups.filter { $0.ownerId == identityId } }
    private(set) var circleEpoch = UUID()
    /// Changes only when the user (or a create/join) explicitly picks the active circle, never for roster refreshes.
    @ObservationIgnored private(set) var selectionRevision = 0
    private(set) var isFeedLoading = false
    /// True while "Load earlier visits" fetches the next Watched page.
    private(set) var isLoadingEarlierVisits = false
    /// True while a circle that was just selected refreshes its Watched feed and wishlist.
    private(set) var isRefreshingCircle = false
    /// Switching to a circle refreshes it unless its first Watched page loaded within this interval.
    static let circleRefreshInterval: TimeInterval = 5 * 60
    /// When each circle's first Watched page last loaded on this device, by identity, circle and membership.
    @ObservationIgnored private var feedRefreshedAt: [CircleRefreshKey: Date] = [:]
    @ObservationIgnored private var wrappedYears: [Int: Wrapped] = [:]
    @ObservationIgnored private var wrappedRequestEpoch = UUID()
    private(set) var feedError: String?
    private(set) var wishlistPendingCount = 0
    /// Bumps whenever any circle's wishlist snapshot is persisted so per-circle views refresh.
    private(set) var wishlistRevision = 0
    var pendingCount: Int { pending.count + wishlistPendingCount }
    @ObservationIgnored private var feedRequest = UUID()
    @ObservationIgnored private var feedVisit = UUID()
    @ObservationIgnored private var readingEarlierVisits = false
    @ObservationIgnored private var directoryRequest = UUID()
    @ObservationIgnored private var loadedIdentity: String?
    var pending: [Mutation] = []
    var isAuthenticated = false
    var isOnline = true
    var isSyncing = false
    /// Bumps once per successful sync so views can refresh server data without reacting to every sync start/stop.
    private(set) var completedSyncs = 0
    var isBusy = false
    var pushPreferences: [PushPreferences] = []
    var pendingPushMembership: String?
    var pendingCircleInvite: String?
    private(set) var isOpeningDiary = true
    private(set) var startupComplete = false
    var openCircleRequest = UUID()
    var editingVisit = false
    var pushError: String?
    var isPushBusy = false
    @ObservationIgnored var pushCredentialFingerprint: String?
    @ObservationIgnored var pushTokens = PushTokenState()
    @ObservationIgnored var lastPushRequest: PutPushDevice?
    @ObservationIgnored var lastPushRefresh: Date?
    @ObservationIgnored var pushSettingsLoaded = false
    var canUsePush: Bool { !isolated && !isDemo }
    var errorMessage: String?
    private(set) var syncError: String?
    struct RecoveryCode {
        let identityId: String
        let code: String
    }
    var recoveryCode: RecoveryCode?
    var feedCursor: String?
    var revision = 0
    var identityId: String? { store.state.identityId }
    var hasIdentity: Bool { identityId != nil }
    var liveEntries: [Viewing] { entries.filter { !$0.deleted } }
    /// One entry per log: copies shared with several circles collapse into one.
    var diaryEntries: [Viewing] { ShareSets.collapse(entries) }
    func copies(of viewing: Viewing) -> [Viewing] { ShareSets.copies(of: viewing, in: entries) }
    /// The live circles this log is shared with, in directory order.
    func circles(of viewing: Viewing) -> [Group] { ShareSets.circles(of: viewing, in: entries, directory: directory) }
    var conflicts: [Mutation] { pending.filter { $0.status != .queued } }
    var recentLocations: [String] {
        var seen = Set<String>()
        return liveEntries.compactMap(\.location).filter { location in
            let normalized = location.trimmingCharacters(in: .whitespacesAndNewlines)
            return !ViewingLocation.isHome(normalized) && seen.insert(normalized).inserted
        }.prefix(6).map { $0 }
    }

    @ObservationIgnored private let monitor = NWPathMonitor()
    @ObservationIgnored private var retryTask: Task<Void, Never>?
    @ObservationIgnored private var generation = UUID()
    @ObservationIgnored private var syncAgain = false
    @ObservationIgnored private var started = false
    @ObservationIgnored private var syncFailures = 0
    @ObservationIgnored private var lastPullGeneration: UUID?
    @ObservationIgnored private var movieRequests = Set<Int>()
    @ObservationIgnored private var detailsRequests: [DetailsRequestKey: Task<CachedMovieDetails, Error>] = [:]
    private struct DetailsRequestKey: Hashable {
        let identityId: String
        let generation: UUID
        let movieId: Int
    }
    @ObservationIgnored private var hydrationTask: Task<Void, Never>?
    @ObservationIgnored private let isolated: Bool
    @ObservationIgnored private let credentialReader: () throws -> String?
    @ObservationIgnored private let credentialWriter: (String) throws -> Void

    struct Credential: Codable {
        var identityId: String
        var token: String
        var requiresReset: Bool = false
        var recoveryCode: String?
    }

    init(store: LocalStore, isolated: Bool = false, apiClient: APIClient? = nil,
         credentialReader: @escaping () throws -> String? = { try KeychainVault.read("credential") },
         credentialWriter: @escaping (String) throws -> Void = { try KeychainVault.write($0, account: "credential") }) {
        self.store = store; self.isolated = isolated
        self.credentialReader = credentialReader
        self.credentialWriter = credentialWriter
        let configured = isolated ? nil : Bundle.main.object(forInfoDictionaryKey: "THEATERLOG_API_URL") as? String
        api = apiClient ?? APIClient(baseURL: URL(string: configured ?? "") ?? URL(string: "https://localhost.invalid/api/v1")!,
                                     transport: SentryTransport())
    }

    static func demo() throws -> AppModel {
        let store = try LocalStore(inMemory: true)
        try DemoStore.seed(store)
        let api = APIClient(baseURL: URL(string: "https://localhost.invalid/api/v1")!, transport: DemoTransport())
        let model = AppModel(store: store, isolated: true, apiClient: api)
        model.isDemo = true
        #if DEBUG
        let arguments = ProcessInfo.processInfo.arguments
        if arguments.contains("-ui-testing-wishlist-empty") { try DemoStore.seedWishlist(store, fixture: "empty") }
        if arguments.contains("-ui-testing-wishlist-pending") { try DemoStore.seedWishlist(store, fixture: "pending") }
        if arguments.contains("-ui-testing-wishlist-failed") { try DemoStore.seedWishlist(store, fixture: "failed") }
        if arguments.contains("-ui-testing-wishlist-offline") { model.isOnline = false }
        #endif
        return model
    }

    func resetDemo() {
        guard isDemo else { return }
        do {
            try DemoStore.seed(store)
            wrappedYears.removeAll()
            errorMessage = nil
            try reload()
        } catch { show(error) }
    }

    func start() async {
        guard !started else { return }
        started = true
        defer {
            isOpeningDiary = false
            startupComplete = true
        }
        do {
            if isDemo { isAuthenticated = true }
            if !isolated {
                _ = try KeychainVault.deviceID()
                if let credential = try readCredential() {
                    if credential.requiresReset || (store.state.identityId != nil && store.state.identityId != credential.identityId) {
                        try store.clearPrivateData(preservingWishlist: true)
                        ArtworkLoader.clear()
                    }
                    store.state.identityId = credential.identityId
                    try store.context.save()
                    var committed = credential
                    committed.requiresReset = false
                    try saveCredential(committed)
                    await api.setCredential(credential.token)
                    isAuthenticated = true
                }
            }
            try store.pruneMetadata()
            try store.context.save()
            try reload()
            isOpeningDiary = false
            if !isolated {
                do { try loadPushSettings() } catch { pushError = error.localizedDescription }
                if hasIdentity && !isAuthenticated {
                    errorMessage = Self.revokedCredentialMessage
                }
                monitor.pathUpdateHandler = { [weak self] path in
                    let connected = path.status == .satisfied
                    Task { @MainActor [weak self] in
                        self?.isOnline = connected
                        if connected { await self?.sync() }
                    }
                }
                monitor.start(queue: DispatchQueue(label: "app.theaterlog.connectivity"))
                await sync()
            }
        } catch { show(error) }
    }

    func reload() throws {
        entries = try store.entries().map { try $0.value() }
        movies = try Dictionary(uniqueKeysWithValues: store.movies().map { ($0.id, try $0.value()) })
        wishlist = try store.wishlistMovies()
        favorites = Set(try store.favoriteMovieIDs())
        let saved = try store.directory()
        let identityChanged = loadedIdentity != identityId
        if identityChanged || GroupAccessSignature(group) != GroupAccessSignature(saved.active) {
            loadedIdentity = identityId
            circleEpoch = UUID()
            wrappedYears.removeAll()
            feedRequest = UUID()
            endFeedBrowsing()
            isFeedLoading = false
            isLoadingEarlierVisits = false
            isRefreshingCircle = false
            feedError = nil
            wishlistEpoch = UUID()
            wishlistError = nil
        }
        if identityChanged { wishlistStateEpochs.removeAll() }
        else if let identityId {
            let unchanged = Set(saved.groups.filter { new in
                groups.contains { GroupAccessSignature($0) == GroupAccessSignature(new) }
            }.map { WishlistScope(identityId: identityId, group: $0) })
            wishlistStateEpochs = wishlistStateEpochs.filter { unchanged.contains($0.key.scope) }
        }
        directory = saved
        feedCursor = group.flatMap { directory.feedCursors[$0.membershipId] }
        let snapshots = try store.sharedWishlists()
        wishlistPendingCount = snapshots.reduce(0) { $0 + $1.outbox.count }
        sharedWishlist = wishlistScope.map { scope in
            snapshots.first { $0.scope == scope } ?? SharedWishlist(scope: scope)
        }
        feed = try store.feed().filter {
            guard let group else { return false }
            return $0.matches(group, identityId: identityId)
        }.map { try $0.value() }
        pending = try store.pending().map { try $0.value() }
        revision += 1
    }

    func authenticate(recovery: String? = nil) async {
        guard !isDemo else {
            errorMessage = "Identity and recovery are unavailable in demo mode."
            return
        }
        guard !isPushBusy else {
            errorMessage = "Wait for notification setup to finish before recovering or switching identity."
            return
        }
        guard !isBusy else { return }
        isBusy = true
        let epoch = UUID()
        generation = epoch
        syncError = nil
        wishlistEpoch = UUID()
        wishlistRetryTask?.cancel()
        hydrationTask?.cancel()
        retryTask?.cancel()
        defer { isBusy = false; Task { await sync() } }
        do {
            let result: IdentityResponse
            if let recovery {
                result = try await api.send("POST", "identity/recover", body: RecoveryBody(recoveryCode: recovery))
            } else {
                result = try await api.send("POST", "identity", body: CreateIdentityBody())
            }
            recoveryCode = RecoveryCode(identityId: result.identityId, code: result.recoveryCode)
            pendingPushMembership = nil
            var record = Credential(identityId: result.identityId, token: result.credential, requiresReset: true,
                                    recoveryCode: result.recoveryCode)
            try saveCredential(record)
            isAuthenticated = false
            await api.setCredential(nil)
            try store.clearPrivateData(preservingWishlist: true)
            ArtworkLoader.clear()
            store.state.identityId = result.identityId
            try store.context.save()
            record.requiresReset = false
            try saveCredential(record)
            await api.setCredential(result.credential)
            isAuthenticated = true
            feedCursor = nil
            try reload()
        } catch { show(error) }
    }

    func savedRecoveryCode() throws -> RecoveryCode? {
        guard !isolated, isAuthenticated, let identityId,
              let credential = try readCredential(), credential.identityId == identityId,
              !credential.requiresReset, let code = credential.recoveryCode?.nilIfEmpty else { return nil }
        return RecoveryCode(identityId: credential.identityId, code: code)
    }

    private func readCredential() throws -> Credential? {
        guard let saved = try credentialReader() else { return nil }
        return try JSONDecoder().decode(Credential.self, from: Data(saved.utf8))
    }

    private func saveCredential(_ credential: Credential) throws {
        let saved = String(decoding: try JSONEncoder().encode(credential), as: UTF8.self)
        try credentialWriter(saved)
        pushCredentialFingerprint = SHA256.hash(data: Data(credential.token.utf8)).map { String(format: "%02x", $0) }.joined()
    }

    @discardableResult
    func createGroup(name: String, displayName: String) async -> Bool {
        guard directory.canAdd else { return false }
        return await groupAction {
            let group: Group = try await self.api.send("POST", "groups",
                body: CreateGroupBody(name: name, displayName: displayName))
            try self.upsert(group, activate: true)
        }
    }
    @discardableResult
    func joinGroup(code: String, displayName: String) async -> Bool {
        guard directory.canAdd else { return false }
        return await groupAction {
            let group: Group = try await self.api.send("POST", "groups/join",
                body: JoinGroupBody(joinCode: code, displayName: displayName))
            try self.upsert(group, activate: true)
        }
    }

    @discardableResult
    func selectCircle(_ target: Group) -> Bool {
        guard !isBusy, groups.contains(where: { $0.key == target.key }) else { return false }
        if group?.key == target.key { return true }
        do {
            var updated = directory
            updated.select(target.key)
            try store.setDirectory(updated)
            try store.context.save()
            selectionRevision += 1
            try reload()
            if !isolated { Task { await refreshCircleIfStale() } }
            return true
        } catch {
            store.context.rollback()
            show(error)
            return false
        }
    }

    func refreshDirectory() async throws {
        let request = UUID(), epoch = generation
        directoryRequest = request
        let me: MeResponse
        do { me = try await api.get("me") }
        catch {
            guard directoryRequest == request, epoch == generation else { throw CancellationError() }
            throw error
        }
        guard directoryRequest == request, epoch == generation else { throw CancellationError() }
        guard me.identityId == identityId else {
            throw APIError(status: 401, code: "identity_changed", message: "Recover your identity to continue.")
        }
        let circles = me.memberships
        guard circles.count <= CircleDirectory.limit,
              Set(circles.map(\.id)).count == circles.count,
              Set(circles.map(\.membershipId)).count == circles.count else {
            throw APIError(status: 503, code: "invalid_directory", message: "Couldn’t refresh circles. Please retry.")
        }
        var updated = directory
        updated.reconcile(me)
        try applyDirectory(updated)
    }

    private func upsert(_ group: Group, activate: Bool = false) throws {
        var updated = directory
        updated.upsert(group, activate: activate)
        try applyDirectory(updated)
        if activate { selectionRevision += 1 }
    }

    private func applyDirectory(_ updated: CircleDirectory) throws {
        var updated = updated
        let invalidated = groups.filter { old in
            GroupAccessSignature(old) != GroupAccessSignature(updated.groups.first { $0.key == old.key })
        }
        for old in invalidated {
            try store.clearFeed(for: old)
            updated.feedCursors.removeValue(forKey: old.membershipId)
            let access = GroupAccessSignature(old)
            feedRefreshedAt = feedRefreshedAt.filter { $0.key.access != access }
        }
        if !invalidated.isEmpty {
            let snapshots = try store.sharedWishlists().compactMap { saved -> SharedWishlist? in
                guard let identityId, let live = updated.groups.first(where: {
                    WishlistScope(identityId: identityId, group: $0) == saved.scope
                }) else { return nil }
                var snapshot = saved
                if invalidated.contains(where: { $0.key == live.key }) {
                    snapshot.items = []; snapshot.nextCursor = nil; snapshot.fetchedAt = nil
                }
                return snapshot
            }
            try store.saveSharedWishlists(snapshots)
        }
        // Prepared requests may already have reached the server. Never silently rewrite their payload.
        for row in try store.pending() {
            var mutation = try row.value()
            if !mutation.hasLiveDestination(in: updated.groups) {
                mutation.status = .blocked
                mutation.error = "This share belongs to a previous membership. Keep it private using Resolve; it will not be shared with a new circle."
                try row.set(mutation)
            }
        }
        try store.setDirectory(updated)
        try store.context.save()
        try reload()
    }

    private func managed(_ target: Group?, owner: Bool = false) -> Group? {
        guard let target = target ?? group, groups.contains(target), !owner || target.ownerId == identityId else {
            errorMessage = "This circle has changed. Review its details and try again."
            return nil
        }
        return target
    }

    func renameGroup(to name: String, in target: Group? = nil) async {
        guard let group = managed(target, owner: true) else { return }
        await groupAction {
            let updated: Group = try await self.api.send("PUT", "groups/\(group.id)/name", body: GroupNameBody(name: name))
            try self.upsert(updated)
        }
    }
    func rotateInvite(enabled: Bool, in target: Group? = nil) async {
        guard let group = managed(target, owner: true) else { return }
        await groupAction {
            let updated: Group = try await self.api.send("PUT", "groups/\(group.id)/invite", body: InviteBody(enabled: enabled))
            try self.upsert(updated)
        }
    }
    func transfer(to identity: String, in target: Group? = nil) async {
        guard let group = managed(target, owner: true), identity != identityId,
              group.members.contains(where: { $0.id == identity }) else { return }
        await groupAction {
            let updated: Group = try await self.api.send("PUT", "groups/\(group.id)/owner", body: OwnerBody(identityId: identity))
            try self.upsert(updated)
        }
    }
    func removeMember(_ member: Member, from target: Group? = nil) async {
        guard let group = managed(target, owner: true), group.members.contains(member), member.id != identityId else { return }
        await groupAction {
            try await self.api.delete("groups/\(group.id)/members/\(member.identityId)")
            var localGroup = group
            localGroup.members.removeAll { $0.identityId == member.identityId }
            try self.upsert(localGroup)
            let updated: Group = try await self.api.get("groups/\(group.id)")
            try self.upsert(updated)
        }
    }
    func leaveGroup(delete: Bool = false, target: Group? = nil) async {
        guard let group = managed(target, owner: delete), delete == (group.ownerId == identityId) else { return }
        await groupAction {
            try await self.api.delete(delete ? "groups/\(group.id)" : "groups/\(group.id)/membership")
            var updated = self.directory
            updated.retire(group.key)
            try self.applyDirectory(updated)
        }
    }
    func withdrawShares(in target: Group? = nil) async {
        guard let group = managed(target) else { return }
        await groupAction {
            try await self.api.delete("groups/\(group.id)/shares")
            var updated = self.directory
            updated.retire(group.key, rotating: true)
            try self.applyDirectory(updated)
            try await self.refreshDirectory()
        }
    }
    func deleteIdentity() async {
        guard ownedGroups.isEmpty || isDemo else {
            errorMessage = "Transfer ownership or delete these circles first: \(ownedGroups.map(directory.name).joined(separator: ", "))."
            return
        }
        await groupAction {
            try await self.api.delete("me")
            self.generation = UUID()
            self.wishlistEpoch = UUID()
            self.wishlistRetryTask?.cancel()
            self.hydrationTask?.cancel()
            self.retryTask?.cancel()
            try KeychainVault.remove("credential")
            await self.api.setCredential(nil)
            try self.store.clearPrivateData()
            ArtworkLoader.clear()
            self.recoveryCode = nil
            self.isAuthenticated = false
            try KeychainVault.remove("circlePushPreferences")
            self.pushPreferences = []
            self.pendingPushMembership = nil
            self.lastPushRequest = nil
            self.pushCredentialFingerprint = nil
            self.syncError = nil
            try self.reload()
        }
    }
    @discardableResult
    private func groupAction(_ action: @MainActor () async throws -> Void) async -> Bool {
        guard !isDemo else {
            errorMessage = "Group and identity changes are unavailable in demo mode."
            return false
        }
        guard !isBusy, !isSyncing, !isPushBusy, isAuthenticated else {
            errorMessage = "Wait for sync or notification setup to finish, or recover your identity before changing group settings."
            return false
        }
        isBusy = true
        generation = UUID()
        hydrationTask?.cancel()
        defer { isBusy = false; Task { await sync() } }
        do { try await action(); return true } catch {
            store.context.rollback()
            await handle(error)
            return false
        }
    }

    func save(_ viewing: Viewing, movie: Movie) throws {
        guard !isBusy else { throw APIError(status: 0, code: "busy", message: "Please wait for the account change to finish.") }
        if viewing.groupId != nil {
            let original = try store.entry(viewing.id)?.value()
            // A shared visit stays in its live circle; private or retired-membership visits may join the active one.
            let destination = original.flatMap(directory.audience) ?? group
            guard let destination, viewing.groupId == destination.id, viewing.membershipId == destination.membershipId else {
                throw APIError(status: 409, code: "audience_changed", message: "The sharing audience changed. Review this visit before saving.")
            }
        }
        guard !(try store.entry(viewing.id)?.remote()?.deleted ?? false) else {
            throw APIError(status: 409, code: "deleted", message: "This visit was deleted. Log a new visit instead.")
        }
        if isDemo {
            try DemoStore.save(viewing, movie: movie, in: store)
        } else {
            try store.saveDraft(viewing, movie: movie)
        }
        try store.removeWishlistMovie(movie.id)
        try reload()
        Task { await sync() }
    }

    struct ViewingEdit: Identifiable {
        let original: Viewing
        let copies: [Viewing]
        let identityId: String?
        fileprivate let remoteVersions: [String: String]
        var id: String { original.id }
    }

    func beginViewingEdit(_ original: Viewing) throws -> ViewingEdit {
        // Keep the displayed primary, even if a sync changed it after the row was rendered.
        let copies = copies(of: original).filter { $0.id != original.id } + [original]
        var remoteVersions: [String: String] = [:]
        for copy in copies {
            remoteVersions[copy.id] = try store.entry(copy.id)?.remote()?.version
        }
        return ViewingEdit(original: original, copies: copies, identityId: identityId, remoteVersions: remoteVersions)
    }

    /// Saves a log to exactly the `circles` shown in the editor (empty keeps it private), one linked copy per circle.
    /// Copies for deselected circles are deleted; content edits apply to every copy.
    @discardableResult
    func save(_ viewing: Viewing, movie: Movie, circles: [Group], editing: ViewingEdit? = nil) throws -> String {
        guard !isBusy else { throw APIError(status: 0, code: "busy", message: "Please wait for the account change to finish.") }
        for circle in circles {
            guard let current = groups.first(where: { $0.id == circle.id }),
                  GroupAccessSignature(current) == GroupAccessSignature(circle) else {
                throw APIError(status: 409, code: "audience_changed", message: "Your circles changed. Review who can see this visit before saving.")
            }
        }
        let copies = editing?.copies ?? []
        let staleEdit = APIError(status: 409, code: "visit_changed", message: "This visit changed while you were editing. Close and reopen it before saving.")
        if let editing {
            guard editing.id == viewing.id, editing.identityId == identityId else { throw staleEdit }
            for copy in copies {
                guard let row = try store.entry(copy.id) else { throw staleEdit }
                let current = try row.value()
                let remote = try row.remote()
                if current.deleted || remote?.deleted == true {
                    throw APIError(status: 409, code: "deleted", message: "This visit was deleted. Close and reopen it, or log a new visit.")
                }
                guard current == copy, remote?.version == editing.remoteVersions[copy.id] else { throw staleEdit }
            }
            let currentCopies = try store.entries().map { try $0.value() }
            guard Set(ShareSets.copies(of: editing.original, in: currentCopies).map(\.id)) == Set(copies.map(\.id)) else {
                throw staleEdit
            }
        } else if try store.entry(viewing.id) != nil {
            throw staleEdit
        }
        let plan = ShareSets.plan(primaryId: viewing.id, copies: copies, targets: circles.map(\.key))
        for save in plan.saves where !copies.contains(where: { $0.id == save.id }) {
            guard try store.entry(save.id) == nil else { throw staleEdit }
        }
        let shareSetId = copies.lazy.compactMap(\.shareSetId).first ?? (plan.saves.count > 1 ? UUID().uuidString.lowercased() : nil)
        var drafts: [(viewing: Viewing, deleting: Bool)] = plan.saves.map { save in
            var value = viewing
            value.id = save.id
            value.version = copies.first { $0.id == save.id }?.version ?? (save.id == viewing.id ? viewing.version : "")
            value.groupId = save.circle?.groupId
            value.membershipId = save.circle?.membershipId
            value.shareSetId = shareSetId
            value.deleted = false
            return (value, false)
        }
        for id in plan.deletes {
            guard var tombstone = copies.first(where: { $0.id == id }) else { continue }
            tombstone.deleted = true
            drafts.append((tombstone, true))
        }
        if isDemo {
            for draft in drafts { try DemoStore.save(draft.viewing, movie: movie, in: store) }
        } else {
            try store.saveDrafts(drafts, movie: movie)
        }
        try store.removeWishlistMovie(movie.id)
        try reload()
        Task { await sync() }
        return plan.primaryId
    }

    /// Deletes a visit and every linked copy shared with other circles.
    func deleteViewing(_ viewing: Viewing) {
        do {
            guard !isBusy else { return }
            let movie = movies[viewing.movieId] ?? Movie(id: viewing.movieId, title: "Movie")
            let tombstones = copies(of: viewing).map { copy in
                var tombstone = copy
                tombstone.deleted = true
                return (viewing: tombstone, deleting: true)
            }
            if isDemo {
                for tombstone in tombstones { try DemoStore.save(tombstone.viewing, movie: movie, in: store) }
            } else {
                try store.saveDrafts(tombstones, movie: movie)
            }
            try reload()
            Task { await sync() }
        } catch { show(error) }
    }

    func sync(refreshWatched: Bool = false) async {
        guard !isolated, isAuthenticated, isOnline, !isBusy else { return }
        guard !isSyncing else { syncAgain = true; return }
        isSyncing = true
        syncAgain = false
        retryTask?.cancel()
        let epoch = generation
        defer {
            isSyncing = false
            if epoch == generation { scheduleRetry() }
        }
        do {
            try await refreshDirectory()
            guard epoch == generation else { return }
            await syncWishlist()
            guard epoch == generation else { return }
            var unknownAudience = try await pull(epoch: epoch)
            guard epoch == generation else { return }
            try await drain(epoch: epoch)
            guard epoch == generation else { return }
            if try await pull(epoch: epoch) { unknownAudience = true }
            guard epoch == generation else { return }
            // A membership added on another device after /me can already have shared visits.
            if unknownAudience {
                try await refreshDirectory()
                guard epoch == generation else { return }
            }
            startMetadataHydration(epoch: epoch)
            if refreshWatched || (!readingEarlierVisits && !isFeedLoading) {
                try await refreshFeed()
            }
            guard epoch == generation else { return }
            try reload()
            syncFailures = 0
            syncError = nil
            completedSyncs += 1
            await refreshPushRegistration()
        } catch {
            guard epoch == generation else { return }
            syncFailures += 1
            store.context.rollback()
            await handle(error, backgroundSync: true)
        }
    }

    @discardableResult
    private func pull(epoch: UUID) async throws -> Bool {
        var more = true
        var unknownAudience = false
        while more {
            var query = [URLQueryItem(name: "limit", value: "100")]
            if let cursor = store.state.cursor { query.append(URLQueryItem(name: "cursor", value: cursor)) }
            let page: SyncPage = try await api.get("sync", query: query)
            guard epoch == generation else { return false }
            for remote in page.items {
                // Keep the server's audience; presentation checks it against the live directory.
                if remote.groupId != nil && directory.audience(of: remote) == nil { unknownAudience = true }
                let row = try store.entry(remote.id)
                let writes = try store.pending().filter { $0.entryId == remote.id }
                if let row {
                    let local = try row.value()
                    row.server = try Wire.encoder().encode(remote)
                    if remote.deleted && !writes.isEmpty {
                        for pendingRow in writes {
                            var mutation = try pendingRow.value()
                            mutation.conflict("Deleted on another device. A deleted visit cannot be restored; keep your changes as a new private visit or discard them.")
                            try pendingRow.set(mutation)
                        }
                        var tombstone = local
                        tombstone.deleted = true
                        try row.set(tombstone)
                    } else if MergePolicy.shouldApply(remote: remote, local: local, hasPending: !writes.isEmpty) {
                        try row.set(remote)
                    }
                } else {
                    let added = try LocalEntry(viewing: remote)
                    added.server = try Wire.encoder().encode(remote)
                    store.context.insert(added)
                }
            }
            store.state.cursor = page.nextCursor
            try store.pruneMetadata()
            try store.context.save()
            more = page.hasMore
        }
        lastPullGeneration = epoch
        try reload()
        return unknownAudience
    }

    private func drain(epoch: UUID) async throws {
        var blockedEntries = Set<String>()
        for pendingRow in try store.pending() {
            guard epoch == generation else { return }
            var mutation = try pendingRow.value()
            if blockedEntries.contains(mutation.entryId) { continue }
            guard mutation.status == .queued, mutation.nextAttempt <= .now else {
                blockedEntries.insert(mutation.entryId); continue
            }
            guard mutation.hasLiveDestination(in: groups) else {
                mutation.status = .blocked
                mutation.error = "Your group membership changed. Resolve this visit as private."
                try pendingRow.set(mutation); try store.context.save()
                blockedEntries.insert(mutation.entryId); continue
            }
            guard let entry = try store.entry(mutation.entryId) else { continue }
            let remote = try entry.remote()
            // A queued create/update before a queued delete must still reach the server first.
            mutation.prepare(serverVersion: remote?.version)
            try pendingRow.set(mutation)
            try store.context.save()
            lastPullGeneration = nil
            do {
                let result: Viewing
                if mutation.isDelete {
                    result = try await api.send("DELETE", "viewings/\(mutation.entryId)", body: mutation.deleteBody)
                } else {
                    result = try await api.send("PUT", "viewings/\(mutation.entryId)", body: mutation.write)
                }
                guard epoch == generation, mutation.hasLiveDestination(in: groups) else { return }
                entry.server = try Wire.encoder().encode(result)
                let remaining = try store.pending().filter { $0.entryId == mutation.entryId && $0.id != mutation.id }
                if remaining.isEmpty { try entry.set(result) }
                for successor in remaining {
                    var next = try successor.value()
                    if !next.prepared {
                        next.write.expectedVersion = result.version
                        try successor.set(next)
                    }
                }
                store.context.delete(pendingRow)
                try store.pruneMetadata()
                try store.context.save()
            } catch let error as APIError where error.status == 409 {
                guard epoch == generation else { return }
                mutation.conflict(error.message)
                try pendingRow.set(mutation); try store.context.save()
                blockedEntries.insert(mutation.entryId)
            } catch let error as APIError where error.status == 400 || error.status == 404 || error.status == 422 {
                guard epoch == generation else { return }
                mutation.status = .blocked; mutation.error = error.message
                try pendingRow.set(mutation); try store.context.save()
                blockedEntries.insert(mutation.entryId)
            } catch {
                guard epoch == generation else { return }
                mutation.retry()
                try pendingRow.set(mutation); try store.context.save()
                throw error
            }
        }
        try reload()
    }

    private func scheduleRetry() {
        guard isAuthenticated, isOnline, !isBusy else { return }
        var seen = Set<String>()
        let queued = pending.filter { seen.insert($0.entryId).inserted }.filter { $0.status == .queued }
        guard syncAgain || !queued.isEmpty || syncFailures > 0 else { return }
        let backoff = syncFailures > 0 ? Mutation.retryDelay(attempt: syncFailures) : 2
        let delay = syncAgain ? 0.3 : max(backoff, queued.map { $0.nextAttempt.timeIntervalSinceNow }.min() ?? 30)
        retryTask = Task { [weak self] in
            do {
                try await Task.sleep(for: .seconds(delay))
                await self?.sync()
            } catch {}
        }
    }

    func resolve(_ mutation: Mutation, keepLocal: Bool) async {
        guard !isSyncing, !isBusy else {
            errorMessage = "Wait for sync to finish before resolving a conflict."
            return
        }
        do {
            guard let row = try store.entry(mutation.entryId) else { return }
            let local = try row.value()
            let remote = try row.remote()
            let confirmedAbsent = isOnline && isAuthenticated && lastPullGeneration == generation
            if keepLocal && remote == nil && !mutation.canResolveWithoutRemote(confirmedAbsent: confirmedAbsent) {
                errorMessage = "Reconnect and sync first to check whether this request reached the server."
                return
            }
            for pendingRow in try store.pending() where pendingRow.entryId == mutation.entryId {
                store.context.delete(pendingRow)
            }
            if keepLocal {
                var draft = local
                draft.groupId = nil; draft.membershipId = nil; draft.shareSetId = nil
                if remote?.deleted == true {
                    draft.id = UUID().uuidString.lowercased()
                    draft.version = ""; draft.deleted = false
                    store.context.insert(try LocalEntry(viewing: draft))
                    if let remote { try row.set(remote) }
                } else {
                    draft.version = remote?.version ?? ""
                    try row.set(draft)
                }
                store.context.insert(try PendingWrite(mutation: Mutation(viewing: draft, isDelete: draft.deleted)))
            } else if let remote {
                try row.set(remote)
            } else {
                store.context.delete(row)
            }
            try store.pruneMetadata()
            try store.context.save()
            try reload()
            await sync()
        } catch { store.context.rollback(); show(error) }
    }

    func endFeedBrowsing() {
        feedVisit = UUID()
        readingEarlierVisits = false
    }

    func refreshFeed(cursor: String? = nil) async throws {
        guard let group, let identityId, !isDemo, isOnline, !isBusy, isAuthenticated else { return }
        let request = UUID(), epoch = generation, visit = feedVisit
        feedRequest = request
        isFeedLoading = true
        feedError = nil
        defer { if feedRequest == request { isFeedLoading = false } }
        do {
            var query = [URLQueryItem(name: "limit", value: "15")]
            if let cursor { query.append(URLQueryItem(name: "cursor", value: cursor)) }
            let page: FeedPage = try await api.get("groups/\(group.id)/feed", query: query)
            guard epoch == generation, request == feedRequest else { return }
            if cursor == nil { try store.clearFeed(for: group) }
            let existing = Set(cursor == nil ? [] : feed.map(\.id))
            for item in page.items where !existing.contains(item.id) {
                store.context.insert(try CachedFeed(item: item, group: group, identityId: identityId))
                try store.cache(item.movie)
            }
            var updated = directory
            updated.feedCursors[group.membershipId] = page.nextCursor
            try store.setDirectory(updated)
            try store.context.save(); try reload()
            if cursor == nil { feedRefreshedAt[refreshKey(identityId, group)] = .now }
            readingEarlierVisits = cursor != nil && visit == feedVisit
        } catch {
            guard epoch == generation, request == feedRequest else { return }
            store.context.rollback()
            feedError = error.localizedDescription
            throw error
        }
    }

    func loadMoreFeed() async {
        guard let cursor = feedCursor, !isFeedLoading else { return }
        let epoch = circleEpoch
        isLoadingEarlierVisits = true
        defer { if circleEpoch == epoch { isLoadingEarlierVisits = false } }
        do { try await refreshFeed(cursor: cursor) }
        catch { await handle(error) }
    }

    /// Keyed like the saved feed: a roster or name change clears that cache, so it also forgets the refresh.
    struct CircleRefreshKey: Hashable {
        let identityId: String
        let access: GroupAccessSignature
    }

    private func refreshKey(_ identityId: String, _ group: Group) -> CircleRefreshKey {
        CircleRefreshKey(identityId: identityId, access: GroupAccessSignature(group))
    }

    /// True unless this circle's first Watched page loaded on this device within `circleRefreshInterval`.
    func needsCircleRefresh(_ group: Group, now: Date = .now) -> Bool {
        guard let identityId, let refreshed = feedRefreshedAt[refreshKey(identityId, group)] else { return true }
        return now.timeIntervalSince(refreshed) >= Self.circleRefreshInterval
    }

    /// Refreshes the active circle's Watched feed, then its wishlist, unless they loaded recently. Called right after
    /// switching circles so a circle you haven't looked at for a while doesn't show stale visits until the next sync.
    func refreshCircleIfStale() async {
        guard let group, !isDemo, isOnline, isAuthenticated, !isBusy, needsCircleRefresh(group) else { return }
        let epoch = circleEpoch
        isRefreshingCircle = true
        defer { if circleEpoch == epoch { isRefreshingCircle = false } }
        do { try await refreshFeed() }
        catch {
            // Watched shows transient failures inline with Retry; revoked access still needs handling.
            if !SyncFailurePolicy.isTransient(error) { await handle(error) }
        }
        guard circleEpoch == epoch else { return }
        await syncWishlist()
    }

    func retryFeed() async {
        do { try await refreshFeed() }
        catch { await handle(error) }
    }

    func search(_ query: String, page: Int = 1) async throws -> SearchPage {
        if isDemo {
            let result = DemoCatalog.search(query, page: page)
            if !query.trimmed.isEmpty { store.rememberSearch(result.items) }
            return result
        }
        let epoch = generation
        let result: SearchPage = try await api.get("movies/search", query: [
            URLQueryItem(name: "q", value: query), URLQueryItem(name: "page", value: String(page))
        ])
        try Task.checkCancellation()
        guard epoch == generation else { throw CancellationError() }
        for movie in result.items { try store.cache(movie) }
        try store.context.save(); try reload()
        if !query.trimmed.isEmpty { store.rememberSearch(result.items) }
        return result
    }
    func upcoming(page: Int = 1) async throws -> SearchPage {
        if isDemo { return DemoCatalog.search("", page: page) }
        let epoch = generation
        let result: SearchPage = try await api.get("movies/upcoming", query: [
            URLQueryItem(name: "page", value: String(page))
        ])
        try Task.checkCancellation()
        guard epoch == generation else { throw CancellationError() }
        for movie in result.items { try store.cache(movie) }
        try store.context.save(); try reload()
        return result
    }
    func cachedSearch(_ query: String) -> [Movie] {
        movies.values.filter { query.isEmpty || $0.title.localizedCaseInsensitiveContains(query) }
            .sorted { $0.title < $1.title }
    }
    func cachedRecentSearchMovies() -> [Movie] {
        store.recentSearchIDs().compactMap { movies[$0] }
    }
    func toggleWishlist(_ movie: Movie) {
        guard identityId != nil else {
            errorMessage = "Create or recover your identity before saving movies to your wishlist."
            return
        }
        guard !isBusy else {
            errorMessage = "Please wait for the account change to finish before updating your wishlist."
            return
        }
        var updated = wishlist
        if let index = updated.firstIndex(where: { $0.id == movie.id }) {
            updated.remove(at: index)
        } else {
            updated.insert(movie, at: 0)
        }
        do {
            try store.setWishlistMovies(updated)
            try reload()
        } catch { show(error) }
    }
    func toggleFavorite(_ movie: Movie) {
        guard identityId != nil else {
            errorMessage = "Create or recover your identity before adding Favorites."
            return
        }
        guard !isBusy else {
            errorMessage = "Please wait for the account change to finish before updating Favorites."
            return
        }
        var updated = favorites
        let adding = updated.insert(movie.id).inserted
        if !adding { updated.remove(movie.id) }
        do {
            try store.setFavoriteMovieIDs(Array(updated))
            // Favorites list rows need metadata even when the movie was never logged or searched.
            if adding && movies[movie.id] == nil { try store.cache(movie) }
            try store.context.save()
            try reload()
        } catch { show(error) }
    }
    var favoriteMovies: [Movie] { FavoriteMovies.movies(ids: favorites, cache: movies) }
    func cachedDetails(_ id: Int) throws -> CachedMovieDetails? {
        try store.cachedMovieDetails(id)
    }

    // Only the explicit More details expansion/retry calls this method.
    func extendedDetails(_ id: Int) async throws -> CachedMovieDetails {
        guard id > 0, let requester = identityId else {
            throw APIError(status: 401, code: "identity_required", message: "Recover your identity to load movie details.")
        }
        if let cached = try store.cachedMovieDetails(id), cached.isFresh() { return cached }
        if isDemo {
            let sample = MovieDetails(movieId: id, tagline: "A story worth sharing.",
                originalTitle: movies[id]?.title, originalLanguage: "en", usCertification: "PG-13",
                directors: ["Sample director"], cast: [MovieCast(name: "Sample actor", character: "Lead character")])
            try store.cacheMovieDetails(sample, movieId: id)
            return CachedMovieDetails(details: sample)
        }
        guard isAuthenticated else {
            throw APIError(status: 401, code: "identity_required",
                message: "Recover your identity to load movie details. Saved details remain available.")
        }
        let key = DetailsRequestKey(identityId: requester, generation: generation, movieId: id)
        if let request = detailsRequests[key] { return try await request.value }
        let request = Task<CachedMovieDetails, Error> {
            defer { detailsRequests.removeValue(forKey: key) }
            do {
                let result: MovieDetails?
                do {
                    let loaded: MovieDetails = try await api.get("movies/\(id)/details")
                    result = loaded
                }
                catch let error as APIError where error.status == 404 { result = nil }
                guard generation == key.generation, identityId == requester else { throw CancellationError() }
                try store.cacheMovieDetails(result, movieId: id)
                guard let cached = try store.cachedMovieDetails(id) else {
                    throw APIError(status: 503, code: "details_not_saved", message: "Movie details could not be saved.")
                }
                return cached
            } catch {
                guard generation == key.generation, identityId == requester else { throw CancellationError() }
                if let failure = error as? APIError, failure.status == 401 { await handle(failure) }
                throw error
            }
        }
        detailsRequests[key] = request
        return try await request.value
    }

    func movie(_ id: Int) async -> Movie? {
        if isDemo { return movies[id] }
        do {
            try Task.checkCancellation()
            if let cached = try store.movies().first(where: { $0.id == id }), cached.expiresAt > .now {
                let value = try cached.value()
                if value.hasMovieDetails { return value }
            }
            guard !movieRequests.contains(id) else { return movies[id] }
            movieRequests.insert(id)
            defer { movieRequests.remove(id) }
            let epoch = generation
            let movie: Movie = try await api.get("movies/\(id)")
            try Task.checkCancellation()
            guard epoch == generation else { return nil }
            try store.cache(movie); try store.context.save(); try reload()
            return movie
        } catch { await handle(error); return movies[id] }
    }

    private func startMetadataHydration(epoch: UUID) {
        hydrationTask?.cancel()
        hydrationTask = Task { [weak self] in
            guard let self else { return }
            do {
                let fresh = Set(try store.movies().filter { $0.expiresAt > .now }.map(\.id))
                let needed = MetadataHydration.neededMovieIDs(entries: entries, freshMovieIDs: fresh)
                let api = self.api
                for offset in stride(from: 0, to: needed.count, by: MetadataHydration.concurrencyLimit) {
                    try Task.checkCancellation()
                    guard epoch == generation, isOnline, isAuthenticated else { return }
                    let batch = Array(needed[offset..<min(offset + MetadataHydration.concurrencyLimit, needed.count)])
                    let results = try await withThrowingTaskGroup(of: Movie?.self) { tasks in
                        for id in batch {
                            tasks.addTask {
                                try Task.checkCancellation()
                                do { return try await api.get("movies/\(id)") as Movie }
                                catch let error as APIError where error.status == 404 { return nil }
                            }
                        }
                        var movies: [Movie] = []
                        for try await movie in tasks {
                            if let movie { movies.append(movie) }
                        }
                        return movies
                    }
                    try Task.checkCancellation()
                    guard epoch == generation else { return }
                    for movie in results { try store.cache(movie) }
                    try store.context.save()
                    try reload()
                }
            } catch {
                guard epoch == generation, !Task.isCancelled else { return }
                store.context.rollback()
                await handle(error, backgroundSync: true)
            }
        }
    }
    func stats(for movie: Movie) async throws -> MovieStats? {
        guard let group, let requester = identityId, isAuthenticated else { return nil }
        if isDemo { return DemoCatalog.stats(movieId: movie.id, feed: feed, group: group) }
        guard isOnline else { return nil }
        let signature = circleEpoch
        let epoch = generation
        do {
            let stats: MovieStats = try await api.get("groups/\(group.id)/movies/\(movie.id)/stats")
            try Task.checkCancellation()
            guard epoch == generation, identityId == requester,
                  circleEpoch == signature else { return nil }
            return stats
        } catch {
            guard epoch == generation, identityId == requester,
                  circleEpoch == signature else { return nil }
            if let error = error as? APIError, error.status == 401 || error.status == 403 {
                await handle(error)
            }
            throw error
        }
    }

    /// One page of Circle Matches, or nil without a circle. Stale responses (identity or circle access changed) throw
    /// `CancellationError`. Callers also hide local, unsynced logs with `CircleMatches.unlogged`.
    func circleMatches(cursor: String? = nil) async throws -> CircleMatchPage? {
        guard let group, let requester = identityId, isAuthenticated else { return nil }
        if isDemo {
            let logged = Set(liveEntries.map(\.movieId))
            return CircleMatchPage(items: CircleMatches.from(feed: feed, excluding: logged, me: requester))
        }
        guard isOnline else { throw APIError(status: 0, code: "offline", message: "Connect to see circle matches.") }
        let signature = circleEpoch
        let epoch = generation
        var query = [URLQueryItem(name: "membershipId", value: group.membershipId), URLQueryItem(name: "limit", value: "30")]
        if let cursor { query.append(URLQueryItem(name: "cursor", value: cursor)) }
        do {
            let page: CircleMatchPage = try await api.get("groups/\(group.id)/matches", query: query)
            try Task.checkCancellation()
            guard epoch == generation, identityId == requester,
                  circleEpoch == signature else { throw CancellationError() }
            return page
        } catch {
            guard epoch == generation, identityId == requester,
                  circleEpoch == signature else { throw CancellationError() }
            if let error = error as? APIError, error.status == 401 || error.status == 403 {
                await handle(error)
            }
            throw error
        }
    }

    func cachedCircleWrapped(year: Int) -> Wrapped? {
        guard group != nil, identityId != nil, isAuthenticated else { return nil }
        return wrappedYears[year]
    }

    /// The active circle's year in review, or nil without a circle. Stale responses (identity or circle access changed)
    /// throw `CancellationError`. Demo mode summarizes the loaded sample feed.
    func circleWrapped(year: Int) async throws -> Wrapped? {
        guard let group, let requester = identityId, isAuthenticated else { return nil }
        if isDemo {
            let wrapped = WrappedPresentation.circle(feed: feed, group: group, year: year)
            wrappedYears[year] = wrapped
            return wrapped
        }
        guard isOnline else {
            throw APIError(status: 0, code: "offline", message: "Connect to see your circle's year in review.")
        }
        let signature = circleEpoch
        let epoch = generation
        let requestEpoch = wrappedRequestEpoch
        let query = [
            URLQueryItem(name: "membershipId", value: group.membershipId),
            URLQueryItem(name: "year", value: String(year)),
            URLQueryItem(name: "offsetMinutes", value: String(WrappedPresentation.offsetMinutes(year: year)))
        ]
        do {
            let wrapped: Wrapped = try await api.get("groups/\(group.id)/wrapped", query: query)
            try Task.checkCancellation()
            guard epoch == generation, identityId == requester,
                  circleEpoch == signature, wrappedRequestEpoch == requestEpoch else { throw CancellationError() }
            wrappedYears[year] = wrapped
            return wrapped
        } catch {
            guard epoch == generation, identityId == requester,
                  circleEpoch == signature, wrappedRequestEpoch == requestEpoch else { throw CancellationError() }
            if let error = error as? APIError, error.status == 401 || error.status == 403 {
                wrappedRequestEpoch = UUID()
                wrappedYears.removeAll()
                await handle(error)
            } else if let error = error as? APIError, error.status == 409 {
                wrappedRequestEpoch = UUID()
                wrappedYears.removeAll()
                do {
                    try await refreshDirectory()
                } catch {
                    if let failure = error as? APIError, failure.status == 401 { await handle(failure) }
                    throw error
                }
            }
            throw error
        }
    }

    /// Sets, swaps, or clears your emoji on a friend's visit. The cached feed changes immediately and reverts if the
    /// server refuses or can't be reached. Returns the reactions now shown, or nil after a failure (already reported).
    func react(to item: FeedItem, with kind: ReactionKind) async -> [FeedReaction]? {
        guard let me = identityId, let group, isAuthenticated else {
            errorMessage = "Join a circle to react to friends' visits."
            return nil
        }
        guard item.identityId != me else {
            errorMessage = "You can react to friends' visits, not your own."
            return nil
        }
        let name = group.members.first { $0.identityId == me }?.displayName ?? "You"
        let next = FeedReactions.toggle(item.reactions, me: me, kind: kind)
        let optimistic = FeedReactions.applying(next, to: item.reactions, me: me, displayName: name)
        let epoch = generation, audience = circleEpoch
        if isDemo {
            do { try cacheReactions(optimistic, for: item.id); return optimistic }
            catch { show(error); return nil }
        }
        if let index = feed.firstIndex(where: { $0.id == item.id }) { feed[index].reactions = optimistic }
        let path = "groups/\(group.id)/viewings/\(item.identityId)/\(item.id)/reaction"
        do {
            let result: ReactionsResult
            if let next {
                result = try await api.send("PUT", path, body: ReactionBody(kind: next))
            } else {
                result = try await api.remove(path)
            }
            guard epoch == generation, circleEpoch == audience else { return nil }
            try cacheReactions(result.reactions, for: item.id)
            return result.reactions
        } catch {
            guard epoch == generation, circleEpoch == audience else { return nil }
            if let index = feed.firstIndex(where: { $0.id == item.id }) { feed[index].reactions = item.reactions }
            if let apiError = error as? APIError, apiError.status == 404 {
                errorMessage = "This visit is no longer shared with your circle. Pull to refresh the feed."
            } else if error is URLError {
                errorMessage = "Couldn't send your reaction. Check your connection and try again."
            } else {
                await handle(error)
            }
            return nil
        }
    }

    private func cacheReactions(_ reactions: [FeedReaction], for itemId: String) throws {
        guard let row = try cachedVisit(itemId) else { return }
        var item = try row.value()
        item.reactions = reactions
        row.data = try Wire.encoder().encode(item)
        try store.context.save()
        try reload()
    }

    private func cachedVisit(_ itemId: String) throws -> CachedFeed? {
        guard let group else { return nil }
        return try store.feed().first { row in
            guard row.matches(group, identityId: identityId) else { return false }
            return try row.value().id == itemId
        }
    }

    /// Replies to a shared visit in your circle, including your own. The reply shows in the cached feed immediately and is
    /// withdrawn if the server refuses or can't be reached. Retrying with the same `commentId` stores the reply at most once.
    /// Returns the replies now shown, or nil after a failure (already reported).
    func comment(on item: FeedItem, text: String, commentId: String) async -> [FeedComment]? {
        guard let me = identityId, let group, isAuthenticated else {
            errorMessage = "Join a circle to reply to visits."
            return nil
        }
        guard let body = FeedComments.normalize(text) else {
            errorMessage = "Replies need 1 to \(FeedComments.maxLength) characters."
            return nil
        }
        let name = group.members.first { $0.identityId == me }?.displayName ?? "You"
        let pending = FeedComment(id: commentId, identityId: me, displayName: name, text: body, createdAt: .now)
        return await changeComments(on: item, group: group, commentId: commentId, change: .post(CommentBody(text: body)),
                                    apply: { FeedComments.inserting(pending, into: $0) },
                                    revert: { FeedComments.removing(commentId, from: $0) })
    }

    /// Deletes your reply, or anyone's reply on your own visit. The reply disappears at once and returns on failure.
    func deleteComment(_ comment: FeedComment, on item: FeedItem) async -> [FeedComment]? {
        guard let me = identityId, let group, isAuthenticated else {
            errorMessage = "Join a circle to manage replies."
            return nil
        }
        guard FeedComments.canDelete(comment, on: item, me: me) else {
            errorMessage = "You can delete your own replies and replies on your visits."
            return nil
        }
        return await changeComments(on: item, group: group, commentId: comment.id, change: .delete,
                                    apply: { FeedComments.removing(comment.id, from: $0) },
                                    revert: { FeedComments.inserting(comment, into: $0) })
    }

    private enum CommentChange { case post(CommentBody), delete }

    private func changeComments(on item: FeedItem, group: Group, commentId: String, change: CommentChange,
                                apply: ([FeedComment]) -> [FeedComment],
                                revert: ([FeedComment]) -> [FeedComment]) async -> [FeedComment]? {
        let epoch = generation, audience = circleEpoch
        let optimistic = apply(item.comments)
        if isDemo {
            do { try cacheComments(for: item.id, apply); return optimistic }
            catch { show(error); return nil }
        }
        if let index = feed.firstIndex(where: { $0.id == item.id }) { feed[index].comments = optimistic }
        let path = "groups/\(group.id)/viewings/\(item.identityId)/\(item.id)/comments/\(commentId)"
        do {
            let result: CommentsResult
            switch change {
            case .post(let body): result = try await api.send("PUT", path, body: body)
            case .delete: result = try await api.remove(path)
            }
            guard epoch == generation, circleEpoch == audience else { return nil }
            try cacheComments(for: item.id) { _ in result.comments }
            return result.comments
        } catch {
            guard epoch == generation, circleEpoch == audience else { return nil }
            // Undo only this change, so another reply sent meanwhile on the same visit stays visible.
            if let index = feed.firstIndex(where: { $0.id == item.id }) { feed[index].comments = revert(feed[index].comments) }
            if let apiError = error as? APIError, apiError.status == 404 {
                errorMessage = "This visit is no longer shared with your circle. Pull to refresh the feed."
            } else if error is URLError {
                if case .post = change {
                    errorMessage = "Couldn't send your reply. Check your connection and try again."
                } else {
                    errorMessage = "Couldn't delete the reply. Check your connection and try again."
                }
            } else {
                await handle(error)
            }
            return nil
        }
    }

    private func cacheComments(for itemId: String, _ change: ([FeedComment]) -> [FeedComment]) throws {
        guard let row = try cachedVisit(itemId) else { return }
        var item = try row.value()
        item.comments = change(item.comments)
        row.data = try Wire.encoder().encode(item)
        try store.context.save()
        try reload()
    }

    func handle(_ error: any Error, backgroundSync: Bool = false) async {
        if error is CancellationError || (error as? URLError)?.code == .cancelled { return }
        if backgroundSync && SyncFailurePolicy.isTransient(error) {
            syncError = "Sync paused. Your changes are saved on this device. \(error.localizedDescription)"
            return
        }
        if let apiError = error as? APIError {
            do {
                if apiError.status == 401 {
                    generation = UUID()
                    wishlistEpoch = UUID()
                    wishlistRetryTask?.cancel()
                    hydrationTask?.cancel()
                    retryTask?.cancel()
                    await api.setCredential(nil)
                    isAuthenticated = false
                    recoveryCode = nil
                    syncError = nil
                    if !isolated { try KeychainVault.remove("credential") }
                    try applyDirectory(CircleDirectory())
                    errorMessage = Self.revokedCredentialMessage
                    return
                }
                if apiError.status == 403 {
                    do { try await refreshDirectory() }
                    catch let failure as APIError where failure.status == 401 {
                        await handle(failure)
                        return
                    } catch is CancellationError { return }
                }
            } catch { show(error); return }
        }
        show(error)
    }
    func show(_ error: any Error) { errorMessage = error.localizedDescription }
    var diaryExport: String {
        String(decoding: (try? Wire.encoder().encode(entries)) ?? Data(), as: UTF8.self)
    }

    var wishlistScope: WishlistScope? {
        guard let identityId, let group else { return nil }
        return WishlistScope(identityId: identityId, group: group)
    }

    private func wishlistIsCurrent(_ scope: WishlistScope, epoch: UUID, accountEpoch: UUID) -> Bool {
        wishlistScope == scope && wishlistEpoch == epoch && generation == accountEpoch
    }

    private func persistWishlist(_ snapshot: SharedWishlist) throws {
        guard liveScope(snapshot.scope) else { return }
        let previous = try store.sharedWishlist(scope: snapshot.scope)
        try store.saveSharedWishlist(snapshot)
        wishlistPendingCount = try store.sharedWishlists().reduce(0) { $0 + $1.outbox.count }
        wishlistRevision += 1
        for key in wishlistStateEpochs.keys.filter({ $0.scope == snapshot.scope }) {
            let movieId = key.movieId
            if previous.state(for: movieId) != snapshot.state(for: movieId) ||
                previous.outbox.filter({ $0.movieId == movieId }) != snapshot.outbox.filter({ $0.movieId == movieId }) {
                wishlistStateEpochs[key] = nil
            }
        }
        if snapshot.scope == wishlistScope { sharedWishlist = snapshot }
    }

    private func liveScope(_ scope: WishlistScope) -> Bool {
        scope.identityId == identityId && groups.contains { $0.id == scope.groupId && $0.membershipId == scope.membershipId }
    }

    func setWishlistShare(_ movie: Movie, shared: Bool, expectedScope: WishlistScope? = nil) async {
        guard let scope = wishlistScope, let group else { return }
        if let expectedScope, expectedScope != scope { return }
        await setWishlistShare(movie, shared: shared, scope: scope, group: group)
    }

    func setWishlistShare(_ movie: Movie, shared: Bool, in share: CircleWishlistShare) async {
        await setWishlistShare(movie, shared: shared, scope: share.scope, group: share.group)
    }

    private func setWishlistShare(_ movie: Movie, shared: Bool, scope: WishlistScope, group: Group) async {
        guard !isBusy, isAuthenticated, liveScope(scope),
              GroupAccessSignature(group) == GroupAccessSignature(groups.first { $0.key == group.key }) else { return }
        do {
            var snapshot = try store.sharedWishlist(scope: scope)
            guard snapshot.needsIntent(for: movie.id, shared: shared) else { return }
            guard try queueWishlistShare(movie, shared: shared, group: group, snapshot: &snapshot) else { return }
            try store.cache(movie)
            try store.context.save()
            await syncWishlist()
        } catch { if scope == wishlistScope { wishlistError = error.localizedDescription } }
    }

    struct CircleWishlistShare: Identifiable {
        let scope: WishlistScope
        let group: Group
        let desired: Bool
        let state: WishlistState?
        let pending: WishlistIntent?
        let next: WishlistIntent?
        var id: String { group.id }
    }

    /// This movie's share state in each of the user's circles, in directory order.
    func wishlistShares(for movieId: Int) -> [CircleWishlistShare] {
        _ = wishlistRevision
        guard let identityId else { return [] }
        return groups.map { group in
            let scope = WishlistScope(identityId: identityId, group: group)
            let snapshot = (try? store.sharedWishlist(scope: scope)) ?? SharedWishlist(scope: scope)
            return CircleWishlistShare(scope: scope, group: group, desired: snapshot.desiredShared(for: movieId),
                                       state: snapshot.state(for: movieId), pending: snapshot.intent(for: movieId),
                                       next: snapshot.outbox.last { $0.movieId == movieId })
        }
    }

    struct WishlistAudience {
        let identityId: String
        let directory: CircleDirectory
        var circles: [Group] { directory.groups }
        var preselected: Group? { directory.active }
    }

    var wishlistAudience: WishlistAudience? {
        guard isAuthenticated, let identityId, !groups.isEmpty else { return nil }
        return WishlistAudience(identityId: identityId, directory: directory)
    }

    func isCurrentWishlistAudience(_ audience: WishlistAudience) -> Bool {
        isAuthenticated && audience.identityId == identityId &&
            audience.circles.map(GroupAccessSignature.init) == groups.map(GroupAccessSignature.init) &&
            audience.circles.map(\.name) == groups.map(\.name)
    }

    /// Applies both checked and unchecked choices, only within the originally displayed audience.
    func setWishlistShare(_ movie: Movie, selected: Set<String>, audience: WishlistAudience) async {
        guard !isBusy, isCurrentWishlistAudience(audience) else { return }
        do {
            var queued = false
            for group in audience.circles {
                let scope = WishlistScope(identityId: audience.identityId, group: group)
                var snapshot = try store.sharedWishlist(scope: scope)
                let wanted = selected.contains(group.id)
                guard snapshot.needsIntent(for: movie.id, shared: wanted) else { continue }
                if try queueWishlistShare(movie, shared: wanted, group: group, snapshot: &snapshot) { queued = true }
            }
            guard queued else { return }
            try store.cache(movie)
            try store.context.save()
            await syncWishlist()
        } catch { wishlistError = error.localizedDescription }
    }

    /// Records one circle's share intent. Returns true when it must be synced; demo mode applies it immediately.
    private func queueWishlistShare(_ movie: Movie, shared: Bool, group: Group, snapshot: inout SharedWishlist) throws -> Bool {
        let scope = snapshot.scope
        // Never replace a prepared request, including an add followed by an offline remove.
        if snapshot.outbox.last(where: { $0.movieId == movie.id })?.shared == shared { return false }
        if isDemo && isOnline {
            snapshot.outbox.removeAll { $0.movieId == movie.id }
            let state = WishlistState(movieId: movie.id, membershipId: scope.membershipId,
                shared: shared, version: UUID().uuidString)
            snapshot.remember(state)
            let member = group.members.first(where: { $0.identityId == scope.identityId })
            if let index = snapshot.items.firstIndex(where: { $0.id == movie.id }) {
                snapshot.items[index].members.removeAll { $0.identityId == scope.identityId }
                if shared, let member { snapshot.items[index].members.append(member) }
                if snapshot.items[index].members.isEmpty { snapshot.items.remove(at: index) }
            } else if shared, let member {
                snapshot.items.append(WishlistItem(movie: movie, members: [member]))
            }
            snapshot.items.sort { $0.id < $1.id }
            try persistWishlist(snapshot)
            return false
        }
        snapshot.outbox.append(WishlistIntent(movieId: movie.id, shared: shared))
        try persistWishlist(snapshot)
        return true
    }

    func retryWishlistShare(_ movieId: Int, scope: WishlistScope, intentId: String) async {
        guard !isBusy, !isWishlistSyncing, isAuthenticated, liveScope(scope),
              let group = groups.first(where: { $0.id == scope.groupId }) else { return }
        do {
            var snapshot = try store.sharedWishlist(scope: scope)
            guard let index = snapshot.outbox.firstIndex(where: { $0.movieId == movieId }),
                  snapshot.outbox[index].id == intentId, snapshot.outbox[index].status != .queued else { return }
            if isDemo, isOnline, let latest = snapshot.outbox.last(where: { $0.movieId == movieId }),
               let movie = movies[movieId] ?? wishlist.first(where: { $0.id == movieId })
                           ?? snapshot.items.first(where: { $0.id == movieId })?.movie {
                snapshot.outbox.removeAll { $0.movieId == movieId }
                _ = try queueWishlistShare(movie, shared: latest.shared, group: group, snapshot: &snapshot)
                return
            }
            snapshot.outbox[index].retry()
            try persistWishlist(snapshot)
            await syncWishlist(retry: WishlistStateKey(scope: scope, movieId: movieId))
        } catch { if scope == wishlistScope { wishlistError = error.localizedDescription } }
    }

    func loadWishlistState(_ movieId: Int) async {
        guard let scope = wishlistScope else { return }
        await loadWishlistState(movieId, scope: scope, activeOnly: true)
    }

    private func loadWishlistState(_ movieId: Int, scope: WishlistScope, activeOnly: Bool = false) async {
        guard !Task.isCancelled, !isDemo, !isBusy, isOnline, isAuthenticated, liveScope(scope) else { return }
        let epoch = wishlistEpoch, accountEpoch = generation
        let stateEpoch = UUID()
        let key = WishlistStateKey(scope: scope, movieId: movieId)
        wishlistStateEpochs[key] = stateEpoch
        func current() -> Bool {
            !Task.isCancelled && generation == accountEpoch && liveScope(scope) &&
                (!activeOnly || wishlistIsCurrent(scope, epoch: epoch, accountEpoch: accountEpoch)) &&
                wishlistStateEpochs[key] == stateEpoch
        }
        defer { if wishlistStateEpochs[key] == stateEpoch { wishlistStateEpochs[key] = nil } }
        do {
            let state = try await fetchWishlistState(movieId, scope: scope)
            guard current() else { return }
            var snapshot = try store.sharedWishlist(scope: scope)
            snapshot.remember(state)
            try persistWishlist(snapshot)
        } catch {
            guard current() else { return }
            if let apiError = error as? APIError, [401, 403, 409].contains(apiError.status) {
                await reconcileWishlistMembership(scope: scope, epoch: epoch, accountEpoch: accountEpoch)
            }
            guard current(), scope == wishlistScope else { return }
            wishlistError = error.localizedDescription
        }
    }

    /// Refreshes this movie's share state for every circle, so the picker can show each one.
    func loadWishlistStates(_ movieId: Int) async {
        guard !isDemo, !isBusy, isOnline, isAuthenticated, let identityId else { return }
        let accountEpoch = generation
        for group in groups {
            guard !Task.isCancelled, generation == accountEpoch else { return }
            let scope = WishlistScope(identityId: identityId, group: group)
            await loadWishlistState(movieId, scope: scope)
        }
    }

    private func fetchWishlistState(_ movieId: Int, scope: WishlistScope) async throws -> WishlistState {
        let state: WishlistState = try await api.get("groups/\(scope.groupId)/wishlist/\(movieId)",
            query: [URLQueryItem(name: "membershipId", value: scope.membershipId)])
        guard state.movieId == movieId, state.membershipId == scope.membershipId else {
            throw APIError(status: 409, code: "membership_changed", message: "Refresh your circle before sharing.")
        }
        return state
    }

    // Both 403 and 409 can be stale membership responses. Recheck /me before retaining any work.
    private func reconcileWishlistMembership(scope: WishlistScope, epoch: UUID, accountEpoch: UUID) async {
        do {
            try await refreshDirectory()
        } catch {
            guard generation == accountEpoch, wishlistEpoch == epoch, liveScope(scope) else { return }
            if let apiError = error as? APIError, apiError.status == 401 { await handle(error) }
            else if scope == wishlistScope { wishlistError = error.localizedDescription }
        }
    }

    func syncWishlist(loadMore: Bool = false) async {
        await syncWishlist(loadMore: loadMore, retry: nil)
    }

    private func syncWishlist(loadMore: Bool = false, retry: WishlistStateKey?) async {
        guard !isDemo, !isBusy, isOnline, isAuthenticated, !isWishlistSyncing,
              let identityId, !groups.isEmpty else { return }
        let activeScope = wishlistScope
        isWishlistSyncing = true
        if retry == nil || retry?.scope == activeScope { wishlistError = nil }
        let epoch = wishlistEpoch, accountEpoch = generation
        defer {
            isWishlistSyncing = false
            if wishlistEpoch == epoch, generation == accountEpoch { scheduleWishlistRetry() }
            else if !isolated, self.identityId == identityId {
                Task { [weak self] in await self?.syncWishlist() }
            }
        }
        if !loadMore {
            for group in groups {
                let scope = WishlistScope(identityId: identityId, group: group)
                guard retry == nil || retry?.scope == scope else { continue }
                guard generation == accountEpoch, wishlistEpoch == epoch else { return }
                do { try await drainWishlist(scope: scope, movieId: retry?.movieId, epoch: epoch, accountEpoch: accountEpoch) }
                catch { if scope == wishlistScope && wishlistEpoch == epoch { wishlistError = error.localizedDescription } }
            }
        }
        guard let scope = activeScope, retry == nil || retry?.scope == scope,
              wishlistIsCurrent(scope, epoch: epoch, accountEpoch: accountEpoch) else { return }
        do {
            var query = [URLQueryItem(name: "membershipId", value: scope.membershipId),
                         URLQueryItem(name: "limit", value: "30")]
            if loadMore {
                guard let cursor = sharedWishlist?.nextCursor else { return }
                query.append(URLQueryItem(name: "cursor", value: cursor))
            }
            let page: WishlistPage = try await api.get("groups/\(scope.groupId)/wishlist", query: query)
            guard wishlistIsCurrent(scope, epoch: epoch, accountEpoch: accountEpoch),
                  var snapshot = sharedWishlist else { return }
            snapshot.apply(page, replacing: !loadMore)
            try persistWishlist(snapshot)
        } catch {
            guard wishlistIsCurrent(scope, epoch: epoch, accountEpoch: accountEpoch) else { return }
            if let apiError = error as? APIError, [403, 409].contains(apiError.status) {
                await reconcileWishlistMembership(scope: scope, epoch: epoch, accountEpoch: accountEpoch)
            } else if let apiError = error as? APIError, apiError.status == 401 {
                await handle(error)
            }
            guard wishlistIsCurrent(scope, epoch: epoch, accountEpoch: accountEpoch) else { return }
            wishlistError = error.localizedDescription
        }
    }

    private func drainWishlist(scope: WishlistScope, movieId: Int?, epoch: UUID, accountEpoch: UUID) async throws {
        let signature = GroupAccessSignature(groups.first { $0.id == scope.groupId })
        func current() -> Bool {
            generation == accountEpoch && wishlistEpoch == epoch && liveScope(scope) &&
                GroupAccessSignature(groups.first { $0.id == scope.groupId }) == signature
        }
        var blocked = Set<Int>()
        let ids = try store.sharedWishlist(scope: scope).outbox.filter { movieId == nil || $0.movieId == movieId }.map(\.id)
        for id in ids {
            guard current(), let initial = try store.sharedWishlist(scope: scope).outbox.first(where: { $0.id == id }) else { return }
            guard !blocked.contains(initial.movieId) else { continue }
            blocked.insert(initial.movieId)
            guard initial.status != .conflict, initial.nextAttempt <= .now else { continue }
            var intent = initial
            do {
                if intent.write == nil {
                    let state = try await fetchWishlistState(intent.movieId, scope: scope)
                    guard current() else { return }
                    var snapshot = try store.sharedWishlist(scope: scope)
                    intent.prepare(state: state)
                    snapshot.remember(state)
                    guard let index = snapshot.outbox.firstIndex(where: { $0.id == id }) else { continue }
                    snapshot.outbox[index] = intent
                    try persistWishlist(snapshot)
                }
                guard let write = intent.write, write.membershipId == scope.membershipId else { continue }
                let _: WishlistState = try await api.send("PUT",
                    "groups/\(scope.groupId)/wishlist/\(intent.movieId)", body: write)
                guard current() else { return }
                // Idempotent replay may return an old success superseded on another device.
                // Confirm current state before declaring success or preparing a successor.
                let confirmed = try await fetchWishlistState(intent.movieId, scope: scope)
                guard current() else { return }
                var snapshot = try store.sharedWishlist(scope: scope)
                snapshot.remember(confirmed)
                if confirmed.shared == intent.shared {
                    snapshot.outbox.removeAll { $0.id == id }
                    blocked.remove(intent.movieId)
                } else if let index = snapshot.outbox.firstIndex(where: { $0.id == id }) {
                    intent.status = .conflict
                    intent.error = "Changed on another device. Retry explicitly to apply your choice."
                    snapshot.outbox[index] = intent
                }
                try persistWishlist(snapshot)
            } catch {
                guard current() else { return }
                let apiError = error as? APIError
                if let apiError, [403, 409].contains(apiError.status) {
                    await reconcileWishlistMembership(scope: scope, epoch: epoch, accountEpoch: accountEpoch)
                } else if apiError?.status == 401 { await handle(error); return }
                guard current() else { return }
                var snapshot = try store.sharedWishlist(scope: scope)
                guard let index = snapshot.outbox.firstIndex(where: { $0.id == id }) else { return }
                if apiError?.status == 409 {
                    intent.status = .conflict
                    intent.error = "Changed on another device. Refresh, then retry explicitly to apply your choice."
                    snapshot.states.removeAll { $0.movieId == intent.movieId }
                } else {
                    intent.failed(error.localizedDescription, retryable: apiError?.status == 403 || (apiError?.retryable ?? true))
                }
                snapshot.outbox[index] = intent
                try persistWishlist(snapshot)
                if scope == wishlistScope { wishlistError = error.localizedDescription }
                if apiError?.status == 409 { await loadWishlistState(intent.movieId, scope: scope) }
            }
        }
    }

    private func scheduleWishlistRetry() {
        wishlistRetryTask?.cancel()
        guard !isolated, isOnline, isAuthenticated, !isBusy else { return }
        let heads = ((try? store.sharedWishlists()) ?? []).flatMap { snapshot in
            var seen = Set<Int>()
            return snapshot.outbox.filter { seen.insert($0.movieId).inserted }
        }
        let dates = heads.filter { $0.status != .conflict && $0.nextAttempt != .distantFuture }.map(\.nextAttempt)
        guard let next = dates.min() else { return }
        wishlistRetryTask = Task { [weak self] in
            do {
                try await Task.sleep(for: .seconds(max(1, next.timeIntervalSinceNow)))
                await self?.syncWishlist()
            } catch {}
        }
    }
}
