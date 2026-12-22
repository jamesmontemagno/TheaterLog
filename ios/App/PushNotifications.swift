import Foundation
import OSLog
import SwiftUI
import UIKit
import UserNotifications
import TheaterLogCore

struct PushTokenState: Codable {
    var current: String?
    var retired: [String] = []
}

extension Notification.Name {
    static let circlePushOpened = Notification.Name("theaterlog.circlePushOpened")
}

@MainActor final class PushAppDelegate: NSObject, UIApplicationDelegate, UNUserNotificationCenterDelegate {
    var onToken: (@MainActor (String) -> Void)?
    var onFailure: (@MainActor () -> Void)?

    func application(_ application: UIApplication, didFinishLaunchingWithOptions launchOptions: [UIApplication.LaunchOptionsKey: Any]? = nil) -> Bool {
        UNUserNotificationCenter.current().delegate = self
        return true
    }

    func application(_ application: UIApplication, didRegisterForRemoteNotificationsWithDeviceToken token: Data) {
        onToken?(token.map { String(format: "%02x", $0) }.joined())
    }

    func application(_ application: UIApplication, didFailToRegisterForRemoteNotificationsWithError error: any Error) {
        onFailure?()
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification,
        withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void) {
        completionHandler([.banner, .list, .sound])
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse,
        withCompletionHandler completionHandler: @escaping () -> Void) {
        let kind = response.notification.request.content.userInfo["kind"] as? String
        if kind == "log" || kind == "wishlist" || kind == "reply" || kind == "reaction" {
            Task { @MainActor in NotificationCenter.default.post(name: .circlePushOpened, object: nil) }
        }
        completionHandler()
    }
}

extension AppModel {
    private static let pushIntroSeenKey = "circlePushIntroSeen"

    var hasSeenPushIntro: Bool { UserDefaults.standard.bool(forKey: Self.pushIntroSeenKey) }

    func markPushIntroSeen() {
        UserDefaults.standard.set(true, forKey: Self.pushIntroSeenKey)
    }

    func pushIntroMode() async -> PushIntroMode? {
        guard canUsePush, isAuthenticated, isOnline, !hasSeenPushIntro, let group else { return nil }
        let identity = identityId
        let fingerprint = pushCredentialFingerprint
        do {
            try loadPushSettings()
            let configuration: PushConfiguration = try await api.get("notifications/configuration")
            guard !Task.isCancelled, isAuthenticated, isOnline, identity == identityId,
                  fingerprint == pushCredentialFingerprint, self.group?.id == group.id,
                  self.group?.membershipId == group.membershipId else { return nil }
            return configuration.introMode(hasSeen: hasSeenPushIntro, preferences: currentPushPreferences)
        } catch {
            if !Task.isCancelled {
                Logger(subsystem: "com.refractored.theaterlog", category: "notifications")
                    .warning("Could not check availability for the circle notification intro.")
            }
            return nil
        }
    }

    var currentPushPreferences: PushPreferences? {
        guard pushPreferences?.matches(identityId: identityId, group: group,
            credentialFingerprint: pushCredentialFingerprint) == true else { return nil }
        return pushPreferences
    }

    var pushStatus: String {
        if let pushError { return pushError }
        if isDemo { return "Notifications are unavailable in demo mode." }
        if isPushBusy { return "Updating this device..." }
        guard let token = pushTokens.current else {
            return currentPushPreferences?.hasEnabledAlerts == true
                ? "Waiting for a device token. Reopen Settings to retry." : "Off on this device."
        }
        let desired = PutPushDevice(platform: "apple", token: token, preferences: currentPushPreferences)
        if desired != lastPushRequest { return "Waiting for server confirmation. Changes retry when connected." }
        return currentPushPreferences?.hasEnabledAlerts == true ? "Enabled on this device." : "Off on this device."
    }

    func loadPushSettings() throws {
        guard canUsePush, !pushSettingsLoaded else { return }
        var preferences: PushPreferences?
        var tokens = PushTokenState()
        if let saved = try KeychainVault.read("circlePushPreferences") {
            preferences = try Wire.decoder().decode(PushPreferences.self, from: Data(saved.utf8))
        }
        if let saved = try KeychainVault.read("pushTokens") {
            tokens = try Wire.decoder().decode(PushTokenState.self, from: Data(saved.utf8))
        }
        pushPreferences = preferences
        pushTokens = tokens
        pushSettingsLoaded = true
        if pushPreferences?.hasEnabledAlerts == true {
            UIApplication.shared.registerForRemoteNotifications()
        }
    }

    func receivePushToken(_ token: String) async {
        guard canUsePush else { return }
        do {
            try loadPushSettings()
            var next = pushTokens
            if let old = next.current, old != token, !next.retired.contains(old) {
                next.retired.append(old)
            }
            next.current = token
            try savePushTokens(next)
            await refreshPushRegistration()
        } catch { pushError = error.localizedDescription }
    }

