import Foundation

public struct WishlistScope: Codable, Sendable, Hashable {
    public let identityId: String
    public let groupId: String
    public let membershipId: String
    public init(identityId: String, group: Group) {
        self.identityId = identityId; groupId = group.id; membershipId = group.membershipId
    }
}

public struct WishlistItem: Codable, Sendable, Identifiable, Equatable {
    public var movie: Movie
    public var members: [Member]
    public var id: Int { movie.id }
    public init(movie: Movie, members: [Member]) { self.movie = movie; self.members = members }
}

public struct WishlistPage: Codable, Sendable {
    public var items: [WishlistItem]
    public var nextCursor: String?
    public init(items: [WishlistItem], nextCursor: String? = nil) {
        self.items = items; self.nextCursor = nextCursor
    }
}

public struct WishlistState: Codable, Sendable, Equatable {
    public var movieId: Int
    public var membershipId: String
    public var shared: Bool
    public var version: String?
    public init(movieId: Int, membershipId: String, shared: Bool, version: String? = nil) {
        self.movieId = movieId; self.membershipId = membershipId
        self.shared = shared; self.version = version
    }
}

public struct WishlistWrite: Codable, Sendable, Equatable {
    public let membershipId: String
    public let shared: Bool
    public let expectedVersion: String?
    public let mutationId: String

    public init(membershipId: String, shared: Bool, expectedVersion: String?, mutationId: String) {
        self.membershipId = membershipId; self.shared = shared
        self.expectedVersion = expectedVersion; self.mutationId = mutationId
    }

    public func encode(to encoder: any Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(membershipId, forKey: .membershipId)
        try c.encode(shared, forKey: .shared)
        try c.encode(expectedVersion, forKey: .expectedVersion)
        try c.encode(mutationId, forKey: .mutationId)
    }
}

public struct WishlistIntent: Codable, Sendable, Identifiable, Equatable {
    public enum Status: String, Codable, Sendable { case queued, failed, conflict }
    public var id: String
    public let movieId: Int
    public let shared: Bool
    public private(set) var write: WishlistWrite?
    public var status: Status = .queued
    public var error: String?
    public var nextAttempt: Date = .distantPast
    public var attempts = 0

    public init(movieId: Int, shared: Bool) {
        id = UUID().uuidString.lowercased(); self.movieId = movieId; self.shared = shared
    }
    public mutating func prepare(state: WishlistState) {
        guard write == nil, state.movieId == movieId else { return }
        write = WishlistWrite(membershipId: state.membershipId, shared: shared,
                              expectedVersion: state.version, mutationId: id)
    }
    public mutating func failed(_ message: String, retryable: Bool) {
        status = .failed; error = message; attempts += 1
        nextAttempt = retryable ? .now.addingTimeInterval(Mutation.retryDelay(attempt: attempts)) : .distantFuture
    }
    public mutating func retry() {
        if status == .conflict {
            // A conflict is a new, explicit decision, not a rewrite of a previously sent request.
            id = UUID().uuidString.lowercased(); write = nil
        }
        status = .queued; error = nil; nextAttempt = .distantPast
    }
    public var label: String {
        if status == .conflict { return "Changed on another device" }
        if status == .failed { return shared ? "Sharing failed" : "Removal failed" }
        return shared ? "Waiting to share" : "Waiting to remove"
    }
}

/// One atomic snapshot keeps prepared requests durable independently of diary mutations.
public struct SharedWishlist: Codable, Sendable, Equatable {
    public let scope: WishlistScope
    public var items: [WishlistItem] = []
    public var nextCursor: String?
    public var fetchedAt: Date?
    public var states: [WishlistState] = []
    public var outbox: [WishlistIntent] = []

    public init(scope: WishlistScope) { self.scope = scope }
    public mutating func apply(_ page: WishlistPage, replacing: Bool) {
        var merged = replacing ? [] : items
        for item in page.items {
            if let index = merged.firstIndex(where: { $0.id == item.id }) {
                var members = merged[index].members
                for member in item.members {
                    members.removeAll { $0.identityId == member.identityId }
                    members.append(member)
                }
                merged[index] = WishlistItem(movie: item.movie, members: members)
            } else { merged.append(item) }
        }
        items = merged.sorted { $0.id < $1.id }
        nextCursor = page.nextCursor; fetchedAt = .now
    }
    public mutating func remember(_ state: WishlistState) {
        guard state.membershipId == scope.membershipId else { return }
        states.removeAll { $0.movieId == state.movieId }
        states.append(state)
        if !state.shared {
            // Read scope before mutating items; capturing self in removeAll violates exclusivity.
            let identityId = scope.identityId
            var updated = items
            for index in updated.indices where updated[index].id == state.movieId {
                updated[index].members.removeAll { $0.identityId == identityId }
            }
            updated.removeAll { $0.id == state.movieId && $0.members.isEmpty }
            items = updated
        }
    }
    public func state(for movieId: Int) -> WishlistState? { states.first { $0.movieId == movieId } }
    public func intent(for movieId: Int) -> WishlistIntent? { outbox.first { $0.movieId == movieId } }
    /// The latest pending decision wins over the confirmed server state.
    public func desiredShared(for movieId: Int) -> Bool {
        outbox.last(where: { $0.movieId == movieId })?.shared ?? state(for: movieId)?.shared ?? false
    }
    /// An unchecked circle is an explicit removal unless an earlier choice or confirmation already says so.
    public func needsIntent(for movieId: Int, shared: Bool) -> Bool {
        (outbox.last(where: { $0.movieId == movieId })?.shared ?? state(for: movieId)?.shared) != shared
    }
    /// Offer sharing only when the movie is neither shared nor waiting to be shared.
    public func shouldOfferShare(for movieId: Int) -> Bool { !desiredShared(for: movieId) }
}
