import Foundation
import SwiftData
import Testing
import TheaterLogCore
@testable import TheaterLog

@Suite("Extended movie details persistence and demand loading") @MainActor
struct ExtendedMovieAppTests {
    private func makeModel(_ transport: ExtendedDetailsTransport) throws -> AppModel {
        let store = try LocalStore(inMemory: true)
        store.state.identityId = "viewer"
        try store.context.save()
        let api = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: transport)
        let model = AppModel(store: store, isolated: true, apiClient: api)
        model.isAuthenticated = true
        try model.reload()
        return model
    }

    @Test func basicMovieLookupNeverRequestsExtendedDetailsAndFreshCacheNeedsNoRequest() async throws {
        let transport = ExtendedDetailsTransport()
        let model = try makeModel(transport)
        _ = await model.movie(42)
        #expect(await transport.paths() == ["/api/v1/movies/42"])
        #expect(try model.cachedDetails(42) == nil)
        let loaded = try await model.extendedDetails(42)
        #expect(loaded.details?.cast.first?.name == "Actor")
        let reopened = try await model.extendedDetails(42)
        #expect(reopened == loaded)
        #expect(await transport.paths().filter { $0.hasSuffix("/details") }.count == 1)
        let otherContext = ModelContext(model.store.container)
        let rows = try otherContext.fetch(FetchDescriptor<CachedExtendedDetails>())
        #expect(rows.count == 1)
        #expect(try rows.first?.value() == loaded)
    }

    @Test func staleDataIsImmediatelyReadableAndRefreshFailureKeepsIt() async throws {
        let transport = ExtendedDetailsTransport(status: 503)
        let model = try makeModel(transport)
        let old = MovieDetails(movieId: 42, tagline: "Saved",
            fetchedAt: .now.addingTimeInterval(-31 * 86_400))
        try model.store.cacheMovieDetails(old, movieId: 42)
        #expect(try model.cachedDetails(42)?.details == old)
        do {
            _ = try await model.extendedDetails(42)
            Issue.record("Expected an unavailable server")
        } catch { #expect(error is APIError) }
        #expect(try model.cachedDetails(42)?.details == old)
        #expect(model.errorMessage == nil)
        await transport.setStatus(200)
        #expect(try await model.extendedDetails(42).isFresh())
    }

    @Test func unavailableHasNoAutomaticRetryAndPreservesSavedDetails() async throws {
        let transport = ExtendedDetailsTransport(status: 404)
        let model = try makeModel(transport)
        let old = MovieDetails(movieId: 42, tagline: "Saved",
            fetchedAt: .now.addingTimeInterval(-31 * 86_400))
        try model.store.cacheMovieDetails(old, movieId: 42)
        let missing = try await model.extendedDetails(42)
        #expect(missing.unavailable)
        #expect(missing.details == old)
        _ = try await model.extendedDetails(42)
        #expect(await transport.paths().count == 1)
    }

    @Test func previouslySavedWireDetailsKeepAnExactUnavailableDeadlineAfterUpdate() throws {
        let model = try makeModel(ExtendedDetailsTransport())
        let start = Date(timeIntervalSince1970: 1_800_000_000)
        let details = MovieDetails(movieId: 42, fetchedAt: start)
        let saved = CachedMovieDetails(details: details)
        let row = try CachedExtendedDetails(identityId: "viewer", movieId: 42, value: saved, now: start)
        row.data = try Wire.encoder().encode(saved)
        model.store.context.insert(row)
        try model.store.context.save()

        let missingAt = start.addingTimeInterval(MovieDetailsCachePolicy.retention - 0.000_25)
        let deadline = missingAt.addingTimeInterval(MovieDetailsCachePolicy.unavailableLifetime)
        try model.store.cacheMovieDetails(nil, movieId: 42, now: missingAt)
        let cached = try model.store.cachedMovieDetails(42, now: missingAt)
        #expect(cached == CachedMovieDetails(details: details, unavailableUntil: deadline))
        try model.store.pruneMovieDetails(now: start.addingTimeInterval(MovieDetailsCachePolicy.retention))
        #expect(try row.value() == CachedMovieDetails(details: nil, unavailableUntil: deadline))
    }

    @Test func concurrentCallersShareRequestAndChangedIdentityCannotReceiveResult() async throws {
        let transport = ExtendedDetailsTransport(held: true)
        let model = try makeModel(transport)
        let first = Task { try await model.extendedDetails(42) }
        await transport.waitForHeldRequest()
        let second = Task { try await model.extendedDetails(42) }
        await transport.releaseRequest()
        let firstResult = try await first.value
        let secondResult = try await second.value
        #expect(firstResult == secondResult)
        #expect(await transport.paths().count == 1)

        let delayedTransport = ExtendedDetailsTransport(held: true)
        let changed = try makeModel(delayedTransport)
        let delayed = Task { try await changed.extendedDetails(42) }
        await delayedTransport.waitForHeldRequest()
        try changed.store.clearPrivateData()
        changed.store.state.identityId = "another"
        try changed.store.context.save()
        await delayedTransport.releaseRequest()
        do {
            _ = try await delayed.value
            Issue.record("An old identity's response must be discarded")
        } catch { #expect(error is CancellationError) }
        #expect(try changed.cachedDetails(42) == nil)
        #expect(try changed.store.context.fetch(FetchDescriptor<CachedExtendedDetails>()).isEmpty)
    }

    @Test func retentionIdentityIsolationCleanupAndDemo() async throws {
        let model = try makeModel(ExtendedDetailsTransport())
        try model.store.setFavoriteMovieIDs([1])
        try model.store.setWishlistMovies([Movie(id: 2, title: "Saved")])
        let start = Date.now
        for id in 1...204 {
            try model.store.cacheMovieDetails(MovieDetails(movieId: id), movieId: id,
                now: start.addingTimeInterval(Double(id)))
        }
        #expect(try model.cachedDetails(1) != nil)
        #expect(try model.cachedDetails(2) != nil)
        #expect(try model.cachedDetails(3) == nil)
        model.store.state.identityId = "another"
        #expect(try model.cachedDetails(1) == nil)
        try model.store.clearPrivateData()
        #expect(try model.store.context.fetch(FetchDescriptor<CachedExtendedDetails>()).isEmpty)
        let demo = try AppModel.demo()
        await demo.start()
        #expect(try await demo.extendedDetails(DemoCatalog.movies[0].id).details?.cast.isEmpty == false)
    }

    @Test func protectedMoviesStillExpireAtTheTermsRetentionLimitWithoutNetwork() async throws {
        let transport = ExtendedDetailsTransport()
        let model = try makeModel(transport)
        let start = Date(timeIntervalSince1970: 1_800_000_000.123_75)
        let details = MovieDetails(movieId: 42, fetchedAt: start)
        try model.store.setFavoriteMovieIDs([42])
        try model.store.cacheMovieDetails(details, movieId: 42, now: start)
        #expect(try model.store.cachedMovieDetails(42,
            now: start.addingTimeInterval(MovieDetailsCachePolicy.retention - 1))?.details == details)
        try model.store.pruneMovieDetails(now: start.addingTimeInterval(MovieDetailsCachePolicy.retention))
        try model.store.context.save()
        #expect(try model.store.context.fetch(FetchDescriptor<CachedExtendedDetails>()).isEmpty)
        #expect(try model.cachedDetails(42) == nil)
        #expect(await transport.paths().isEmpty)
        #expect(try model.store.favoriteMovieIDs() == [42])
    }
}

private actor ExtendedDetailsTransport: HTTPTransport {
    private var status: Int
    private let held: Bool
    private var requestedPaths: [String] = []
    private var gate: CheckedContinuation<Void, Never>?
    private var observer: CheckedContinuation<Void, Never>?
    init(status: Int = 200, held: Bool = false) { self.status = status; self.held = held }
    func paths() -> [String] { requestedPaths }
    func setStatus(_ status: Int) { self.status = status }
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
        let response = try #require(HTTPURLResponse(url: url, statusCode: status, httpVersion: nil, headerFields: nil))
        if status != 200 { return (Data(#"{"code":"unavailable","message":"Unavailable"}"#.utf8), response) }
        if url.path.hasSuffix("/details") {
            return (try Wire.encoder().encode(MovieDetails(movieId: 42, tagline: "Fresh",
                cast: [MovieCast(name: "Actor", character: "Character")])), response)
        }
        return (try Wire.encoder().encode(Movie(id: 42, title: "Basic", genres: ["Drama"])), response)
    }
}
