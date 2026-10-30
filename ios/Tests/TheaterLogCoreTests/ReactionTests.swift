import Foundation
import Testing
@testable import TheaterLogCore

@Suite("Circle reactions")
struct ReactionTests {
    private func feedJSON(reactions: String?) -> Data {
        let field = reactions.map { #","reactions":\#($0)"# } ?? ""
        return Data("""
        {"id":"visit","identityId":"sam","displayName":"Sam","movie":{"id":1,"title":"Arrival","overview":"",
        "releaseDate":null,"posterPath":null,"backdropPath":null},"seenDate":"2026-01-02T00:00:00Z","ratingHalfStars":8,
        "reaction":"liked","review":null,"location":null,"updatedAt":"2026-01-02T00:00:00Z"\(field)}
        """.utf8)
    }

    @Test func decodesReactionsAndDefaultsWhenMissing() throws {
        let legacy = try Wire.decoder().decode(FeedItem.self, from: feedJSON(reactions: nil))
        #expect(legacy.reactions.isEmpty)
        let item = try Wire.decoder().decode(FeedItem.self, from: feedJSON(
            reactions: #"[{"identityId":"priya","displayName":"Priya","kind":"popcorn"},{"identityId":"kai","displayName":"Kai","kind":"sparkles"}]"#))
        #expect(item.reactions.map(\.kind) == ["popcorn", "sparkles"])
        let roundTrip = try Wire.decoder().decode(FeedItem.self, from: Wire.encoder().encode(item))
        #expect(roundTrip.reactions == item.reactions)
    }

    @Test func encodesTheReactionBody() throws {
        let json = String(decoding: try Wire.encoder().encode(ReactionBody(kind: .clap)), as: UTF8.self)
        #expect(json == #"{"kind":"clap"}"#)
        #expect(ReactionKind.allCases.map(\.rawValue) == ["popcorn", "heart", "laugh", "wow", "sad", "clap"])
    }

    @Test func groupsInFixedOrderAndIgnoresUnknownKinds() {
        let reactions = [
            FeedReaction(identityId: "b", displayName: "Priya", kind: "clap"),
            FeedReaction(identityId: "me", displayName: "Alex", kind: "popcorn"),
            FeedReaction(identityId: "c", displayName: "Jordan", kind: "popcorn"),
            FeedReaction(identityId: "d", displayName: "Kai", kind: "sparkles")
        ]
        let groups = FeedReactions.groups(reactions, me: "me")
        #expect(groups.map(\.kind) == [.popcorn, .clap])
        #expect(groups[0].names == ["You", "Jordan"])
        #expect(groups[0].isMine)
        #expect(!groups[1].isMine)
        #expect(groups[0].accessibilityLabel == "Popcorn, 2: You, Jordan")
    }

    @Test func togglingSetsSwapsAndClears() {
        let base = [FeedReaction(identityId: "b", displayName: "Priya", kind: "heart")]
        #expect(FeedReactions.toggle(base, me: "me", kind: .wow) == .wow)
        let set = FeedReactions.applying(.wow, to: base, me: "me", displayName: "Alex")
        #expect(FeedReactions.mine(set, me: "me") == .wow)
        #expect(FeedReactions.toggle(set, me: "me", kind: .sad) == .sad)
        let swapped = FeedReactions.applying(.sad, to: set, me: "me", displayName: "Alex")
        #expect(swapped.count == 2)
        #expect(FeedReactions.mine(swapped, me: "me") == .sad)
        #expect(FeedReactions.toggle(swapped, me: "me", kind: .sad) == nil)
        #expect(FeedReactions.applying(nil, to: swapped, me: "me", displayName: "Alex") == base)
    }

    @Test func demoFeedHasSampleReactionsFromFriends() {
        let sam = DemoCatalog.friendFeed().first { $0.id == "demo-sam-arrival" }
        #expect(sam?.reactions.map(\.displayName) == ["Priya", "Jordan"])
        #expect(DemoCatalog.friendFeed().allSatisfy { item in item.reactions.allSatisfy { $0.identityId != item.identityId } })
    }
}
