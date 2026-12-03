import Foundation

public enum Reaction: String, Codable, Sendable, CaseIterable {
    case amazing, liked, fine, disliked
    public var symbol: String {
        switch self {
        case .amazing: "🤩"
        case .liked: "😊"
        case .fine: "😐"
        case .disliked: "🙁"
        }
    }
    public var title: String { rawValue.capitalized }
}

public struct Movie: Codable, Sendable, Identifiable, Hashable {
    public let id: Int
    public var title: String
    public var overview: String
    public var releaseDate: String?
    public var posterPath: String?
    public var backdropPath: String?
    public var runtime: Int?
    public var genres: [String]?
    public init(id: Int, title: String, overview: String = "", releaseDate: String? = nil,
                posterPath: String? = nil, backdropPath: String? = nil,
                runtime: Int? = nil, genres: [String]? = nil) {
        self.id = id; self.title = title; self.overview = overview
        self.releaseDate = releaseDate; self.posterPath = posterPath; self.backdropPath = backdropPath
        self.runtime = runtime; self.genres = genres
    }
    public var hasMovieDetails: Bool { genres != nil }
    public var formattedRuntime: String? {
        guard let runtime, runtime > 0 else { return nil }
        let hours = runtime / 60
        let minutes = runtime % 60
        if hours == 0 { return "\(minutes) min" }
        if minutes == 0 { return "\(hours) hr" }
        return "\(hours) hr \(minutes) min"
    }
    public var year: String { releaseDate.map { String($0.prefix(4)) } ?? "—" }
    public func artworkURL(backdrop: Bool = false) -> URL? {
        guard let path = backdrop ? backdropPath : posterPath, path.hasPrefix("/"),
              !path.contains(".."), !path.contains("?") else { return nil }
        return URL(string: "https://image.tmdb.org/t/p/\(backdrop ? "w780" : "w500")\(path)")
    }
}

public enum MovieReleaseDate {
    public static func filterCurrentAndUpcoming(_ movies: [Movie], asOf now: Date = .now,
                                                timeZone: TimeZone = .current) -> [Movie] {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = timeZone
        guard let cutoff = calendar.date(byAdding: .day, value: -14, to: calendar.startOfDay(for: now)) else {
            return []
        }
        let formatter = DateFormatter()
        formatter.calendar = calendar
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = timeZone
        formatter.dateFormat = "yyyy-MM-dd"
        formatter.isLenient = false

        let earliestReleaseDate = formatter.string(from: cutoff)
        return movies.filter { movie in
            guard let releaseDate = movie.releaseDate,
                  let parsed = formatter.date(from: releaseDate),
                  formatter.string(from: parsed) == releaseDate else { return false }
            return releaseDate >= earliestReleaseDate
        }
    }
}

public struct Member: Codable, Sendable, Identifiable, Hashable {
    public var identityId: String
    public var displayName: String
    public var id: String { identityId }
}

public struct Group: Codable, Sendable, Identifiable, Hashable {
    public var id: String
    public var name: String
    public var ownerId: String
    public var joinCode: String?
    public var membershipId: String
    public var members: [Member]
}

public struct GroupAccessSignature: Hashable, Sendable {
    public let groupId: String?
    public let membershipId: String?
    public let members: [Member]

    public init(_ group: Group?) {
        groupId = group?.id
        membershipId = group?.membershipId
        members = (group?.members ?? []).sorted {
            $0.identityId == $1.identityId ? $0.displayName < $1.displayName : $0.identityId < $1.identityId
        }
    }
}

public struct IdentityResponse: Codable, Sendable {
    public var identityId: String
    public var credential: String
    public var recoveryCode: String
}

public struct MeResponse: Codable, Sendable {
    public var identityId: String
    public var group: Group?
}

public struct Viewing: Codable, Sendable, Identifiable, Equatable {
    public var id: String
    public var movieId: Int
    public var seenDate: Date
    public var ratingHalfStars: Int?
    public var reaction: Reaction?
    public var review: String?
    public var location: String?
    public var groupId: String?
    public var membershipId: String?
    public var version: String
    public var updatedAt: Date
    public var deleted: Bool

