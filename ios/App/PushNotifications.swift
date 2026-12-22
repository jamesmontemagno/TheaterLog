import Foundation
import OSLog
import UIKit
import UserNotifications
import TheaterLogCore

struct PushTokenState: Codable {
    var current: String?
    var retired: [String] = []
}

@MainActor final class PushAppDelegate: NSObject, UIApplicationDelegate, UNUserNotificationCenterDelegate {
    var onToken: (@MainActor (String) -> Void)?
    var onFailure: (@MainActor () -> Void)?
    private var pendingMembership: String?
    var onOpen: (@MainActor (String) -> Void)? {
        didSet {
            if let pendingMembership, let onOpen {
                self.pendingMembership = nil
                onOpen(pendingMembership)
            }
        }
    }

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
        let data = response.notification.request.content.userInfo
        if response.actionIdentifier == UNNotificationDefaultActionIdentifier,
           let kind = data["kind"] as? String, ["log", "wishlist", "reply", "reaction"].contains(kind),
           let membership = data["membershipId"] as? String, !membership.isEmpty {
            Task { @MainActor in
                if let onOpen = self.onOpen { onOpen(membership) }
                else { self.pendingMembership = membership }
            }
        }
        completionHandler()
    }
}

extension AppModel {
    func verifiedPushTarget(_ membership: String) async -> Group? {
        guard !membership.isEmpty, isAuthenticated, !isBusy, isOnline, !isDemo, let identityId else { return nil }
        // Roster changes found by this refresh keep the tap; only an explicit selection change cancels it.
        let selection = selectionRevision
        do {
            try await refreshDirectory()
            guard !Task.isCancelled, self.identityId == identityId, isAuthenticated, isOnline,
                  !isBusy, selection == selectionRevision else { return nil }
            return groups.first { $0.membershipId == membership }
        } catch {
            if let failure = error as? APIError, failure.status == 401 { await handle(failure) }
            return nil
        }
    }

    private var pushIntroSeenKey: String { "circlePushIntroSeen.\(identityId ?? "").\(group?.membershipId ?? "")" }

    var hasSeenPushIntro: Bool { UserDefaults.standard.bool(forKey: pushIntroSeenKey) }

    func markPushIntroSeen() {
        UserDefaults.standard.set(true, forKey: pushIntroSeenKey)
    }

