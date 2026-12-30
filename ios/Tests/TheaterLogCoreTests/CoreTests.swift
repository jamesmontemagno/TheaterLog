import Foundation
import Testing
@testable import TheaterLogCore
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

@Suite("Background sync failure classification")
struct SyncFailurePolicyTests {
    @Test(arguments: [
        URLError.Code.timedOut, .cannotFindHost, .cannotConnectToHost, .networkConnectionLost,
        .dnsLookupFailed, .notConnectedToInternet, .internationalRoamingOff, .callIsActive, .dataNotAllowed
    ])
    func interruptedConnectionsAreRetryable(_ code: URLError.Code) {
        #expect(SyncFailurePolicy.isTransient(URLError(code)))
    }

    @Test(arguments: [429, 500, 502, 503])
    func serverFailuresAreRetryable(_ status: Int) {
        #expect(SyncFailurePolicy.isTransient(APIError(status: status, code: "retry", message: "Try again.")))
    }

    @Test(arguments: [400, 401, 403, 404, 409, 422])
    func permanentAndAuthenticationErrorsAreNotConnectivityFailures(_ status: Int) {
        #expect(!SyncFailurePolicy.isTransient(APIError(status: status, code: "failure", message: "Rejected.")))
    }

    @Test func cancellationAndSecurityFailuresAreNotRetriedAsDisconnections() {
        #expect(!SyncFailurePolicy.isTransient(CancellationError()))
        #expect(!SyncFailurePolicy.isTransient(URLError(.cancelled)))
        #expect(!SyncFailurePolicy.isTransient(URLError(.serverCertificateUntrusted)))
        #expect(!SyncFailurePolicy.isTransient(URLError(.badURL)))
        #expect(!SyncFailurePolicy.isTransient(ConfigurationError.missingAPI))
    }
}

@Suite("Wishlist crew viewing summaries")
struct CrewViewingSummaryTests {
    private let me = Member(identityId: "me", displayName: "Me")
    private let friend = Member(identityId: "friend", displayName: "Friend")
    private let other = Member(identityId: "other", displayName: "Other")
    private var group: Group {
        Group(id: "circle", name: "Crew", ownerId: "me", joinCode: nil, membershipId: "membership",
              members: [me, friend, other])
    }
    private func summary(_ seen: [Member]) -> CrewViewingSummary {
        CrewViewingSummary(stats: MovieStats(averageRating: nil, seen: seen, notSeen: [], reviews: []),
                           identityId: "me", group: group)
    }

    @Test func zeroViewersAndSelfOnlyDoNotShowPositiveIndicator() {
        #expect(summary([]).label == nil)
        #expect(summary([me]).viewers.isEmpty)
        #expect(summary([me]).accessibilityLabel == nil)
    }

    @Test func countsActualOtherMembersOnceWithoutNeedingFeedOrReviewItems() {
        let value = summary([me, friend, friend, other, Member(identityId: "outsider", displayName: "Outside")])
        #expect(value.viewers.map(\.identityId) == ["friend", "other"])
        #expect(value.label == "Seen by 2 crew members")
        #expect(value.accessibilityLabel == "Seen by 2 crew members: Friend, Other")
        #expect(summary([friend]).label == "Seen by 1 crew member")
    }

    @Test func circleSummaryIncludesCurrentViewerAndUsesYouInAccessibleAttribution() {
        let value = CrewViewingSummary(
            stats: MovieStats(averageRating: nil, seen: [me, friend], notSeen: [], reviews: []),
            identityId: "me", group: group, includeCurrentUser: true)
        #expect(value.viewers.map(\.identityId) == ["me", "friend"])
        #expect(value.label == "Seen by 2 crew members")
        #expect(value.accessibilityLabel == "Seen by 2 crew members: You, Friend")
    }

    @Test func refreshedStatisticsRemoveDeletedViewings() {
        #expect(summary([friend]).label != nil)
        #expect(summary([]).label == nil)
    }

