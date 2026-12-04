import Foundation
import Testing
@testable import TheaterLogCore

@Suite("Circle replies")
struct CommentTests {
    private let start = Date(timeIntervalSince1970: 1_780_000_000)

    private func feedJSON(comments: String?) -> Data {
        let field = comments.map { #","comments":\#($0)"# } ?? ""
        return Data("""
        {"id":"visit","identityId":"sam","displayName":"Sam","movie":{"id":1,"title":"Arrival","overview":"",
        "releaseDate":null,"posterPath":null,"backdropPath":null},"seenDate":"2026-01-02T00:00:00Z","ratingHalfStars":8,
        "reaction":"liked","review":null,"location":null,"updatedAt":"2026-01-02T00:00:00Z"\(field)}
        """.utf8)
    }

    private func reply(_ id: String, by identityId: String = "priya", minutesAgo: Double = 0) -> FeedComment {
        FeedComment(id: id, identityId: identityId, displayName: identityId.capitalized, text: "Reply \(id)",
                    createdAt: start.addingTimeInterval(-minutesAgo * 60))
    }

    @Test func decodesCommentsAndDefaultsWhenMissing() throws {
        let legacy = try Wire.decoder().decode(FeedItem.self, from: feedJSON(comments: nil))
        #expect(legacy.comments.isEmpty)
        let item = try Wire.decoder().decode(FeedItem.self, from: feedJSON(
            comments: #"[{"id":"c1","identityId":"priya","displayName":"Priya","text":"So good","createdAt":"2026-01-03T10:00:00Z"}]"#))
        #expect(item.comments.map(\.text) == ["So good"])
        let roundTrip = try Wire.decoder().decode(FeedItem.self, from: Wire.encoder().encode(item))
        #expect(roundTrip.comments == item.comments)
    }

    @Test func encodesTheCommentBody() throws {
        let json = String(decoding: try Wire.encoder().encode(CommentBody(text: "Same row next time?")), as: UTF8.self)
        #expect(json == #"{"text":"Same row next time?"}"#)
    }

    @Test func normalizesAndLimitsText() {
        #expect(FeedComments.normalize("  Hi  ") == "Hi")
        #expect(FeedComments.normalize(" \n ") == nil)
        #expect(FeedComments.normalize(String(repeating: "a", count: FeedComments.maxLength)) != nil)
        #expect(FeedComments.normalize(String(repeating: "a", count: FeedComments.maxLength + 1)) == nil)
    }

    @Test func threadsStayOrderedAndCollapseToTheNewest() {
        let thread = [reply("a", minutesAgo: 5), reply("c", minutesAgo: 1)]
        let inserted = FeedComments.inserting(reply("b", minutesAgo: 3), into: thread)
        #expect(inserted.map(\.id) == ["a", "b", "c"])
        #expect(FeedComments.inserting(reply("b", minutesAgo: 3), into: inserted).count == 3)
        let long = FeedComments.inserting(reply("d"), into: inserted)
        #expect(FeedComments.visible(long, expanded: false).map(\.id) == ["b", "c", "d"])
        #expect(FeedComments.visible(long, expanded: true).count == 4)
        #expect(FeedComments.removing("a", from: long).map(\.id) == ["b", "c", "d"])
    }

    @Test func authorsAndVisitOwnersMayDelete() throws {
        let visit = try Wire.decoder().decode(FeedItem.self, from: feedJSON(comments: nil))
        let priya = reply("p")
        #expect(FeedComments.canDelete(priya, on: visit, me: "priya"))
        #expect(FeedComments.canDelete(priya, on: visit, me: "sam"))
        #expect(!FeedComments.canDelete(priya, on: visit, me: "jordan"))
        #expect(!FeedComments.canDelete(priya, on: visit, me: nil))
        #expect(FeedComments.author(priya, me: "priya") == "You")
        #expect(FeedComments.author(priya, me: "sam") == "Priya")
    }

    @Test func formatsCompactAges() {
        #expect(FeedComments.age(start, now: start.addingTimeInterval(30)) == "now")
        #expect(FeedComments.age(start, now: start.addingTimeInterval(5 * 60)) == "5m")
        #expect(FeedComments.age(start, now: start.addingTimeInterval(3 * 3_600)) == "3h")
        #expect(FeedComments.age(start, now: start.addingTimeInterval(2 * 86_400)) == "2d")
    }

    @Test func draftsKeepOneIdPerUnchangedReplyUntilSent() {
        var draft = ReplyDraft()
        draft.text = "Hello"
        let first = draft.commentId(for: "Hello")
        #expect(draft.commentId(for: "Hello") == first)
        let edited = draft.commentId(for: "Hello there")
        #expect(edited != first)
        draft.sent(first)
        #expect(draft.text == "Hello")
        draft.sent(edited)
        #expect(draft.text.isEmpty)
        #expect(draft.commentId(for: "Hello there") != edited)
    }

    @Test func demoFeedHasSampleRepliesFromFriends() {
        let sam = DemoCatalog.friendFeed(now: start).first { $0.id == "demo-sam-arrival" }
        #expect(sam?.comments.map(\.displayName) == ["Priya", "Jordan"])
        #expect(sam?.comments.allSatisfy { $0.createdAt < start } == true)
    }
}
