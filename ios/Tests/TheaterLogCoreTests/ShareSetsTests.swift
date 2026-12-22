import Foundation
import Testing
@testable import TheaterLogCore

@Suite("Logs shared with several circles")
struct ShareSetsTests {
    private let a = CircleKey(groupId: "a", membershipId: "ma")
    private let b = CircleKey(groupId: "b", membershipId: "mb")

    private func copy(_ id: String, _ circle: CircleKey?, set: String? = "set", updated: TimeInterval = 0) -> Viewing {
        Viewing(id: id, movieId: 1, groupId: circle?.groupId, membershipId: circle?.membershipId,
                updatedAt: Date(timeIntervalSince1970: updated), shareSetId: set)
    }

    @Test func newLogGetsOnePrimaryCopyPerCircle() {
        let plan = ShareSets.plan(primaryId: "p", copies: [], targets: [a, b], newId: { "n" })
        #expect(plan == CopyPlan(primaryId: "p", saves: [CopyAssignment(id: "p", circle: a), CopyAssignment(id: "n", circle: b)], deletes: []))
    }

    @Test func editingKeepsMatchingCopiesReusesLeftoversAndDeletesExtras() {
        let copies = [copy("x", a), copy("y", b)]
        let moved = ShareSets.plan(primaryId: "y", copies: copies, targets: [a], newId: { "n" })
        #expect(moved.saves == [CopyAssignment(id: "x", circle: a)])
        #expect(moved.deletes == ["y"])
        #expect(moved.primaryId == "x")
        let swapped = ShareSets.plan(primaryId: "x", copies: [copy("x", a)], targets: [b], newId: { "n" })
        #expect(swapped.saves == [CopyAssignment(id: "x", circle: b)])
        let none = ShareSets.plan(primaryId: "y", copies: copies, targets: [], newId: { "n" })
        #expect(none.saves == [CopyAssignment(id: "y", circle: nil)])
        #expect(none.deletes == ["x"])
    }

    @Test func diaryCollapsesLinkedCopiesToTheNewest() {
        let entries = [copy("x", a, updated: 1), copy("y", b, updated: 2), copy("z", nil, set: nil), copy("gone", a, updated: 3).deletedCopy]
        #expect(ShareSets.collapse(entries).map(\.id) == ["y", "z"])
        #expect(ShareSets.copies(of: entries[0], in: entries).map(\.id) == ["y", "x"])
    }

    @Test func writeCarriesShareSetOnlyWhenLinked() throws {
        let linked = try JSONSerialization.jsonObject(with: Wire.encoder().encode(ViewingWrite(viewing: copy("x", a), mutationId: "m"))) as? [String: Any]
        #expect(linked?["shareSetId"] as? String == "set")
        let single = try JSONSerialization.jsonObject(with: Wire.encoder().encode(ViewingWrite(viewing: copy("x", a, set: nil), mutationId: "m"))) as? [String: Any]
        #expect(single?.keys.contains("shareSetId") == false)
    }
}

private extension Viewing {
    var deletedCopy: Viewing { var copy = self; copy.deleted = true; return copy }
}
