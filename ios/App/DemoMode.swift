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
        try store.setGroup(DemoCatalog.group)
        try store.setFavoriteMovieIDs([329865, 129])
        for movie in DemoCatalog.movies { try store.cache(movie) }
        for viewing in DemoCatalog.viewings() {
            let row = try LocalEntry(viewing: viewing)
            row.server = try Wire.encoder().encode(viewing)
            store.context.insert(row)
        }
        for item in DemoCatalog.friendFeed() {
            store.context.insert(try CachedFeed(item: item, group: DemoCatalog.group))
        }
        try rebuildOwnFeed(store)
        try store.context.save()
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
            guard !viewing.deleted, viewing.groupId == DemoCatalog.group.id,
                  viewing.membershipId == DemoCatalog.group.membershipId,
                  let movie = movies[viewing.movieId] else { continue }
            let item = DemoCatalog.feedItem(for: viewing, movie: movie)
            store.context.insert(try CachedFeed(item: item, group: DemoCatalog.group))
        }
    }
}

struct DemoTransport: HTTPTransport {
    func data(for request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        throw APIError(status: 0, code: "demo_mode", message: "Network requests are disabled in demo mode.")
    }
}
