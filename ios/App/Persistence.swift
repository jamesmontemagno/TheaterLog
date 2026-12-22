import Foundation
import SwiftData
import TheaterLogCore

enum TheaterSchemaV1: VersionedSchema {
    static var versionIdentifier: Schema.Version { .init(1, 0, 0) }
    static var models: [any PersistentModel.Type] {
        [LocalEntry.self, CachedMovie.self, CachedExtendedDetails.self, CachedFeed.self, PendingWrite.self, AccountState.self]
    }

    @Model final class LocalEntry {
        @Attribute(.unique) var id: String
        var draft: Data
        var server: Data?
        var movieId: Int
        var seenDate: Date
        var deleted: Bool
        init(viewing: Viewing) throws {
            id = viewing.id; draft = try Wire.encoder().encode(viewing)
            movieId = viewing.movieId; seenDate = viewing.seenDate; deleted = viewing.deleted
        }
        func value() throws -> Viewing { try Wire.decoder().decode(Viewing.self, from: draft) }
        func remote() throws -> Viewing? {
            try server.map { try Wire.decoder().decode(Viewing.self, from: $0) }
        }
        func set(_ viewing: Viewing) throws {
            draft = try Wire.encoder().encode(viewing)
            movieId = viewing.movieId; seenDate = viewing.seenDate; deleted = viewing.deleted
        }
    }

    @Model final class CachedMovie {
        @Attribute(.unique) var id: Int
        var data: Data
        var expiresAt: Date
        init(movie: Movie) throws {
            id = movie.id; data = try Wire.encoder().encode(movie)
            expiresAt = .now.addingTimeInterval(86_400)
        }
        func value() throws -> Movie { try Wire.decoder().decode(Movie.self, from: data) }
    }

    @Model final class CachedExtendedDetails {
        @Attribute(.unique) var key: String
        var identityId: String
        var movieId: Int
        var schemaVersion: Int
        var data: Data
        var lastAccessAt: Date
        init(identityId: String, movieId: Int, value: CachedMovieDetails, now: Date) throws {
            key = "\(identityId)/\(movieId)"; self.identityId = identityId; self.movieId = movieId
            schemaVersion = 1; data = try Self.encode(value); lastAccessAt = now
        }
        static func encode(_ value: CachedMovieDetails) throws -> Data {
            // Keep Date precision at expiry boundaries; the wire formatter rounds to milliseconds.
            try JSONEncoder().encode(value)
        }
        func value() throws -> CachedMovieDetails {
            do {
                return try JSONDecoder().decode(CachedMovieDetails.self, from: data)
            } catch DecodingError.typeMismatch(let type, _) where type == Double.self {
                // Existing rows stored dates as ISO-8601 strings.
                return try Wire.decoder().decode(CachedMovieDetails.self, from: data)
            }
        }
    }

    @Model final class CachedFeed {
        @Attribute(.unique) var id: String
        var groupId: String
        var membershipId: String
        var data: Data
        var updatedAt: Date
        init(item: FeedItem, group: Group, identityId: String? = nil) throws {
            id = identityId.map { "\($0)/\(group.id)/\(group.membershipId)/\(item.identityId)/\(item.id)" } ?? item.id
            groupId = group.id; membershipId = group.membershipId
            data = try Wire.encoder().encode(item); updatedAt = item.updatedAt
        }
        func matches(_ group: Group, identityId: String?) -> Bool {
            guard groupId == group.id, membershipId == group.membershipId, let identityId else { return false }
            // Legacy ids were unqualified UUIDs in the same account store.
            return !id.contains("/") || id.hasPrefix("\(identityId)/\(groupId)/\(membershipId)/")
        }
        func value() throws -> FeedItem { try Wire.decoder().decode(FeedItem.self, from: data) }
    }

    @Model final class PendingWrite {
        @Attribute(.unique) var id: String
        var entryId: String
        var createdAt: Date
        var data: Data
        init(mutation: Mutation) throws {
            id = mutation.id; entryId = mutation.entryId; createdAt = mutation.createdAt
            data = try Wire.encoder().encode(mutation)
        }
        func value() throws -> Mutation { try Wire.decoder().decode(Mutation.self, from: data) }
        func set(_ mutation: Mutation) throws { data = try Wire.encoder().encode(mutation) }
    }