    public init(id: String = UUID().uuidString.lowercased(), movieId: Int, seenDate: Date = .now,
                ratingHalfStars: Int? = nil, reaction: Reaction? = nil, review: String? = nil,
                location: String? = nil, groupId: String? = nil, membershipId: String? = nil,
                version: String = "", updatedAt: Date = .now, deleted: Bool = false) {
        self.id = id; self.movieId = movieId; self.seenDate = seenDate
        self.ratingHalfStars = ratingHalfStars; self.reaction = reaction; self.review = review
        self.location = location; self.groupId = groupId; self.membershipId = membershipId
        self.version = version; self.updatedAt = updatedAt; self.deleted = deleted
    }
}

public struct FeedItem: Codable, Sendable, Identifiable {
    public var id: String
    public var identityId: String
    public var displayName: String
    public var movie: Movie
    public var seenDate: Date
    public var ratingHalfStars: Int?
    public var reaction: Reaction?
    public var review: String?
    public var location: String?
    public var updatedAt: Date
    /// Circle members' emoji on this visit (not the author's own verdict in `reaction`).
    public var reactions: [FeedReaction] = []
}

extension FeedItem {
    private enum CodingKeys: String, CodingKey {
        case id, identityId, displayName, movie, seenDate, ratingHalfStars, reaction, review, location, updatedAt, reactions
    }

    public init(from decoder: any Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        id = try values.decode(String.self, forKey: .id)
        identityId = try values.decode(String.self, forKey: .identityId)
        displayName = try values.decode(String.self, forKey: .displayName)
        movie = try values.decode(Movie.self, forKey: .movie)
        seenDate = try values.decode(Date.self, forKey: .seenDate)
        ratingHalfStars = try values.decodeIfPresent(Int.self, forKey: .ratingHalfStars)
        reaction = try values.decodeIfPresent(Reaction.self, forKey: .reaction)
        review = try values.decodeIfPresent(String.self, forKey: .review)
        location = try values.decodeIfPresent(String.self, forKey: .location)
        updatedAt = try values.decode(Date.self, forKey: .updatedAt)
        // Older cached rows and servers predating reactions omit the field.
        reactions = try values.decodeIfPresent([FeedReaction].self, forKey: .reactions) ?? []
    }
}

/// The fixed emoji a circle member can leave on a friend's visit. Wire keys match the backend `ReactionKinds`.
public enum ReactionKind: String, Codable, Sendable, CaseIterable, Identifiable {
    case popcorn, heart, laugh, wow, sad, clap
    public var id: String { rawValue }
    public var emoji: String {
        switch self {
        case .popcorn: "🍿"
        case .heart: "❤️"
        case .laugh: "😂"
        case .wow: "😮"
        case .sad: "😢"
        case .clap: "👏"
        }
    }
    public var title: String {
        switch self {
        case .popcorn: "Popcorn"
        case .heart: "Love"
        case .laugh: "Laugh"
        case .wow: "Wow"
        case .sad: "Sad"
        case .clap: "Applause"
        }
    }
}

/// One member's emoji. `kind` stays a raw string so emoji added later don't break decoding.
public struct FeedReaction: Codable, Sendable, Equatable, Hashable {
    public var identityId: String
    public var displayName: String
    public var kind: String
    public init(identityId: String, displayName: String, kind: String) {
        self.identityId = identityId; self.displayName = displayName; self.kind = kind
    }
}

public struct ReactionBody: Encodable, Sendable {
    public let kind: String
    public init(kind: ReactionKind) { self.kind = kind.rawValue }
}

public struct ReactionsResult: Codable, Sendable {
    public var reactions: [FeedReaction]
}

/// One emoji with everyone who left it, in display order.
public struct ReactionGroup: Sendable, Equatable, Identifiable {
    public var kind: ReactionKind
    public var names: [String]
    public var isMine: Bool
    public var id: String { kind.rawValue }
    public var count: Int { names.count }
    public var accessibilityLabel: String { "\(kind.title), \(count): \(names.joined(separator: ", "))" }
}

