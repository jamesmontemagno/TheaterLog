import Foundation

public enum CircleInviteLink {
    private static let prefix = "https://theaterlog.app/join/#code="
    private static let alphabet = Set("ABCDEFGHJKLMNPQRSTUVWXYZ23456789")

    public static func url(for code: String) -> URL? {
        guard valid(code) else { return nil }
        return URL(string: prefix + code)
    }

    public static func code(from url: URL) -> String? {
        let text = url.absoluteString
        guard text.utf8.count == prefix.utf8.count + 8, text.hasPrefix(prefix) else { return nil }
        let code = String(text.dropFirst(prefix.count))
        return valid(code) ? code : nil
    }

    private static func valid(_ code: String) -> Bool {
        code.count == 8 && code.allSatisfy { alphabet.contains($0) }
    }
}
