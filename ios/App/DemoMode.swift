import Foundation
import TheaterLogCore

enum AppConfiguration {
    // Enable for a local-only demo; leave disabled in production builds.
    static let demoMode = false
}

@MainActor enum DemoStore {
    static func seed(_ store: LocalStore) throws {
        try store.clearPrivateData()
        store.state.identityId = DemoCatalog.identityId
        try store.setDirectory(DemoCatalog.directory)
        try store.setFavoriteMovieIDs([329865, 129])
        for movie in DemoCatalog.movies { try store.cache(movie) }
        for viewing in DemoCatalog.viewings() {
            let row = try LocalEntry(viewing: viewing)
            row.server = try Wire.encoder().encode(viewing)
            store.context.insert(row)
        }
        for item in DemoCatalog.friendFeed() {
            store.context.insert(try CachedFeed(item: item, group: DemoCatalog.group, identityId: DemoCatalog.identityId))
        }
        let family = DemoCatalog.family
        store.context.insert(try CachedFeed(item: DemoCatalog.familyVisit, group: family, identityId: DemoCatalog.identityId))
        var snapshot = SharedWishlist(scope: WishlistScope(identityId: DemoCatalog.identityId, group: family))
        snapshot.apply(WishlistPage(items: [WishlistItem(movie: DemoCatalog.movies[5], members: [family.members[0]])]),
                       replacing: true)
        for movie in DemoCatalog.movies {
            snapshot.remember(WishlistState(movieId: movie.id, membershipId: family.membershipId, shared: false))
        }
        try store.saveSharedWishlist(snapshot)
        try seedWishlist(store)
        for movie in DemoCatalog.movies {
            try store.cacheMovieDetails(MovieDetails(movieId: movie.id, tagline: "A story worth sharing.",
                originalTitle: movie.title, originalLanguage: "en", usCertification: "PG-13",
                directors: ["Sample director"], cast: [MovieCast(name: "Sample actor", character: "Lead character")]),
                movieId: movie.id)
        }
        try rebuildOwnFeed(store)
        try store.context.save()
    }

    static func seedWishlist(_ store: LocalStore, fixture: String? = nil) throws {
        var snapshot = SharedWishlist(scope: WishlistScope(identityId: DemoCatalog.identityId, group: DemoCatalog.group))
        if fixture != "empty" {
            snapshot.apply(WishlistPage(items: [
                WishlistItem(movie: DemoCatalog.movies[0], members: Array(DemoCatalog.group.members.dropFirst())),
                WishlistItem(movie: DemoCatalog.movies[1], members: Array(DemoCatalog.group.members.prefix(2)))
            ]), replacing: true)
        } else {
            snapshot.apply(WishlistPage(items: []), replacing: true)
        }
        for movie in DemoCatalog.movies {
            snapshot.remember(WishlistState(movieId: movie.id, membershipId: DemoCatalog.group.membershipId,
                shared: movie.id == DemoCatalog.movies[1].id && fixture != "empty", version: nil))
        }
        if fixture == "pending" || fixture == "failed" {
            var intent = WishlistIntent(movieId: DemoCatalog.movies[0].id, shared: true)
            if fixture == "failed" { intent.failed("Couldn't connect. Your movie has not been shared.", retryable: false) }
            snapshot.outbox.append(intent)
        }
        try store.saveSharedWishlist(snapshot)
    }

    static func save(_ viewing: Viewing, movie: Movie, in store: LocalStore) throws {
        do {
            var saved = viewing
            saved.version = "demo-\(UUID().uuidString)"
            saved.updatedAt = .now
            if let row = try store.entry(saved.id) {
                try row.set(saved)
                row.server = try Wire.encoder().encode(saved)
            } else {
                let row = try LocalEntry(viewing: saved)
                row.server = try Wire.encoder().encode(saved)
                store.context.insert(row)
            }
            try store.cache(movie)
            try rebuildOwnFeed(store)
            try store.context.save()
        } catch {
            store.context.rollback()
            throw error
        }
    }

    private static func rebuildOwnFeed(_ store: LocalStore) throws {
        for row in try store.feed() {
            if try row.value().identityId == DemoCatalog.identityId { store.context.delete(row) }
        }
        let movies = try Dictionary(uniqueKeysWithValues: store.movies().map { ($0.id, try $0.value()) })
        for row in try store.entries() {
            let viewing = try row.value()
            guard !viewing.deleted, let group = DemoCatalog.directory.audience(of: viewing),
                  let movie = movies[viewing.movieId] else { continue }
            var item = DemoCatalog.feedItem(for: viewing, movie: movie)
            item.displayName = group.members.first { $0.id == DemoCatalog.identityId }?.displayName ?? "You"
            store.context.insert(try CachedFeed(item: item, group: group, identityId: DemoCatalog.identityId))
        }
    }
}

struct DemoTransport: HTTPTransport {
    func data(for request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        throw APIError(status: 0, code: "demo_mode", message: "Network requests are disabled in demo mode.")
    }
}
