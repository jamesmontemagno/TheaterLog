import AuthenticationServices
import UIKit

/// Hands the recovery code to the system password manager (Apple Passwords, 1Password, …).
/// Requires the `webcredentials:theaterlog.app` associated domain, verified by
/// https://theaterlog.app/.well-known/apple-app-site-association.
@MainActor
enum PasswordManagerSave {
    static let domain = "theaterlog.app"

    enum Outcome: Equatable { case presented, cancelled, failed, isolated }

    static func accountName(for identityId: String) -> String {
        "TheaterLog recovery code · \(identityId)"
    }

    static var isAvailable: Bool {
        if #available(iOS 26.2, *) { return true }
        return false
    }

    static func saveRecoveryCode(_ code: String, identityId: String?) async -> Outcome {
        #if DEBUG
        if ProcessInfo.processInfo.arguments.contains("-ui-testing") { return .isolated }
        #endif
        guard #available(iOS 26.2, *), !code.isEmpty, let identityId, !identityId.isEmpty, let anchor = keyWindow,
              let url = URL(string: "https://\(domain)"), let scope = ASAutoFillURLScope(url: url) else { return .failed }
        do {
            try await ASCredentialDataManager().save(
                password: ASPasswordCredential(user: accountName(for: identityId), password: code),
                for: scope,
                title: "TheaterLog",
                anchor: anchor)
            return .presented
        } catch let error as ASAuthorizationError where error.code == .canceled {
            return .cancelled
        } catch {
            return .failed
        }
    }

    private static var keyWindow: UIWindow? {
        let scenes = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }
        let active = scenes.filter { $0.activationState == .foregroundActive }
        return (active + scenes).lazy.compactMap { $0.keyWindow ?? $0.windows.first }.first
    }
}