    @Model final class AccountState {
        @Attribute(.unique) var key: String
        var identityId: String?
        var groupData: Data?
        var cursor: String?
        init() { key = "account" }
    }
}

enum TheaterMigrationPlan: SchemaMigrationPlan {
    static var schemas: [any VersionedSchema.Type] { [TheaterSchemaV1.self] }
    static var stages: [MigrationStage] { [] }
}

typealias LocalEntry = TheaterSchemaV1.LocalEntry
typealias CachedMovie = TheaterSchemaV1.CachedMovie
typealias CachedExtendedDetails = TheaterSchemaV1.CachedExtendedDetails
typealias CachedFeed = TheaterSchemaV1.CachedFeed
typealias PendingWrite = TheaterSchemaV1.PendingWrite
typealias AccountState = TheaterSchemaV1.AccountState

@MainActor final class LocalStore {
    let container: ModelContainer
    let context: ModelContext
    let state: AccountState
    private let defaults: UserDefaults?
    private var transientSearchIDs: [Int] = []
    private var transientWishlists: [String: [Movie]] = [:]
    private var transientSharedWishlist: Data?
    private let sharedWishlistURL: URL?
    private var transientFavoriteMovieIDs: [Int] = []
    private var transientDiarySort = DiarySort.newestSeen

    init(inMemory: Bool = false, wishlistURL: URL? = nil) throws {
        defaults = inMemory ? nil : .standard
        if let wishlistURL {
            sharedWishlistURL = wishlistURL
        } else if inMemory {
            sharedWishlistURL = nil
        } else {
            let directory = try FileManager.default.url(for: .applicationSupportDirectory,
                in: .userDomainMask, appropriateFor: nil, create: true)
            sharedWishlistURL = directory.appendingPathComponent("TheaterLog.shared-wishlist.json")
        }
        let schema = Schema(versionedSchema: TheaterSchemaV1.self)
        container = try ModelContainer(for: schema, migrationPlan: TheaterMigrationPlan.self,
                                       configurations: [ModelConfiguration(schema: schema, isStoredInMemoryOnly: inMemory)])
        context = ModelContext(container)
        context.autosaveEnabled = false
        if let existing = try context.fetch(FetchDescriptor<AccountState>()).first {
            state = existing
        } else {
            state = AccountState()
            context.insert(state)
            try context.save()
        }
        try pruneMovieDetails()
        try context.save()
    }

