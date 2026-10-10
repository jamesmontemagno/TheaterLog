import Foundation

public struct MetadataCacheRecord: Sendable {
    public let movieId: Int
    public let expiresAt: Date
    public init(movieId: Int, expiresAt: Date) {
        self.movieId = movieId; self.expiresAt = expiresAt
    }
}

public enum MetadataCachePolicy {
    public static let nonDiaryLimit = 200

    public static func evictionIDs(
        records: [MetadataCacheRecord], protectedMovieIDs: Set<Int>, limit: Int = nonDiaryLimit
    ) -> Set<Int> {
        let candidates = records.filter { !protectedMovieIDs.contains($0.movieId) }.sorted {
            $0.expiresAt == $1.expiresAt ? $0.movieId < $1.movieId : $0.expiresAt > $1.expiresAt
        }
        return Set(candidates.dropFirst(max(0, limit)).map(\.movieId))
    }
}