    func setCircleNotifications(logs: Bool, wishlist: Bool, replies: Bool, reactions: Bool) async {
        guard canUsePush, isAuthenticated, !isPushBusy, let group, let identityId,
              let fingerprint = pushCredentialFingerprint else { return }
        let scope = PushPreferences(identityId: identityId, groupId: group.id, membershipId: group.membershipId,
            credentialFingerprint: fingerprint, logs: logs, wishlist: wishlist, replies: replies, reactions: reactions)
        do {
            try loadPushSettings()
            if scope.hasEnabledAlerts {
                isPushBusy = true
                defer { isPushBusy = false }
                let configuration: PushConfiguration = try await api.get("notifications/configuration")
                guard configuration.enabled else {
                    pushError = "Circle notifications are not configured on this server."
                    return
                }
                let granted = try await UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound])
                guard granted else {
                    pushError = "Allow notifications in iOS Settings before enabling circle alerts."
                    return
                }
                guard scope.matches(identityId: self.identityId, group: self.group,
                    credentialFingerprint: pushCredentialFingerprint) else { return }
                UIApplication.shared.registerForRemoteNotifications()
            }
            guard scope.matches(identityId: self.identityId, group: self.group,
                credentialFingerprint: pushCredentialFingerprint) else { return }
            try savePushPreferences(scope)
            pushError = nil
            lastPushRequest = nil
            await refreshPushRegistration()
        } catch { pushError = error.localizedDescription }
    }

    func refreshPushRegistration() async {
        guard canUsePush, pushSettingsLoaded, isAuthenticated, isOnline, !isPushBusy, let identity = identityId else { return }
        isPushBusy = true
        defer { isPushBusy = false }
        let fingerprint = pushCredentialFingerprint
        let circleId = group?.id
        let membershipId = group?.membershipId
        do {
            if pushPreferences != nil && currentPushPreferences == nil {
                try savePushPreferences(nil)
                lastPushRequest = nil
            }
            let settings = await UNUserNotificationCenter.current().notificationSettings()
            guard isAuthenticated, self.identityId == identity, pushCredentialFingerprint == fingerprint,
                  group?.id == circleId, group?.membershipId == membershipId else { return }
            if settings.authorizationStatus != .authorized && settings.authorizationStatus != .provisional &&
                settings.authorizationStatus != .ephemeral, var preferences = currentPushPreferences,
                preferences.hasEnabledAlerts {
                preferences.logs = false; preferences.wishlist = false; preferences.replies = false; preferences.reactions = false
                try savePushPreferences(preferences)
                lastPushRequest = nil
                pushError = "Notifications were disabled in iOS Settings."
            }
            for token in pushTokens.retired {
                guard isAuthenticated, self.identityId == identity, pushCredentialFingerprint == fingerprint,
                      group?.id == circleId, group?.membershipId == membershipId else { return }
                let _: PushConfiguration = try await api.send("PUT", "notifications/device",
                    body: PutPushDevice(platform: "apple", token: token, preferences: nil))
                guard self.identityId == identity, pushCredentialFingerprint == fingerprint else { return }
                var next = pushTokens
                next.retired.removeAll { $0 == token }
                try savePushTokens(next)
            }
            guard let token = pushTokens.current else { return }
            guard isAuthenticated, self.identityId == identity, pushCredentialFingerprint == fingerprint,
                  group?.id == circleId, group?.membershipId == membershipId else { return }
            let desired = PutPushDevice(platform: "apple", token: token, preferences: currentPushPreferences)
            if desired == lastPushRequest, let refreshed = lastPushRefresh, Date().timeIntervalSince(refreshed) < 86400 { return }
            let _: PushConfiguration = try await api.send("PUT", "notifications/device", body: desired)
            guard self.identityId == identity, pushCredentialFingerprint == fingerprint,
                  pushTokens.current == token,
                  desired == PutPushDevice(platform: "apple", token: token, preferences: currentPushPreferences) else { return }
            lastPushRequest = desired
            lastPushRefresh = Date()
            pushError = nil
        } catch {
            pushError = SyncFailurePolicy.isTransient(error)
                ? "Notification changes are not confirmed yet. Reconnect or retry in Settings."
                : error.localizedDescription
        }
    }

    private func savePushTokens(_ value: PushTokenState) throws {
        try KeychainVault.write(String(decoding: Wire.encoder().encode(value), as: UTF8.self), account: "pushTokens")
        pushTokens = value
    }

    private func savePushPreferences(_ value: PushPreferences?) throws {
        if let value {
            try KeychainVault.write(String(decoding: Wire.encoder().encode(value), as: UTF8.self), account: "circlePushPreferences")
        } else {
            try KeychainVault.remove("circlePushPreferences")
        }
        pushPreferences = value
    }
}