    func entries() throws -> [LocalEntry] {
        try context.fetch(FetchDescriptor<LocalEntry>(sortBy: [SortDescriptor(\.seenDate, order: .reverse)]))
    }
    func pending() throws -> [PendingWrite] {
        try context.fetch(FetchDescriptor<PendingWrite>(sortBy: [SortDescriptor(\.createdAt)]))
    }
    func movies() throws -> [CachedMovie] { try context.fetch(FetchDescriptor<CachedMovie>()) }
    private var recentSearchKey: String? {
        state.identityId.map { "theaterlog.recentSearchMovieIDs.\($0)" }
    }
    private var wishlistKey: String? {
        state.identityId.map { "theaterlog.wishlistMovies.\($0)" }
    }
    private var favoritesKey: String? {
        state.identityId.map { "theaterlog.favoriteMovieIDs.\($0)" }
    }
    private var diarySortKey: String? {
        state.identityId.map { "theaterlog.diarySort.\($0)" }
    }
    var diarySort: DiarySort {
        get {
            guard let defaults else { return transientDiarySort }
            guard let diarySortKey, let value = defaults.string(forKey: diarySortKey) else { return .newestSeen }
            return DiarySort(rawValue: value) ?? .newestSeen
        }
        set {
            guard let defaults else {
                transientDiarySort = newValue
                return
            }
            guard let diarySortKey else { return }
            defaults.set(newValue.rawValue, forKey: diarySortKey)
        }
    }
    func recentSearchIDs() -> [Int] {
        guard let defaults else { return transientSearchIDs }
        guard let recentSearchKey else { return [] }
        return defaults.array(forKey: recentSearchKey) as? [Int] ?? []
    }
    func rememberSearch(_ items: [Movie]) {
        guard !items.isEmpty else { return }
        var seen = Set<Int>()
        let recent = Array((items.map(\.id) + recentSearchIDs()).filter { seen.insert($0).inserted }.prefix(100))
        if let defaults {
            guard let recentSearchKey else { return }
            defaults.set(recent, forKey: recentSearchKey)
        } else {
            transientSearchIDs = recent
        }
    }
    func wishlistMovies() throws -> [Movie] {
        guard let defaults else { return transientWishlists[state.identityId ?? "unscoped"] ?? [] }
        guard let wishlistKey, let data = defaults.data(forKey: wishlistKey) else { return [] }
        return try Wire.decoder().decode([Movie].self, from: data)
    }
    func setWishlistMovies(_ movies: [Movie]) throws {
        guard let defaults else {
            transientWishlists[state.identityId ?? "unscoped"] = movies
            return
        }
        guard let wishlistKey else { return }
        defaults.set(try Wire.encoder().encode(movies), forKey: wishlistKey)
    }
    func removeWishlistMovie(_ id: Int) throws {
        try setWishlistMovies(wishlistMovies().filter { $0.id != id })
    }
    func sharedWishlists() throws -> [SharedWishlist] {
        let data: Data?
        if let sharedWishlistURL {
            data = FileManager.default.fileExists(atPath: sharedWishlistURL.path) ?
                try Data(contentsOf: sharedWishlistURL) : nil
        } else { data = transientSharedWishlist }
        guard let data else { return [] }
        let saved = try (try? Wire.decoder().decode([SharedWishlist].self, from: data))
            ?? [Wire.decoder().decode(SharedWishlist.self, from: data)]
        guard saved.allSatisfy({ $0.scope.identityId == state.identityId }) else {
            try clearSharedWishlist()
            return []
        }
        return saved
    }
    func sharedWishlist(scope: WishlistScope) throws -> SharedWishlist {
        try sharedWishlists().first { $0.scope == scope } ?? SharedWishlist(scope: scope)
    }
    func saveSharedWishlist(_ snapshot: SharedWishlist) throws {
        guard snapshot.scope.identityId == state.identityId else { return }
        var saved = try sharedWishlists()
        saved.removeAll { $0.scope == snapshot.scope }
        saved.append(snapshot)
        try saveSharedWishlists(saved)
    }
    func saveSharedWishlists(_ snapshots: [SharedWishlist]) throws {
        if snapshots.isEmpty { try clearSharedWishlist(); return }
        let data = try Wire.encoder().encode(snapshots)
        if let sharedWishlistURL {
            try data.write(to: sharedWishlistURL, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
        } else { transientSharedWishlist = data }
    }
    func clearSharedWishlist() throws {
        if let sharedWishlistURL, FileManager.default.fileExists(atPath: sharedWishlistURL.path) {
            try FileManager.default.removeItem(at: sharedWishlistURL)
        }
        transientSharedWishlist = nil
    }
    func favoriteMovieIDs() throws -> [Int] {
        guard let defaults else { return transientFavoriteMovieIDs }
        guard let favoritesKey, let data = defaults.data(forKey: favoritesKey) else { return [] }
        return try Wire.decoder().decode([Int].self, from: data)
    }
    func setFavoriteMovieIDs(_ ids: [Int]) throws {
        let unique = Array(Set(ids)).sorted()
        guard let defaults else {
            transientFavoriteMovieIDs = unique
            return
        }
        guard let favoritesKey else { return }
        defaults.set(try Wire.encoder().encode(unique), forKey: favoritesKey)
    }
    func feed() throws -> [CachedFeed] {
        try context.fetch(FetchDescriptor<CachedFeed>(sortBy: [
            SortDescriptor(\.updatedAt, order: .reverse), SortDescriptor(\.id, order: .reverse)
        ]))
    }
    func entry(_ id: String) throws -> LocalEntry? {
        try context.fetch(FetchDescriptor<LocalEntry>(predicate: #Predicate { $0.id == id })).first
    }
    func directory() throws -> CircleDirectory {
        guard let data = state.groupData else { return CircleDirectory() }
        if let saved = try? Wire.decoder().decode(CircleDirectory.self, from: data) { return saved }
        return CircleDirectory(legacy: try Wire.decoder().decode(Group.self, from: data))
    }
    func setDirectory(_ directory: CircleDirectory) throws {
        state.groupData = try Wire.encoder().encode(directory)
    }
    func group() throws -> Group? { try directory().active }
    func setGroup(_ group: Group?) throws {
        state.groupData = try group.map { try Wire.encoder().encode($0) }
    }
    func cache(_ movie: Movie) throws {
        let movieId = movie.id
        if let existing = try context.fetch(FetchDescriptor<CachedMovie>(predicate: #Predicate { $0.id == movieId })).first {
            existing.data = try Wire.encoder().encode(movie)
            existing.expiresAt = .now.addingTimeInterval(86_400)
        } else { context.insert(try CachedMovie(movie: movie)) }
        try pruneMetadata()
    }
    func pruneMetadata(limit: Int = MetadataCachePolicy.nonDiaryLimit) throws {
        var protected = Set(try entries().filter { !$0.deleted }.map(\.movieId))
        for pendingRow in try pending() { protected.insert(try pendingRow.value().write.movieId) }
        for snapshot in try sharedWishlists() {
            protected.formUnion(snapshot.outbox.map(\.movieId))
        }
        protected.formUnion(try favoriteMovieIDs())
        let cached = try movies()
        let records = cached.map { MetadataCacheRecord(movieId: $0.id, expiresAt: $0.expiresAt) }
        let evictions = MetadataCachePolicy.evictionIDs(records: records, protectedMovieIDs: protected, limit: limit)
        for row in cached where evictions.contains(row.id) { context.delete(row) }
        try pruneMovieDetails()
    }
    func saveDraft(_ viewing: Viewing, movie: Movie, deleting: Bool = false) throws {
        do {
            let row = try entry(viewing.id)
            if let row { try row.set(viewing) } else { context.insert(try LocalEntry(viewing: viewing)) }
            try cache(movie)
            context.insert(try PendingWrite(mutation: Mutation(viewing: viewing, isDelete: deleting)))
            try context.save()
        } catch {
            context.rollback()
            throw error
        }
    }
    /// Saves every copy of one log (and tombstones for deselected circles) with their mutations in one transaction.
    func saveDrafts(_ drafts: [(viewing: Viewing, deleting: Bool)], movie: Movie) throws {
        do {
            for draft in drafts {
                if let row = try entry(draft.viewing.id) { try row.set(draft.viewing) }
                else { context.insert(try LocalEntry(viewing: draft.viewing)) }
                context.insert(try PendingWrite(mutation: Mutation(viewing: draft.viewing, isDelete: draft.deleting)))
            }
            try cache(movie)
            try context.save()
        } catch {
            context.rollback()
            throw error
        }
    }
    func clearFeed(for group: Group? = nil) throws {
        for row in try feed() where group.map({ row.matches($0, identityId: state.identityId) }) ?? true {
            context.delete(row)
        }
    }
    func clearPrivateData(preservingWishlist: Bool = false) throws {
        do {
            for row in try entries() { context.delete(row) }
            for row in try pending() { context.delete(row) }
            for row in try movies() { context.delete(row) }
            for row in try context.fetch(FetchDescriptor<CachedExtendedDetails>()) { context.delete(row) }
            try clearFeed()
            try clearSharedWishlist()
            if let recentSearchKey { defaults?.removeObject(forKey: recentSearchKey) }
            if !preservingWishlist {
                if let wishlistKey { defaults?.removeObject(forKey: wishlistKey) }
                transientWishlists.removeValue(forKey: state.identityId ?? "unscoped")
            }
            if let diarySortKey { defaults?.removeObject(forKey: diarySortKey) }
            transientSearchIDs = []
            if let favoritesKey { defaults?.removeObject(forKey: favoritesKey) }
            transientFavoriteMovieIDs = []
            transientDiarySort = .newestSeen
            state.identityId = nil; state.groupData = nil; state.cursor = nil
            try context.save()
        } catch { context.rollback(); throw error }
    }
}