    @Test func cachedSummaryCannotCrossIdentityCircleMembershipOrRosterBoundaries() {
        let value = summary([friend])
        #expect(value.isCurrent(identityId: "me", group: group))
        #expect(!value.isCurrent(identityId: "another-identity", group: group))
        #expect(!value.isCurrent(identityId: nil, group: group))
        #expect(!value.isCurrent(identityId: "me", group: nil))
        var changed = group
        changed.membershipId = "rejoined"
        #expect(!value.isCurrent(identityId: "me", group: changed))
        changed = group
        changed.id = "another-circle"
        #expect(!value.isCurrent(identityId: "me", group: changed))
        changed = group
        changed.members.removeAll { $0.identityId == friend.identityId }
        #expect(!value.isCurrent(identityId: "me", group: changed))
        changed = group
        changed.members.reverse()
        #expect(value.isCurrent(identityId: "me", group: changed))
    }
}

@Suite("Wire contract")
struct WireTests {
    @Test(arguments: ["2026-01-02T15:04:05Z", "2026-01-02T15:04:05.123Z"])
    func acceptsUTCDateVariants(_ date: String) throws {
        let json = """
        {"id":"visit","movieId":1,"seenDate":"\(date)","ratingHalfStars":9,"reaction":"amazing",
        "review":null,"location":null,"groupId":null,"membershipId":null,"version":"opaque",
        "updatedAt":"\(date)","deleted":false}
        """
        let value = try Wire.decoder().decode(Viewing.self, from: Data(json.utf8))
        #expect(value.id == "visit")
        #expect(value.ratingHalfStars == 9)
        #expect(value.reaction == .amazing)
        #expect(try Wire.decoder().decode(Viewing.self, from: Wire.encoder().encode(value)) == value)
    }

    @Test func writesExplicitNullsForClearedFields() throws {
        let write = ViewingWrite(viewing: Viewing(movieId: 1), mutationId: "stable")
        let object = try #require(JSONSerialization.jsonObject(with: Wire.encoder().encode(write)) as? [String: Any])
        for field in ["ratingHalfStars", "reaction", "review", "location", "groupId", "membershipId", "expectedVersion"] {
            #expect(object[field] is NSNull, "Missing explicit null for \(field)")
        }
        #expect(object["mutationId"] as? String == "stable")
        let deleted = try #require(JSONSerialization.jsonObject(with: Wire.encoder().encode(DeleteWrite(expectedVersion: nil, mutationId: "delete"))) as? [String: Any])
        #expect(deleted["expectedVersion"] is NSNull)
    }