    func pushIntroMode() async -> PushIntroMode? {
        guard canUsePush, isAuthenticated, isOnline, !hasSeenPushIntro, let group else { return nil }
        let identity = identityId, epoch = circleEpoch
        let fingerprint = pushCredentialFingerprint
        do {
            try loadPushSettings()
            let configuration: PushConfiguration = try await api.get("notifications/configuration")
            guard !Task.isCancelled, epoch == circleEpoch, isAuthenticated, isOnline, identity == identityId,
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
        group.flatMap { preferences(for: $0) }
    }

    func preferences(for circle: Group) -> PushPreferences? {
        guard groups.contains(where: { $0.key == circle.key }) else { return nil }
        return pushPreferences.first {
            $0.matches(identityId: identityId, group: circle, credentialFingerprint: pushCredentialFingerprint)
        }
    }

    func registration(token: String, disable: Bool = false) -> PutPushDevice {
        let selected = disable ? [] : groups.compactMap { preferences(for: $0) }
        return PutPushDevice(platform: "apple", token: token, preferences: selected.first,
                             subscriptions: directory.supportsMultiple ? selected : nil)
    }

    var pushStatus: String { pushStatus(for: group) }

    func pushStatus(for circle: Group?) -> String {
        let enabled = circle.flatMap { preferences(for: $0) }?.hasEnabledAlerts == true
        if let pushError { return pushError }
        if isDemo { return "Notifications are unavailable in demo mode." }
        if isPushBusy { return "Updating this device..." }
        guard let token = pushTokens.current else {
            return enabled
                ? "Waiting for a device token. Reopen Settings to retry." : "Off on this device."
        }
        let desired = registration(token: token)
        if desired != lastPushRequest { return "Waiting for server confirmation. Changes retry when connected." }
        return enabled ? "Enabled on this device." : "Off on this device."
    }

    func loadPushSettings() throws {
        guard canUsePush, !pushSettingsLoaded else { return }
        var preferences: [PushPreferences] = []
        var tokens = PushTokenState()
        if let saved = try KeychainVault.read("circlePushPreferences") {
            let data = Data(saved.utf8)
            preferences = try (try? Wire.decoder().decode([PushPreferences].self, from: data))
                ?? [Wire.decoder().decode(PushPreferences.self, from: data)]
        }
        if let saved = try KeychainVault.read("pushTokens") {
            tokens = try Wire.decoder().decode(PushTokenState.self, from: Data(saved.utf8))
        }
        pushPreferences = preferences
        pushTokens = tokens
        pushSettingsLoaded = true
        if pushPreferences.contains(where: \.hasEnabledAlerts) {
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

    func setCircleNotifications(logs: Bool, wishlist: Bool, replies: Bool, reactions: Bool, in target: Group? = nil) async {
        guard canUsePush, isAuthenticated, !isPushBusy, !isBusy, let group = target ?? group, let identityId,
              groups.contains(where: { $0.key == group.key }),
              let fingerprint = pushCredentialFingerprint else { return }
        let scope = PushPreferences(identityId: identityId, groupId: group.id, membershipId: group.membershipId,
            credentialFingerprint: fingerprint, logs: logs, wishlist: wishlist, replies: replies, reactions: reactions)
        do {
            try loadPushSettings()
            let saved = preferences(for: group)
            let enabling = (logs && saved?.logs != true) || (wishlist && saved?.wishlist != true) ||
                (replies && saved?.replies != true) || (reactions && saved?.reactions != true)
            if enabling || (scope.hasEnabledAlerts && scope == saved) {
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
                guard scope.matches(identityId: self.identityId, group: groups.first { $0.key == group.key },
                    credentialFingerprint: pushCredentialFingerprint) else { return }
                UIApplication.shared.registerForRemoteNotifications()
            }
            guard scope.matches(identityId: self.identityId, group: groups.first { $0.key == group.key },
                credentialFingerprint: pushCredentialFingerprint) else { return }
            var updated = pushPreferences.filter { $0.groupId != group.id }
            if scope.hasEnabledAlerts { updated.append(scope) }
            try savePushPreferences(updated)
            pushError = nil
            lastPushRequest = nil
            await refreshPushRegistration()
        } catch { pushError = error.localizedDescription }
    }

    func refreshPushRegistration() async {
        guard canUsePush, pushSettingsLoaded, isAuthenticated, isOnline, !isPushBusy, let identity = identityId else { return }
        isPushBusy = true
        let fingerprint = pushCredentialFingerprint
        let memberships = groups.map(\.key)
        let initialToken = pushTokens.current
        defer {
            isPushBusy = false
            if isAuthenticated, identityId == identity, pushCredentialFingerprint == fingerprint,
               memberships != groups.map(\.key) || initialToken != pushTokens.current {
                Task { await refreshPushRegistration() }
            }
        }
        do {
            let live = groups.compactMap { preferences(for: $0) }
            if live != pushPreferences {
                try savePushPreferences(live)
                lastPushRequest = nil
            }
            let settings = await UNUserNotificationCenter.current().notificationSettings()
            guard isAuthenticated, self.identityId == identity, pushCredentialFingerprint == fingerprint,
                  memberships == groups.map(\.key) else { return }
            if settings.authorizationStatus != .authorized && settings.authorizationStatus != .provisional &&
                settings.authorizationStatus != .ephemeral, !live.isEmpty {
                try savePushPreferences([])
                lastPushRequest = nil
                pushError = "Notifications were disabled in iOS Settings."
            }
            for token in pushTokens.retired {
                guard isAuthenticated, self.identityId == identity, pushCredentialFingerprint == fingerprint,
                      memberships == groups.map(\.key) else { return }
                let _: PushConfiguration = try await api.send("PUT", "notifications/device",
                    body: registration(token: token, disable: true))
                guard self.identityId == identity, pushCredentialFingerprint == fingerprint else { return }
                var next = pushTokens
                next.retired.removeAll { $0 == token }
                try savePushTokens(next)
            }
            guard let token = pushTokens.current else { return }
            guard isAuthenticated, self.identityId == identity, pushCredentialFingerprint == fingerprint,
                  memberships == groups.map(\.key) else { return }
            let desired = registration(token: token)
            if desired == lastPushRequest, let refreshed = lastPushRefresh, Date().timeIntervalSince(refreshed) < 86400 { return }
            let _: PushConfiguration = try await api.send("PUT", "notifications/device", body: desired)
            guard self.identityId == identity, pushCredentialFingerprint == fingerprint,
                  pushTokens.current == token,
                  desired == registration(token: token) else { return }
            lastPushRequest = desired
            lastPushRefresh = Date()
            if settings.authorizationStatus != .denied { pushError = nil }
        } catch {
            guard self.identityId == identity, pushCredentialFingerprint == fingerprint else { return }
            if let failure = error as? APIError, [403, 409].contains(failure.status) {
                try? await refreshDirectory()
            } else if let failure = error as? APIError, failure.status == 401 {
                await handle(failure)
                return
            }
            pushError = SyncFailurePolicy.isTransient(error)
                ? "Notification changes are not confirmed yet. Reconnect or retry in Settings."
                : error.localizedDescription
        }
    }

    private func savePushTokens(_ value: PushTokenState) throws {
        try KeychainVault.write(String(decoding: Wire.encoder().encode(value), as: UTF8.self), account: "pushTokens")
        pushTokens = value
    }

    private func savePushPreferences(_ value: [PushPreferences]) throws {
        if !value.isEmpty {
            try KeychainVault.write(String(decoding: Wire.encoder().encode(value), as: UTF8.self), account: "circlePushPreferences")
        } else {
            try KeychainVault.remove("circlePushPreferences")
        }
        pushPreferences = value
    }
}
