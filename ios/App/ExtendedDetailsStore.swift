import Foundation
import SwiftData
import TheaterLogCore

extension LocalStore {
    func cachedMovieDetails(_ movieId: Int, now: Date = .now) throws -> CachedMovieDetails? {
        guard let identityId = state.identityId else { return nil }
        let key = "\(identityId)/\(movieId)"
        guard let row = try context.fetch(FetchDescriptor<CachedExtendedDetails>(
            predicate: #Predicate { $0.key == key })).first, row.schemaVersion == 1 else { return nil }
        guard let value = try row.value().retained(at: now) else {
            context.delete(row)
            try context.save()
            return nil
        }
        row.data = try CachedExtendedDetails.encode(value)
        row.lastAccessAt = now
        try context.save()
        return value
    }

    func cacheMovieDetails(_ details: MovieDetails?, movieId: Int, now: Date = .now) throws {
        guard let identityId = state.identityId else {
            throw APIError(status: 401, code: "identity_required", message: "Recover your identity to load movie details.")
        }
        if let details, details.movieId != movieId || details.schemaVersion != 1 {
            throw APIError(status: 503, code: "invalid_details", message: "Movie details have an unsupported version or movie ID.")
        }
        do {
            let key = "\(identityId)/\(movieId)"
            let row = try context.fetch(FetchDescriptor<CachedExtendedDetails>(predicate: #Predicate { $0.key == key })).first
            let previous = try row?.value()
            let value = CachedMovieDetails(details: details ?? previous?.details,
                unavailableUntil: details == nil ? now.addingTimeInterval(MovieDetailsCachePolicy.unavailableLifetime) : nil)
            if let row {
                row.data = try CachedExtendedDetails.encode(value)
                row.schemaVersion = 1; row.lastAccessAt = now
            } else {
                context.insert(try CachedExtendedDetails(identityId: identityId, movieId: movieId, value: value, now: now))
            }
            try pruneMovieDetails(now: now)
            try context.save()
        } catch { context.rollback(); throw error }
    }

    func pruneMovieDetails(limit: Int = MovieDetailsCachePolicy.nonSavedLimit, now: Date = .now) throws {
        guard let identityId = state.identityId else { return }
        var protected = Set(try entries().filter { !$0.deleted }.map(\.movieId))
        for row in try pending() { protected.insert(try row.value().write.movieId) }
        protected.formUnion(try favoriteMovieIDs())
        protected.formUnion(try wishlistMovies().map(\.id))
        let cached = try context.fetch(FetchDescriptor<CachedExtendedDetails>(
            predicate: #Predicate { $0.identityId == identityId }))
        var rows: [CachedExtendedDetails] = []
        for row in cached {
            let previous = try row.value()
            guard let value = previous.retained(at: now) else {
                context.delete(row)
                continue
            }
            if value != previous { row.data = try CachedExtendedDetails.encode(value) }
            rows.append(row)
        }
        let records = rows.map { MetadataCacheRecord(movieId: $0.movieId, expiresAt: $0.lastAccessAt) }
        let evictions = MovieDetailsCachePolicy.evictionIDs(records: records, protectedMovieIDs: protected, limit: limit)
        for row in rows where evictions.contains(row.movieId) { context.delete(row) }
    }
}