    @Test func movieNullsAndAttributionArtwork() throws {
        let json = #"{"id":7,"title":"A Film","overview":"A story","releaseDate":null,"posterPath":null,"backdropPath":null}"#
        let movie = try Wire.decoder().decode(Movie.self, from: Data(json.utf8))
        #expect(movie.year == "—")
        #expect(!movie.hasMovieDetails)
        #expect(movie.formattedRuntime == nil)
        #expect(movie.artworkURL() == nil)
        #expect(Movie(id: 8, title: "X", posterPath: "/poster.jpg").artworkURL()?.host == "image.tmdb.org")
        #expect(Movie(id: 8, title: "X", posterPath: "/fictional/tideglass.webp").artworkURL()?.absoluteString
                == "https://theaterlog.app/images/fictional/tideglass.webp")
        #expect(Movie(id: 8, title: "X", posterPath: "/../../secret").artworkURL() == nil)
    }

    @Test func movieDetailsDecodeAndFormatRuntimeAndGenres() throws {
        let json = #"{"id":7,"title":"A Film","overview":"","releaseDate":"2016-11-10","posterPath":null,"backdropPath":null,"runtime":116,"genres":["Drama","Science Fiction"]}"#
        let movie = try Wire.decoder().decode(Movie.self, from: Data(json.utf8))
        #expect(movie.hasMovieDetails)
        #expect(movie.formattedRuntime == "1 hr 56 min")
        #expect(movie.genres == ["Drama", "Science Fiction"])
        #expect(Movie(id: 8, title: "Short", runtime: 45).formattedRuntime == "45 min")
        #expect(Movie(id: 9, title: "Exact hours", runtime: 120).formattedRuntime == "2 hr")
        let noGenres = try Wire.decoder().decode(
            Movie.self,
            from: Data(#"{"id":10,"title":"No genres","overview":"","releaseDate":null,"posterPath":null,"backdropPath":null,"runtime":null,"genres":[]}"#.utf8)
        )
        #expect(noGenres.hasMovieDetails)
    }

    @Test func currentAndUpcomingMoviesIncludeThePriorTwoWeeks() throws {
        let timeZone = try #require(TimeZone(secondsFromGMT: 0))
        let today = try #require(ISO8601DateFormatter().date(from: "2026-10-10T12:00:00Z"))
        let movies = [
            Movie(id: 1, title: "Before the cutoff", releaseDate: "2026-09-25"),
            Movie(id: 2, title: "Cutoff day", releaseDate: "2026-09-26"),
            Movie(id: 3, title: "Yesterday", releaseDate: "2026-10-09"),
            Movie(id: 4, title: "Today", releaseDate: "2026-10-10"),
            Movie(id: 5, title: "Tomorrow", releaseDate: "2026-10-11"),
            Movie(id: 6, title: "Unknown"),
            Movie(id: 7, title: "Invalid", releaseDate: "2026-02-30")
        ]
        #expect(MovieReleaseDate.filterCurrentAndUpcoming(movies, asOf: today, timeZone: timeZone).map(\.id) == [2, 3, 4, 5])
    }

    @Test func statsUseActualStarsAndGroupMembershipIncarnation() throws {
        let stats = try Wire.decoder().decode(MovieStats.self, from: Data(#"{"averageRating":4.5,"seen":[{"identityId":"a","displayName":"A"}],"notSeen":[],"reviews":[]}"#.utf8))
        #expect(stats.averageRating == 4.5)
        let group = try Wire.decoder().decode(Group.self, from: Data(#"{"id":"g","name":"Friends","ownerId":"a","joinCode":null,"membershipId":"new-membership","members":[]}"#.utf8))
        #expect(group.membershipId == "new-membership")
        let mutation = Mutation(viewing: Viewing(movieId: 1, groupId: "g", membershipId: "old-membership"))
        #expect(!mutation.shares(with: group))
        #expect(!mutation.shares(with: nil))
        #expect(Mutation(viewing: Viewing(movieId: 1)).shares(with: nil))
    }
    @Test func groupAccessSignatureInvalidatesRosterButNotMemberOrdering() throws {
        let json = #"{"id":"g","name":"Circle","ownerId":"a","joinCode":null,"membershipId":"m","members":[{"identityId":"a","displayName":"A"},{"identityId":"b","displayName":"B"}]}"#
        let group = try Wire.decoder().decode(Group.self, from: Data(json.utf8))
        var reordered = group
        reordered.members.reverse()
        #expect(GroupAccessSignature(group) == GroupAccessSignature(reordered))
        var removed = group
        removed.members.removeLast()
        #expect(GroupAccessSignature(group) != GroupAccessSignature(removed))
        var renamed = group
        renamed.members[0].displayName = "New name"
        #expect(GroupAccessSignature(group) != GroupAccessSignature(renamed))
        #expect(GroupAccessSignature(group) != GroupAccessSignature(nil))
    }
}

@Suite("Diary and durable mutation rules")
struct DiaryTests {
    @Test(arguments: ["Netflix", "Blu-ray/DVD", "Grandma's projector"])
    func homeDetailsRoundTripAsHomeLocations(_ detail: String) {
        let location = ViewingLocation.homeLocation("  \(detail) ")
        #expect(location == "At home · \(detail)")
        #expect(ViewingLocation.isHome(location))
        #expect(ViewingLocation.homeDetail(location) == detail)
        #expect(!ViewingLocation.isHome(detail))
    }

    @Test func blankHomeDetailIsPlainHome() {
        #expect(ViewingLocation.homeLocation("  ") == ViewingLocation.home)
        #expect(ViewingLocation.homeDetail(ViewingLocation.home) == nil)
        #expect(ViewingLocation.homeDetail("at home · ") == nil)
        #expect(ViewingLocation.homeDetail("AT HOME · TV") == "TV")
    }

    @Test(arguments: [
        ("  " + String(repeating: "🍿", count: 75) + "\n", true),
        (String(repeating: "🍿", count: 75) + "a", false),
        (String(repeating: "🍿", count: 76), false)
    ])
    func homeDetailLimitMeasuresTrimmedStoredLocation(_ detail: String, _ accepted: Bool) {
        #expect(ViewingLocation.isHomeDetailWithinLimit(detail) == accepted)
    }

    @Test func diarySortsAllVisitsWithUnratedLastAndDeterministicTies() {
        func visit(_ id: String, _ day: Double, _ rating: Int?, deleted: Bool = false) -> Viewing {
            Viewing(id: id, movieId: 1, seenDate: Date(timeIntervalSince1970: day * 86_400),
                    ratingHalfStars: rating, deleted: deleted)
        }
        let entries = [
            visit("unrated", 6, nil), visit("low", 1, 1), visit("high-old", 0, 10),
            visit("b", 3, 10), visit("a", 3, 10), visit("zero", 5, 0), visit("invalid", 4, 11),
            visit("deleted", 7, 10, deleted: true)
        ]
        #expect(DiarySort.newestSeen.sorted(entries).map(\.id) == ["unrated", "zero", "invalid", "a", "b", "low", "high-old"])
        #expect(DiarySort.oldestSeen.sorted(entries).map(\.id) == ["high-old", "low", "a", "b", "invalid", "zero", "unrated"])
        #expect(DiarySort.highestRating.sorted(entries).map(\.id) == ["a", "b", "high-old", "low", "unrated", "zero", "invalid"])
        #expect(DiarySort.lowestRating.sorted(entries).map(\.id) == ["low", "a", "b", "high-old", "unrated", "zero", "invalid"])
        #expect(entries[0].id == "unrated")
        #expect(DiarySort.newestSeen.groupsByYear)
        #expect(DiarySort.oldestSeen.groupsByYear)
        #expect(!DiarySort.highestRating.groupsByYear)
        #expect(!DiarySort.lowestRating.groupsByYear)
        for sort in DiarySort.allCases {
            #expect(sort.sorted([]).isEmpty)
            #expect(sort.sorted([visit("deleted", 7, 10, deleted: true)]).isEmpty)
        }
    }

    @Test(arguments: Array(1...10)) func halfStars(_ value: Int) {
        #expect(DiaryMath.stars(value) == Double(value) / 2)
    }
    @Test func invalidRatings() {
        #expect(DiaryMath.stars(nil) == nil)
        #expect(DiaryMath.stars(0) == nil)
        #expect(DiaryMath.stars(11) == nil)
    }
    @Test func repeatVisitsHaveDifferentIDsAndUniqueCounts() {
        let one = Viewing(movieId: 1)
        let two = Viewing(movieId: 1)
        let deleted = Viewing(movieId: 2, deleted: true)
        #expect(one.id != two.id)
        let counts = DiaryMath.counts([one, two, deleted])
        #expect(counts.visits == 2)
        #expect(counts.movies == 1)
    }
    @Test func diarySortKeepsFavoritesAndRatingsAtMovieAndVisitScopes() {
        let entries = [
            Viewing(id: "a", movieId: 1, seenDate: Date(timeIntervalSince1970: 20), ratingHalfStars: 8),
            Viewing(id: "b", movieId: 2, seenDate: Date(timeIntervalSince1970: 30), ratingHalfStars: 6),
            Viewing(id: "c", movieId: 2, seenDate: Date(timeIntervalSince1970: 10), ratingHalfStars: 10),
            Viewing(id: "d", movieId: 3, seenDate: Date(timeIntervalSince1970: 40))
        ]
        let favorites: Set<Int> = [2]
        #expect(DiarySort.favorites.sorted(entries, favoriteMovieIDs: favorites).map(\.id) == ["b", "c", "d", "a"])
        #expect(DiarySort.highestRating.sorted(entries).map(\.id) == ["c", "a", "b", "d"])
        #expect(DiarySort.newestSeen.sorted(entries).map(\.id) == ["d", "b", "a", "c"])
        #expect(DiarySort.favorites.sorted(entries).map(\.id) == ["d", "b", "a", "c"])
        #expect(DiarySort.favorites.groupsByYear)
    }
    @Test func favoritesListIsUniqueMoviesIncludingUnloggedAndUncached() {
        let cache = [5: Movie(id: 5, title: "beta"), 9: Movie(id: 9, title: "Alpha"), 1: Movie(id: 1, title: "Not favorited")]
        let movies = FavoriteMovies.movies(ids: [5, 9, 77], cache: cache)
        #expect(movies.map(\.id) == [9, 5, 77])
        #expect(movies.last?.title == "Movie #77")
        #expect(FavoriteMovies.movies(ids: [], cache: cache).isEmpty)
    }
    @Test func durableRetryPreservesMutationPayload() throws {
        var mutation = Mutation(viewing: Viewing(movieId: 1, review: "Keep me"))
        mutation.prepare(serverVersion: nil)
        let original = mutation.write
        mutation.retry(now: Date(timeIntervalSince1970: 0))
        let restored = try Wire.decoder().decode(Mutation.self, from: Wire.encoder().encode(mutation))
        #expect(try Wire.encoder().encode(restored.write) == Wire.encoder().encode(original))
        #expect(restored.id == original.mutationId)
        #expect(restored.attempts == 1)
        var retry = restored
        retry.prepare(serverVersion: "another-device")
        #expect(try Wire.encoder().encode(retry.write) == Wire.encoder().encode(original))
    }
    @Test func preserveExpectedVersionToExposeConflict() {
        var mutation = Mutation(viewing: Viewing(movieId: 1, version: "original"))
        mutation.prepare(serverVersion: "changed-remotely")
        #expect(mutation.write.expectedVersion == "original")
        mutation.conflict("Changed elsewhere")
        #expect(mutation.status == .conflict)
        #expect(mutation.error == "Changed elsewhere")
    }
    @Test func retryBackoffIsBounded() {
        #expect(Mutation.retryDelay(attempt: 1) == 2)
        #expect(Mutation.retryDelay(attempt: 2) == 4)
        #expect(Mutation.retryDelay(attempt: 10_000) <= 300)
    }
    @Test func preparedAbsentDraftCanResolveAfterConfirmedPull() {
        var mutation = Mutation(viewing: Viewing(movieId: 1, groupId: "old", membershipId: "old-membership"))
        #expect(mutation.canResolveWithoutRemote(confirmedAbsent: false))
        mutation.prepare(serverVersion: nil)
        mutation.status = .blocked
        #expect(!mutation.canResolveWithoutRemote(confirmedAbsent: false))
        #expect(mutation.canResolveWithoutRemote(confirmedAbsent: true))
    }
    @Test func metadataHydrationIncludesRecoveredPrivateVisits() {
        let entries = [
            Viewing(movieId: 1), Viewing(movieId: 2), Viewing(movieId: 1),
            Viewing(movieId: 3, deleted: true), Viewing(movieId: 4)
        ]
        #expect(MetadataHydration.neededMovieIDs(entries: entries, freshMovieIDs: [4]) == [1, 2])
        #expect(MetadataHydration.concurrencyLimit == 3)
    }
    @Test func metadataCacheCapsNonDiaryMoviesWithoutEvictingOwnedTitles() {
        let old = Date(timeIntervalSince1970: 0)
        let fresh = Date(timeIntervalSince1970: 100)
        let records = [
            MetadataCacheRecord(movieId: 1, expiresAt: old),
            MetadataCacheRecord(movieId: 2, expiresAt: old),
            MetadataCacheRecord(movieId: 3, expiresAt: fresh),
            MetadataCacheRecord(movieId: 4, expiresAt: fresh)
        ]
        #expect(MetadataCachePolicy.evictionIDs(records: records, protectedMovieIDs: [1], limit: 2) == [2])
        #expect(MetadataCachePolicy.evictionIDs(records: records, protectedMovieIDs: [1], limit: 1) == [2, 4])
        #expect(MetadataCachePolicy.evictionIDs(records: records, protectedMovieIDs: [1, 2, 3, 4], limit: 0).isEmpty)
        #expect(MetadataCachePolicy.nonDiaryLimit == 200)
    }
    @Test func tombstonesCannotResurrectPendingOrDeletedEntries() {
        let local = Viewing(id: "one", movieId: 1)
        var remote = local
        remote.deleted = true
        #expect(MergePolicy.shouldApply(remote: remote, local: local, hasPending: true))
        #expect(!MergePolicy.shouldApply(remote: local, local: remote, hasPending: false))
        #expect(!MergePolicy.shouldApply(remote: local, local: local, hasPending: true))
        #expect(MergePolicy.shouldApply(remote: local, local: local, hasPending: false))
    }
}

actor StubTransport: HTTPTransport {
    let status: Int
    let response: Data
    var requests: [URLRequest] = []
    init(status: Int = 200, response: String) { self.status = status; self.response = Data(response.utf8) }
    func data(for request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        requests.append(request)
        return (response, HTTPURLResponse(url: request.url!, statusCode: status, httpVersion: nil, headerFields: nil)!)
    }
    func last() -> URLRequest? { requests.last }
}

@Suite("Authenticated networking")
struct NetworkTests {
    @Test func onlySimulatorSignupsSendTheAnalyticsTag() throws {
        let body = try Wire.encoder().encode(CreateIdentityBody())
        #if targetEnvironment(simulator)
        #expect(body == Data(#"{"automatedTest":true}"#.utf8))
        #else
        #expect(body == Data("{}".utf8))
        #endif
        let recovery = try Wire.encoder().encode(RecoveryBody(recoveryCode: "example"))
        #expect(recovery == Data(#"{"recoveryCode":"example"}"#.utf8))
    }

    @Test func authenticatedSearchEscapesQuery() async throws {
        let transport = StubTransport(response: #"{"items":[],"page":1,"hasMore":false}"#)
        let client = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: transport)
        await client.setCredential("unit-test-credential")
        let _: SearchPage = try await client.get("movies/search", query: [URLQueryItem(name: "q", value: "A & B")])
        let request = try #require(await transport.last())
        #expect(request.url?.path == "/api/v1/movies/search")
        #expect(URLComponents(url: request.url!, resolvingAgainstBaseURL: false)?.queryItems?.first?.value == "A & B")
        #expect(request.value(forHTTPHeaderField: "Authorization") == "Bearer " + "unit-test-credential")
    }
    @Test(arguments: [401, 403, 409, 429, 503])
    func preservesHTTPErrorSemantics(_ status: Int) async throws {
        let transport = StubTransport(status: status, response: #"{"code":"expected","message":"Action required"}"#)
        let client = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: transport)
        do {
            let _: MeResponse = try await client.get("me")
            Issue.record("Expected API error")
        } catch let error as APIError {
            #expect(error.status == status)
            #expect(error.code == "expected")
            #expect(error.message == "Action required")
            #expect(error.retryable == (status == 429 || status >= 500))
        }
    }
    @Test func placeholderRejectsWithoutNetwork() async {
        let transport = StubTransport(response: "{}")
        let client = APIClient(baseURL: URL(string: "https://localhost.invalid/api/v1")!, transport: transport)
        do {
            let _: MeResponse = try await client.get("me")
            Issue.record("Placeholder should fail")
        } catch {
            #expect(error is ConfigurationError)
        }
        #expect(await transport.last() == nil)
    }
    @Test func deleteSupports204() async throws {
        let transport = StubTransport(status: 204, response: "")
        let client = APIClient(baseURL: URL(string: "https://example.com/api/v1")!, transport: transport)
        try await client.delete("me")
        #expect(await transport.last()?.httpMethod == "DELETE")
    }
}

@Suite("Group administration wire bodies")
struct GroupAdministrationTests {
    @Test func encodesTheRenameBody() throws {
        let json = String(decoding: try Wire.encoder().encode(GroupNameBody(name: "Friday Crew")), as: UTF8.self)
        #expect(json == #"{"name":"Friday Crew"}"#)
    }
}

@Suite("Circle selection")
struct DirectoryTests {
    let a = DemoCatalog.group
    let b = DemoCatalog.family

    @Test func legacyAndAuthoritativeEmptyLists() throws {
        let encoded = String(decoding: try Wire.encoder().encode(a), as: UTF8.self)
        for suffix in ["", ",\"groups\":null", ",\"groups\":[]"] {
            let json = "{\"identityId\":\"me\",\"group\":\(encoded)\(suffix)}"
            let me = try Wire.decoder().decode(MeResponse.self, from: Data(json.utf8))
            var directory = CircleDirectory()
            directory.reconcile(me)
            #expect(directory.supportsMultiple == suffix.hasSuffix("[]"))
            #expect(directory.active == (directory.supportsMultiple ? nil : a))
            #expect(directory.canAdd == directory.supportsMultiple)
        }
    }

    @Test func recoveryAndLossRequireDeliberateSelectionEvenAfterRestart() throws {
        var directory = CircleDirectory()
        let both = MeResponse(identityId: "me", group: a, groups: [a, b])
        let onlyB = MeResponse(identityId: "me", group: b, groups: [b])
        directory.reconcile(both)
        #expect(directory.active == nil)
        directory.select(a.key)
        directory.reconcile(onlyB)
        var reopened = try Wire.decoder().decode(CircleDirectory.self, from: Wire.encoder().encode(directory))
        reopened.reconcile(onlyB)
        #expect(reopened.needsSelection && reopened.active == nil)
        var fresh = CircleDirectory()
        fresh.reconcile(onlyB)
        #expect(fresh.active == b)
        fresh.reconcile(both)
        #expect(fresh.active == b)
        fresh.reconcile(onlyB)
        #expect(fresh.active == b)
    }

    @Test func withdrawalOnlySelectsConfirmedNewIncarnation() {
        var directory = DemoCatalog.directory
        let write = Mutation(viewing: Viewing(movieId: 1, groupId: a.id, membershipId: a.membershipId))
        directory.select(b.key)
        #expect(write.hasLiveDestination(in: directory.groups))
        directory.select(a.key)
        directory.retire(a.key, rotating: true)
        directory.reconcile(MeResponse(identityId: "me", group: a, groups: [a, b]))
        #expect(directory.active == nil)
        var rotated = a
        rotated.membershipId = "rotated"
        directory.reconcile(MeResponse(identityId: "me", group: rotated, groups: [rotated, b]))
        #expect(directory.active == rotated)
        #expect(!write.hasLiveDestination(in: directory.groups))
    }

    @Test func combinedLimitAndDuplicateNamesUseRosterContext() {
        var directory = DemoCatalog.directory
        for index in 3...5 {
            var duplicate = b
            duplicate.id = "family-\(index)"
            duplicate.membershipId = "member-\(index)"
            duplicate.members[0].displayName = "Guest \(index)"
            directory.upsert(duplicate)
        }
        #expect(!directory.canAdd)
        #expect(directory.name(for: b).contains("Jo"))
        #expect(Set(directory.groups.map(directory.name)).count == 5)
        directory.retire(b.key)
        #expect(directory.canAdd)
        #expect(directory.active == a)
    }
}
