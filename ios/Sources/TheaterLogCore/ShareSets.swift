import Foundation

/// One copy of a log in a sharing plan; `circle` is nil for the private copy.
public struct CopyAssignment: Equatable, Sendable {
    public let id: String
    public let circle: CircleKey?
    public init(id: String, circle: CircleKey?) { self.id = id; self.circle = circle }
}

public struct CopyPlan: Equatable, Sendable {
    public let primaryId: String
    public let saves: [CopyAssignment]
    public let deletes: [String]
}

/// A log shared with several circles is stored as one linked viewing per circle (same `shareSetId`).
/// The diary shows them as one entry, and edits and deletions apply to every copy.
public enum ShareSets {
    /// Live copies linked to `viewing`, including itself, most recently updated first.
    public static func copies(of viewing: Viewing, in entries: [Viewing]) -> [Viewing] {
        guard let set = viewing.shareSetId else { return [viewing] }
        let linked = entries.filter { !$0.deleted && $0.shareSetId == set }
        return ordered(linked.contains { $0.id == viewing.id } ? linked : linked + [viewing])
    }

    /// One representative per linked set: the most recently updated copy.
    public static func collapse(_ entries: [Viewing]) -> [Viewing] {
        var seen = Set<String>()
        return ordered(entries.filter { !$0.deleted }).filter { entry in
            guard let set = entry.shareSetId else { return true }
            return seen.insert(set).inserted
        }
    }

    /// The circles at least one copy is shared with, in directory order.
    public static func circles(of viewing: Viewing, in entries: [Viewing], directory: CircleDirectory) -> [Group] {
        let copies = copies(of: viewing, in: entries)
        return directory.groups.filter { group in copies.contains { directory.audience(of: $0)?.key == group.key } }
    }

    /// Maps the chosen circles onto a log's copies: copies already shared with a chosen circle keep it, leftover copies
    /// (primary first) are reused for newly chosen circles, extra circles get new copies and unused copies are deleted.
    /// With no circles chosen, one copy stays as a private visit.
    public static func plan(primaryId: String, copies: [Viewing], targets: [CircleKey],
                            newId: () -> String = { UUID().uuidString.lowercased() }) -> CopyPlan {
        var remaining = copies.sorted { left, right in
            (left.id == primaryId) != (right.id == primaryId) ? left.id == primaryId : left.id < right.id
        }
        var saves: [CopyAssignment] = []
        var unassigned: [CircleKey] = []
        for target in uniqued(targets) {
            if let index = remaining.firstIndex(where: { $0.groupId == target.groupId && $0.membershipId == target.membershipId }) {
                saves.append(CopyAssignment(id: remaining.remove(at: index).id, circle: target))
            } else { unassigned.append(target) }
        }
        var primaryFree = copies.isEmpty
        for target in unassigned {
            let id: String
            if !remaining.isEmpty { id = remaining.removeFirst().id }
            else if primaryFree { id = primaryId; primaryFree = false }
            else { id = newId() }
            saves.append(CopyAssignment(id: id, circle: target))
        }
        if saves.isEmpty {
            let keep = remaining.first?.id ?? primaryId
            remaining.removeAll { $0.id == keep }
            saves.append(CopyAssignment(id: keep, circle: nil))
        }
        let primary = saves.contains { $0.id == primaryId } ? primaryId : saves[0].id
        return CopyPlan(primaryId: primary, saves: saves, deletes: remaining.map(\.id))
    }

    private static func ordered(_ entries: [Viewing]) -> [Viewing] {
        entries.sorted { $0.updatedAt == $1.updatedAt ? $0.id < $1.id : $0.updatedAt > $1.updatedAt }
    }

    private static func uniqued(_ keys: [CircleKey]) -> [CircleKey] {
        var seen = Set<String>()
        return keys.filter { seen.insert($0.groupId).inserted }
    }
}

public extension DiaryMath {
    /// "A", "A and B", "A, B and C".
    static func joinNames(_ names: [String]) -> String {
        guard names.count > 1 else { return names.first ?? "" }
        return names.dropLast().joined(separator: ", ") + " and " + names[names.count - 1]
    }
}
