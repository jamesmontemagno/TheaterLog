import Foundation
import Testing
@testable import TheaterLogCore

@Suite("On-demand movie details cache")
struct MovieDetailsTests {
    private let now = Date(timeIntervalSince1970: 1_800_000_000)

    @Test func wireContractAndTrailerValidation() throws {
        let json = """
        {"movieId":42,"schemaVersion":1,"tagline":null,"originalTitle":"Original","originalLanguage":"en",
         "usCertification":"PG","directors":["Director"],"cast":[{"name":"Actor","character":"Lead","profilePath":null}],
         "youtubeTrailerKey":"abcdefghijk","fetchedAt":"2026-01-20T12:00:00+00:00"}
        """
        let details = try Wire.decoder().decode(MovieDetails.self, from: Data(json.utf8))
        #expect(details.movieId == 42)
        #expect(details.tagline == nil)
        #expect(details.cast.first?.character == "Lead")
        #expect(details.trailerURL?.absoluteString == "https://www.youtube.com/watch?v=abcdefghijk")
        #expect(try Wire.decoder().decode(MovieDetails.self, from: Wire.encoder().encode(details)) == details)
        for key in ["../bad/path", "abcdefghij/", "abcdefghij?", "https://evil", "", "abcdefghijk\n"] {
            #expect(MovieDetails(movieId: 42, youtubeTrailerKey: key).trailerURL == nil)
        }
    }

    @Test func freshnessBoundaryNegativeCachingAndSchemaVersion() {
        let details = MovieDetails(movieId: 42, fetchedAt: now)
        let entry = CachedMovieDetails(details: details)
        #expect(entry.isFresh(at: now.addingTimeInterval(MovieDetailsCachePolicy.lifetime - 1)))
        #expect(!entry.isFresh(at: now.addingTimeInterval(MovieDetailsCachePolicy.lifetime)))
        let unavailable = CachedMovieDetails(details: details, unavailableUntil: now.addingTimeInterval(10))
        #expect(unavailable.unavailable)
        #expect(unavailable.isFresh(at: now))
        #expect(!unavailable.isFresh(at: now.addingTimeInterval(10)))
        #expect(unavailable.details == details)
        #expect(!CachedMovieDetails(details: MovieDetails(movieId: 42, schemaVersion: 2, fetchedAt: now)).isFresh(at: now))
    }

    @Test func lastAccessPruningProtectsSavedMoviesAndBoundsOtherEntries() {
        let records = (1...205).map {
            MetadataCacheRecord(movieId: $0, expiresAt: now.addingTimeInterval(Double($0)))
        }

        @Test func hardRetentionRemovesOldMetadataEvenWhenUnavailable() {
            let details = MovieDetails(movieId: 42, fetchedAt: now)
            let entry = CachedMovieDetails(details: details)
            #expect(entry.retained(at: now.addingTimeInterval(MovieDetailsCachePolicy.retention - 1)) == entry)
            #expect(entry.retained(at: now.addingTimeInterval(MovieDetailsCachePolicy.retention)) == nil)
            let negative = CachedMovieDetails(details: details,
                unavailableUntil: now.addingTimeInterval(MovieDetailsCachePolicy.retention + 10))
            let retained = negative.retained(at: now.addingTimeInterval(MovieDetailsCachePolicy.retention))
            #expect(retained?.details == nil)
            #expect(retained?.unavailable == true)
        }
        let evicted = MovieDetailsCachePolicy.evictionIDs(records: records, protectedMovieIDs: [1, 2])
        #expect(evicted == [3, 4, 5])
        #expect(MovieDetailsCachePolicy.evictionIDs(records: records, protectedMovieIDs: [1, 2], limit: 0).count == 203)
    }
}
