import Foundation
import Testing
@testable import TheaterLogCore

@Test func circleInviteLinksValidateHostPathAndCode() throws {
    let url = try #require(CircleInviteLink.url(for: "ABCDEFGH"))
    #expect(url.absoluteString == "https://theaterlog.app/join/#code=ABCDEFGH")
    #expect(CircleInviteLink.code(from: url) == "ABCDEFGH")
    #expect(CircleInviteLink.url(for: "O1234567") == nil)
    for text in [
        "https://example.com/join/#code=ABCDEFGH",
        "https://theaterlog.app/join/#code=ABCDEFGH&other=x",
        "https://theaterlog.app/join/?code=ABCDEFGH",
        "https://theaterlog.app/join/#code=ABCDEFG",
        "https://theaterlog.app/join/#code=ABCDEFG0"
    ] {
        #expect(CircleInviteLink.code(from: try #require(URL(string: text))) == nil)
    }
}
