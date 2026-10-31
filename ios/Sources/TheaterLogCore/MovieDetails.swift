import Foundation

public struct MovieCast: Codable, Sendable, Equatable {
    public let name: String
    public let character: String?
    public let profilePath: String?
    public init(name: String, character: String? = nil, profilePath: String? = nil) {
        self.name = name; self.character = character; self.profilePath = profilePath
    }
}

public struct MovieDetails: Codable, Sendable, Equatable {
    public let movieId: Int
    public let schemaVersion: Int
    public let tagline: String?
    public let originalTitle: String?
    public let originalLanguage: String?
    public let usCertification: String?
    public let directors: [String]
    public let cast: [MovieCast]
    public let youtubeTrailerKey: String?
    public let fetchedAt: Date

    public init(movieId: Int, schemaVersion: Int = 1, tagline: String? = nil,
                originalTitle: String? = nil, originalLanguage: String? = nil,
                usCertification: String? = nil, directors: [String] = [], cast: [MovieCast] = [],
                youtubeTrailerKey: String? = nil, fetchedAt: Date = .now) {
        self.movieId = movieId; self.schemaVersion = schemaVersion; self.tagline = tagline
        self.originalTitle = originalTitle; self.originalLanguage = originalLanguage
        self.usCertification = usCertification; self.directors = directors; self.cast = cast
        self.youtubeTrailerKey = youtubeTrailerKey; self.fetchedAt = fetchedAt
    }

    public var trailerURL: URL? {
        guard let key = youtubeTrailerKey, key.utf8.count == 11,
              key.utf8.allSatisfy({ (65...90).contains($0) || (97...122).contains($0) ||
                  (48...57).contains($0) || $0 == 45 || $0 == 95 }) else { return nil }
        return URL(string: "https://www.youtube.com/watch?v=\(key)")
    }
}

public struct CachedMovieDetails: Codable, Sendable, Equatable {
    public let details: MovieDetails?
    public let unavailableUntil: Date?
    public init(details: MovieDetails?, unavailableUntil: Date? = nil) {
        self.details = details; self.unavailableUntil = unavailableUntil
    }
    public var unavailable: Bool { unavailableUntil != nil }
    public func retained(at now: Date = .now) -> CachedMovieDetails? {
        guard let details,
              details.fetchedAt.addingTimeInterval(MovieDetailsCachePolicy.retention) <= now else { return self }
        if let unavailableUntil, unavailableUntil > now {
            return CachedMovieDetails(details: nil, unavailableUntil: unavailableUntil)
        }
        return nil
    }
    public func isFresh(at now: Date = .now) -> Bool {
        if let unavailableUntil { return unavailableUntil > now }
        guard let details, details.schemaVersion == 1 else { return false }
        return details.fetchedAt.addingTimeInterval(MovieDetailsCachePolicy.lifetime) > now
    }
}

public enum MovieDetailsCachePolicy {
    public static let lifetime: TimeInterval = 30 * 86_400
    public static let retention: TimeInterval = 180 * 86_400
    public static let unavailableLifetime: TimeInterval = 86_400
    public static let nonSavedLimit = 200

    public static func evictionIDs(records: [MetadataCacheRecord], protectedMovieIDs: Set<Int>,
                                   limit: Int = nonSavedLimit) -> Set<Int> {
        // The shared sorting policy uses the supplied timestamp; here it represents last access.
        MetadataCachePolicy.evictionIDs(records: records, protectedMovieIDs: protectedMovieIDs, limit: limit)
    }
}