public enum FeedReactions {
    /// Groups reactions in the fixed emoji order, ignoring kinds this build doesn't know. Your name reads "You".
    public static func groups(_ reactions: [FeedReaction], me: String?) -> [ReactionGroup] {
        ReactionKind.allCases.compactMap { kind in
            let matching = reactions.filter { $0.kind == kind.rawValue }
            guard !matching.isEmpty else { return nil }
            return ReactionGroup(kind: kind, names: matching.map { $0.identityId == me ? "You" : $0.displayName },
                                 isMine: matching.contains { $0.identityId == me })
        }
    }

    public static func mine(_ reactions: [FeedReaction], me: String?) -> ReactionKind? {
        reactions.first { $0.identityId == me }.flatMap { ReactionKind(rawValue: $0.kind) }
    }

    /// Tapping your current emoji clears it (nil); any other swaps to it.
    public static func toggle(_ reactions: [FeedReaction], me: String?, kind: ReactionKind) -> ReactionKind? {
        mine(reactions, me: me) == kind ? nil : kind
    }

    /// The optimistic list after you set (or clear, when `kind` is nil) your reaction.
    public static func applying(_ kind: ReactionKind?, to reactions: [FeedReaction], me: String, displayName: String) -> [FeedReaction] {
        var others = reactions.filter { $0.identityId != me }
        if let kind { others.append(FeedReaction(identityId: me, displayName: displayName, kind: kind.rawValue)) }
        return others
    }
}

public struct MovieStats: Codable, Sendable {
    public var averageRating: Double?
    public var seen: [Member]
    public var notSeen: [Member]
    public var reviews: [FeedItem]
}

public struct CrewViewingSummary: Sendable {
    public let identityId: String
    public let group: GroupAccessSignature
    public let viewers: [Member]

    public init(stats: MovieStats, identityId: String, group: Group, includeCurrentUser: Bool = false) {
        self.identityId = identityId
        self.group = GroupAccessSignature(group)
        var seen = Set(stats.seen.map(\.identityId))
        if !includeCurrentUser { seen.remove(identityId) }
        viewers = group.members.filter { seen.remove($0.identityId) != nil }
    }

    public func isCurrent(identityId: String?, group: Group?) -> Bool {
        self.identityId == identityId && self.group == GroupAccessSignature(group)
    }

    public var label: String? {
        viewers.isEmpty ? nil : "Seen by \(viewers.count) crew \(viewers.count == 1 ? "member" : "members")"
    }

    public var accessibilityLabel: String? {
        label.map { summary in
            let names = viewers.map { $0.identityId == identityId ? "You" : $0.displayName }
            return "\(summary): \(names.joined(separator: ", "))"
        }
    }
}

public struct SearchPage: Codable, Sendable {
    public var items: [Movie]
    public var page: Int
    public var hasMore: Bool
}
public struct DiaryPage: Codable, Sendable {
    public var items: [Viewing]
    public var nextCursor: String?
}
public struct SyncPage: Codable, Sendable {
    public var items: [Viewing]
    public var nextCursor: String
    public var hasMore: Bool
}
public struct FeedPage: Codable, Sendable {
    public var items: [FeedItem]
    public var nextCursor: String?
}

public struct ViewingWrite: Codable, Sendable, Equatable {
    public var movieId: Int
    public var seenDate: Date
    public var ratingHalfStars: Int?
    public var reaction: Reaction?
    public var review: String?
    public var location: String?
    public var groupId: String?
    public var membershipId: String?
    public var expectedVersion: String?
    public var mutationId: String

    public init(viewing: Viewing, mutationId: String) {
        movieId = viewing.movieId; seenDate = viewing.seenDate
        ratingHalfStars = viewing.ratingHalfStars; reaction = viewing.reaction
        review = viewing.review; location = viewing.location
        groupId = viewing.groupId; membershipId = viewing.membershipId
        expectedVersion = viewing.version.isEmpty ? nil : viewing.version
        self.mutationId = mutationId
    }

