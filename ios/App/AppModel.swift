import Foundation
import Network
import Observation
import TheaterLogCore

@MainActor @Observable final class AppModel {
    static let revokedCredentialMessage = "Your credential was revoked. Your private diary and unsynced visits remain on this device. Open Settings to export any unsynced work before recovering; recovery replaces all local data."
    let store: LocalStore
    let api: APIClient
    private(set) var isDemo = false
    var entries: [Viewing] = []
    var movies: [Int: Movie] = [:]
    var wishlist: [Movie] = []
    var favorites: Set<Int> = []
    var feed: [FeedItem] = []
    var group: Group?
    var pending: [Mutation] = []
    var isAuthenticated = false
    var isOnline = true
    var isSyncing = false
    var isBusy = false
    var errorMessage: String?
    var recoveryCode: String?
    var feedCursor: String?
    var revision = 0
    var identityId: String? { store.state.identityId }
    var hasIdentity: Bool { identityId != nil }
    var isOwner: Bool { group?.ownerId == identityId }
    var liveEntries: [Viewing] { entries.filter { !$0.deleted } }
    var conflicts: [Mutation] { pending.filter { $0.status != .queued } }
    var recentLocations: [String] {
        var seen = Set<String>()
        return liveEntries.compactMap(\.location).filter { location in
            let normalized = location.trimmingCharacters(in: .whitespacesAndNewlines)
            return !["home", "at home"].contains(normalized.lowercased()) && seen.insert(normalized).inserted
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
    @ObservationIgnored private var hydrationTask: Task<Void, Never>?
    @ObservationIgnored private let isolated: Bool

    struct Credential: Codable {
        var identityId: String
        var token: String
        var requiresReset: Bool = false
    }

    init(store: LocalStore, isolated: Bool = false, apiClient: APIClient? = nil) {
        self.store = store; self.isolated = isolated
        let configured = isolated ? nil : Bundle.main.object(forInfoDictionaryKey: "THEATERLOG_API_URL") as? String
        api = apiClient ?? APIClient(baseURL: URL(string: configured ?? "") ?? URL(string: "https://localhost.invalid/api/v1")!)
    }

    static func demo() throws -> AppModel {
        let store = try LocalStore(inMemory: true)
        try DemoStore.seed(store)
        let api = APIClient(baseURL: URL(string: "https://localhost.invalid/api/v1")!, transport: DemoTransport())
        let model = AppModel(store: store, isolated: true, apiClient: api)
        model.isDemo = true
        return model
    }

    func resetDemo() {
        guard isDemo else { return }
        do {
            try DemoStore.seed(store)
            errorMessage = nil
            try reload()
        } catch { show(error) }
    }

    func start() async {
        guard !started else { return }
        started = true
        do {
            if isDemo { isAuthenticated = true }
            if !isolated {
                _ = try KeychainVault.deviceID()
                if let saved = try KeychainVault.read("credential"),
                   let data = saved.data(using: .utf8) {
                    let credential = try JSONDecoder().decode(Credential.self, from: data)
                    if credential.requiresReset || (store.state.identityId != nil && store.state.identityId != credential.identityId) {
                        try store.clearPrivateData()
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
            if !isolated {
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
        group = try store.group()
        feed = try store.feed().filter {
            $0.groupId == group?.id && $0.membershipId == group?.membershipId
        }.map { try $0.value() }
        pending = try store.pending().map { try $0.value() }
        revision += 1
    }

    func authenticate(recovery: String? = nil) async {
        guard !isDemo else {
            errorMessage = "Identity and recovery are unavailable in demo mode."
            return
        }
        guard !isBusy else { return }
        isBusy = true
        let epoch = UUID()
        generation = epoch
        hydrationTask?.cancel()
        retryTask?.cancel()
        defer { isBusy = false; Task { await sync() } }
        do {
            let result: IdentityResponse
            if let recovery {
                result = try await api.send("POST", "identity/recover", body: RecoveryBody(recoveryCode: recovery))
            } else {
                result = try await api.send("POST", "identity", body: EmptyBody())
            }
            recoveryCode = result.recoveryCode
            var record = Credential(identityId: result.identityId, token: result.credential, requiresReset: true)
            try saveCredential(record)
            isAuthenticated = false
            await api.setCredential(nil)
            try store.clearPrivateData()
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

    private func saveCredential(_ credential: Credential) throws {
        let saved = String(decoding: try JSONEncoder().encode(credential), as: UTF8.self)
        try KeychainVault.write(saved, account: "credential")
    }

    func createGroup(name: String, displayName: String) async {
        await groupAction {
            let group: Group = try await self.api.send("POST", "groups",
                body: CreateGroupBody(name: name, displayName: displayName))
            try self.adopt(group)
        }
    }
    func joinGroup(code: String, displayName: String) async {
        await groupAction {
            let group: Group = try await self.api.send("POST", "groups/join",
                body: JoinGroupBody(joinCode: code, displayName: displayName))
            try self.adopt(group)
        }
    }

    private func adopt(_ newGroup: Group?) throws {
        if GroupAccessSignature(group) != GroupAccessSignature(newGroup) {
            try store.clearFeed()
            feedCursor = nil
        }
        if group?.membershipId != newGroup?.membershipId || group?.id != newGroup?.id {
            try invalidateOldShares(keeping: newGroup)
        }
        try store.setGroup(newGroup)
        try store.context.save()
        try reload()
    }

    private func invalidateOldShares(keeping newGroup: Group?) throws {
        // Prepared requests may already have reached the server. Never silently rewrite their payload.
        for row in try store.pending() {
            var mutation = try row.value()
            if !mutation.shares(with: newGroup) {
                mutation.status = .blocked
                mutation.error = "This share belongs to a previous membership. Keep it private using Resolve; it will not be shared with a new group."
                try row.set(mutation)
            }
        }
        for row in try store.entries() {
            var viewing = try row.value()
            if viewing.groupId != nil && (viewing.groupId != newGroup?.id || viewing.membershipId != newGroup?.membershipId) {
                viewing.groupId = nil; viewing.membershipId = nil
                try row.set(viewing)
            }
        }
    }

    func rotateInvite(enabled: Bool) async {
        guard let group else { return }
        await groupAction {
            let updated: Group = try await self.api.send("PUT", "groups/\(group.id)/invite", body: InviteBody(enabled: enabled))
            try self.adopt(updated)
        }
    }
    func transfer(to identity: String) async {
        guard let group else { return }
        await groupAction {
            let updated: Group = try await self.api.send("PUT", "groups/\(group.id)/owner", body: OwnerBody(identityId: identity))
            try self.adopt(updated)
        }
    }
    func removeMember(_ member: Member) async {
        guard let group else { return }
        await groupAction {
            try await self.api.delete("groups/\(group.id)/members/\(member.identityId)")
            var localGroup = group
            localGroup.members.removeAll { $0.identityId == member.identityId }
            try self.adopt(localGroup)
            let updated: Group = try await self.api.get("groups/\(group.id)")
            try self.adopt(updated)
        }
    }
    func leaveGroup(delete: Bool = false) async {
        guard let group else { return }
        await groupAction {
            try await self.api.delete(delete ? "groups/\(group.id)" : "groups/\(group.id)/membership")
            try self.adopt(nil)
        }
    }
    func withdrawShares() async {
        guard let group else { return }
        await groupAction {
            try await self.api.delete("groups/\(group.id)/shares")
            try self.invalidateOldShares(keeping: nil)
            try self.store.clearFeed()
            try self.store.setGroup(nil)
            try self.store.context.save()
            try self.reload()
            let me: MeResponse = try await self.api.get("me")
            guard me.identityId == self.identityId else {
                throw APIError(status: 401, code: "identity_changed", message: "Recover your identity to continue.")
            }
            try self.adopt(me.group)
        }
    }
    func deleteIdentity() async {
        await groupAction {
            try await self.api.delete("me")
            self.generation = UUID()
            self.hydrationTask?.cancel()
            self.retryTask?.cancel()
            try KeychainVault.remove("credential")
            await self.api.setCredential(nil)
            try self.store.clearPrivateData()
            ArtworkLoader.clear()
            self.recoveryCode = nil
            self.isAuthenticated = false
            try self.reload()
        }
    }
    private func groupAction(_ action: @MainActor () async throws -> Void) async {
        guard !isDemo else {
            errorMessage = "Group and identity changes are unavailable in demo mode."
            return
        }
        guard !isBusy, !isSyncing, isAuthenticated else {
            errorMessage = "Wait for sync to finish, or recover your identity before changing group settings."
            return
        }
        isBusy = true
        generation = UUID()
        hydrationTask?.cancel()
        defer { isBusy = false; Task { await sync() } }
        do { try await action() } catch {
            store.context.rollback()
            await handle(error)
        }
    }

    func save(_ viewing: Viewing, movie: Movie) throws {
        guard !isBusy else { throw APIError(status: 0, code: "busy", message: "Please wait for the account change to finish.") }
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
    func deleteViewing(_ viewing: Viewing) {
        do {
            guard !isBusy else { return }
            var tombstone = viewing
            tombstone.deleted = true
            let movie = movies[viewing.movieId] ?? Movie(id: viewing.movieId, title: "Movie")
            if isDemo {
                try DemoStore.save(tombstone, movie: movie, in: store)
            } else {
                try store.saveDraft(tombstone, movie: movie, deleting: true)
            }
            try reload()
            Task { await sync() }
        } catch { show(error) }
    }

    func sync() async {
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
            let me: MeResponse = try await api.get("me")
            guard epoch == generation else { return }
            guard me.identityId == identityId else {
                throw APIError(status: 401, code: "identity_changed", message: "The active identity changed. Recover to continue.")
            }
            try adopt(me.group)
            try await pull(epoch: epoch)
            guard epoch == generation else { return }
            try await drain(epoch: epoch)
            guard epoch == generation else { return }
            try await pull(epoch: epoch)
            guard epoch == generation else { return }
            startMetadataHydration(epoch: epoch)
            try await refreshFeed(epoch: epoch)
            try reload()
            syncFailures = 0
        } catch {
            guard epoch == generation else { return }
            syncFailures += 1
            store.context.rollback()
            await handle(error)
        }
    }

    private func pull(epoch: UUID) async throws {
        var more = true
        while more {
            var query = [URLQueryItem(name: "limit", value: "100")]
            if let cursor = store.state.cursor { query.append(URLQueryItem(name: "cursor", value: cursor)) }
            let page: SyncPage = try await api.get("sync", query: query)
            guard epoch == generation else { return }
            for remote in page.items {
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
            guard mutation.shares(with: group) else {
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
                guard epoch == generation else { return }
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
                mutation.conflict(error.message)
                try pendingRow.set(mutation); try store.context.save()
                blockedEntries.insert(mutation.entryId)
            } catch let error as APIError where error.status == 400 || error.status == 404 || error.status == 422 {
                mutation.status = .blocked; mutation.error = error.message
                try pendingRow.set(mutation); try store.context.save()
                blockedEntries.insert(mutation.entryId)
            } catch {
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
                draft.groupId = nil; draft.membershipId = nil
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

    private func refreshFeed(epoch: UUID) async throws {
        guard let group else { return }
        let signature = GroupAccessSignature(group)
        let page: FeedPage = try await api.get("groups/\(group.id)/feed", query: [URLQueryItem(name: "limit", value: "50")])
        guard epoch == generation, GroupAccessSignature(self.group) == signature else { return }
        try store.clearFeed()
        for item in page.items {
            store.context.insert(try CachedFeed(item: item, group: group))
            try store.cache(item.movie)
        }
        feedCursor = page.nextCursor
        try store.context.save()
    }

    func loadMoreFeed() async {
        guard let group, let cursor = feedCursor, !isBusy else { return }
        let signature = GroupAccessSignature(group)
        let epoch = generation
        do {
            let page: FeedPage = try await api.get("groups/\(group.id)/feed",
                query: [URLQueryItem(name: "cursor", value: cursor), URLQueryItem(name: "limit", value: "50")])
            guard epoch == generation, GroupAccessSignature(self.group) == signature else { return }
            let existing = Set(try store.feed().map(\.id))
            for item in page.items where !existing.contains(item.id) {
                store.context.insert(try CachedFeed(item: item, group: group))
                try store.cache(item.movie)
            }
            feedCursor = page.nextCursor
            try store.context.save(); try reload()
        } catch { await handle(error) }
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
    func toggleFavorite(_ movieId: Int) {
        guard identityId != nil else {
            errorMessage = "Create or recover your identity before adding Favorites."
            return
        }
        guard !isBusy else {
            errorMessage = "Please wait for the account change to finish before updating Favorites."
            return
        }
        var updated = favorites
        if !updated.insert(movieId).inserted { updated.remove(movieId) }
        do {
            try store.setFavoriteMovieIDs(Array(updated))
            try reload()
        } catch { show(error) }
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
                await handle(error)
            }
        }
    }
    func stats(for movie: Movie) async throws -> MovieStats? {
        if isDemo { return DemoCatalog.stats(movieId: movie.id, feed: feed) }
        guard let group, isAuthenticated, isOnline else { return nil }
        let signature = GroupAccessSignature(group)
        let epoch = generation
        do {
            let stats: MovieStats = try await api.get("groups/\(group.id)/movies/\(movie.id)/stats")
            guard epoch == generation, GroupAccessSignature(self.group) == signature else { return nil }
            return stats
        } catch {
            await handle(error)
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
        let epoch = generation
        do { try cacheReactions(optimistic, for: item.id) } catch { show(error); return nil }
        if isDemo { return optimistic }
        let path = "groups/\(group.id)/viewings/\(item.identityId)/\(item.id)/reaction"
        do {
            let result: ReactionsResult
            if let next {
                result = try await api.send("PUT", path, body: ReactionBody(kind: next))
            } else {
                result = try await api.remove(path)
            }
            guard epoch == generation else { return nil }
            try cacheReactions(result.reactions, for: item.id)
            return result.reactions
        } catch {
            guard epoch == generation else { return nil }
            try? cacheReactions(item.reactions, for: item.id)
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
        guard let row = try store.feed().first(where: { $0.id == itemId }) else { return }
        var item = try row.value()
        item.reactions = reactions
        row.data = try Wire.encoder().encode(item)
        try store.context.save()
        try reload()
    }

    func handle(_ error: any Error) async {
        if error is CancellationError || (error as? URLError)?.code == .cancelled { return }
        if let apiError = error as? APIError {
            do {
                if apiError.status == 401 {
                    generation = UUID()
                    hydrationTask?.cancel()
                    retryTask?.cancel()
                    await api.setCredential(nil)
                    isAuthenticated = false
                    try KeychainVault.remove("credential")
                    try adopt(nil)
                    errorMessage = Self.revokedCredentialMessage
                    return
                }
                if apiError.status == 403 {
                    try adopt(nil)
                }
            } catch { show(error); return }
        }
        show(error)
    }
    func show(_ error: any Error) { errorMessage = error.localizedDescription }
    var diaryExport: String {
        String(decoding: (try? Wire.encoder().encode(entries)) ?? Data(), as: UTF8.self)
    }
}
