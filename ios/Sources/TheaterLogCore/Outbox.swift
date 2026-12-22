import Foundation

public enum MutationStatus: String, Codable, Sendable {
    case queued, conflict, blocked
}

/// A prepared mutation is immutable: a lost response must retry the exact payload and identifier.
public struct Mutation: Codable, Sendable, Identifiable, Equatable {
    public var id: String
    public var entryId: String
    public var write: ViewingWrite
    public var isDelete: Bool
    public var prepared: Bool
    public var attempts: Int
    public var nextAttempt: Date
    public var createdAt: Date
    public var status: MutationStatus
    public var error: String?

    public init(viewing: Viewing, isDelete: Bool = false, now: Date = .now) {
        let id = UUID().uuidString.lowercased()
        self.id = id; entryId = viewing.id
        write = ViewingWrite(viewing: viewing, mutationId: id)
        self.isDelete = isDelete; prepared = false; attempts = 0
        nextAttempt = now; createdAt = now; status = .queued
    }
    public mutating func prepare(serverVersion: String?) {
        guard !prepared else { return }
        write.expectedVersion = write.expectedVersion ?? serverVersion
        prepared = true
    }
    public mutating func retry(now: Date = .now) {
        attempts += 1
        nextAttempt = now.addingTimeInterval(Self.retryDelay(attempt: attempts))
    }
    public static func retryDelay(attempt: Int) -> TimeInterval {
        min(300, pow(2, Double(min(8, max(0, attempt)))))
    }
    public mutating func conflict(_ message: String) {
        status = .conflict; error = message
    }
    public var deleteBody: DeleteWrite {
        DeleteWrite(expectedVersion: write.expectedVersion, mutationId: id)
    }
    public func shares(with group: Group?) -> Bool {
        guard let groupId = write.groupId else { return true }
        return groupId == group?.id && write.membershipId == group?.membershipId
    }
    public func hasLiveDestination(in groups: [Group]) -> Bool {
        isDelete || write.groupId == nil || groups.contains { shares(with: $0) }
    }
    public func canResolveWithoutRemote(confirmedAbsent: Bool) -> Bool {
        !prepared || confirmedAbsent
    }
}

public enum MetadataHydration {
    public static func neededMovieIDs(entries: [Viewing], freshMovieIDs: Set<Int>) -> [Int] {
        var seen = freshMovieIDs
        return entries.filter { !$0.deleted }.compactMap {
            seen.insert($0.movieId).inserted ? $0.movieId : nil
        }
    }
    public static let concurrencyLimit = 3
}

public enum MergePolicy {
    public static func shouldApply(remote: Viewing, local: Viewing?, hasPending: Bool) -> Bool {
        if remote.deleted { return true }
        if local?.deleted == true { return false }
        return !hasPending
    }
}