    private enum CodingKeys: String, CodingKey {
        case movieId, seenDate, ratingHalfStars, reaction, review, location
        case groupId, membershipId, expectedVersion, mutationId
    }
    public func encode(to encoder: any Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(movieId, forKey: .movieId)
        try c.encode(seenDate, forKey: .seenDate)
        try c.encode(ratingHalfStars, forKey: .ratingHalfStars)
        try c.encode(reaction, forKey: .reaction)
        try c.encode(review, forKey: .review)
        try c.encode(location, forKey: .location)
        try c.encode(groupId, forKey: .groupId)
        try c.encode(membershipId, forKey: .membershipId)
        try c.encode(expectedVersion, forKey: .expectedVersion)
        try c.encode(mutationId, forKey: .mutationId)
    }
}

public struct DeleteWrite: Codable, Sendable {
    public let expectedVersion: String?
    public let mutationId: String
    public init(expectedVersion: String?, mutationId: String) {
        self.expectedVersion = expectedVersion; self.mutationId = mutationId
    }
    public func encode(to encoder: any Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(expectedVersion, forKey: .expectedVersion)
        try c.encode(mutationId, forKey: .mutationId)
    }
}

public enum DiarySort: String, CaseIterable, Sendable {
    case newestSeen, oldestSeen, highestRating, lowestRating, favorites

    public var title: String {
        switch self {
        case .newestSeen: "Date seen: newest first"
        case .oldestSeen: "Date seen: oldest first"
        case .highestRating: "Rating: highest first"
        case .lowestRating: "Rating: lowest first"
        case .favorites: "Favorites first"
        }
    }

    public var groupsByYear: Bool { self == .newestSeen || self == .oldestSeen || self == .favorites }

    public func sorted(_ entries: [Viewing], favoriteMovieIDs: Set<Int> = []) -> [Viewing] {
        entries.filter { !$0.deleted }.sorted { left, right in
            if self == .favorites {
                let leftFavorite = favoriteMovieIDs.contains(left.movieId)
                let rightFavorite = favoriteMovieIDs.contains(right.movieId)
                if leftFavorite != rightFavorite { return leftFavorite }
            }
            if !groupsByYear {
                let leftRating = DiaryMath.stars(left.ratingHalfStars)
                let rightRating = DiaryMath.stars(right.ratingHalfStars)
                if leftRating != rightRating {
                    guard let leftRating else { return false }
                    guard let rightRating else { return true }
                    return self == .highestRating ? leftRating > rightRating : leftRating < rightRating
                }
            }
            if left.seenDate != right.seenDate {
                return self == .oldestSeen ? left.seenDate < right.seenDate : left.seenDate > right.seenDate
            }
            if self == .favorites && left.updatedAt != right.updatedAt { return left.updatedAt > right.updatedAt }
            return left.id < right.id
        }
    }
}

/// Favorites browse unique movies, independent of diary visits; this is not the diary's Favorites sort.
public enum FavoriteMovies {
    public static func movies(ids: Set<Int>, cache: [Int: Movie]) -> [Movie] {
        let known = ids.compactMap { cache[$0] }.sorted { left, right in
            let order = left.title.localizedStandardCompare(right.title)
            return order == .orderedSame ? left.id < right.id : order == .orderedAscending
        }
        let missing = ids.filter { cache[$0] == nil }.sorted().map { Movie(id: $0, title: "Movie #\($0)") }
        return known + missing
    }
}

public enum DiaryMath {
    public static func stars(_ halfStars: Int?) -> Double? {
        guard let halfStars, (1...10).contains(halfStars) else { return nil }
        return Double(halfStars) / 2
    }
    public static func counts(_ entries: [Viewing]) -> (visits: Int, movies: Int) {
        let live = entries.filter { !$0.deleted }
        return (live.count, Set(live.map(\.movieId)).count)
    }
}
