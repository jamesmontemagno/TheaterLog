import Foundation
import Testing
@testable import TheaterLogCore

@Suite("Circle push consent")
struct PushTests {
    private let group = Group(id: "circle", name: "Crew", ownerId: "me", joinCode: nil,
                              membershipId: "membership", members: [])
    private var preferences: PushPreferences {
        PushPreferences(identityId: "me", groupId: "circle", membershipId: "membership",
                        credentialFingerprint: "generation", logs: true, wishlist: false, replies: true)
    }

    @Test func introRequiresAvailablePushAndIsNotRepeatedAfterBeingSeen() throws {
        let disabled = try Wire.decoder().decode(PushConfiguration.self, from: Data(#"{"enabled":false}"#.utf8))
        let enabled = try Wire.decoder().decode(PushConfiguration.self, from: Data(#"{"enabled":true}"#.utf8))
        #expect(disabled.introMode(hasSeen: false, preferences: preferences) == nil)
        #expect(enabled.introMode(hasSeen: true, preferences: nil) == nil)
        #expect(enabled.introMode(hasSeen: false, preferences: nil) == .chooseAlerts)

        var saved = preferences
        saved.logs = false
        #expect(enabled.introMode(hasSeen: false, preferences: saved) == .alertsSelected)
        saved.replies = false
        #expect(enabled.introMode(hasSeen: false, preferences: saved) == .chooseAlerts)
        saved.reactions = true
        #expect(enabled.introMode(hasSeen: false, preferences: saved) == .alertsSelected)
        let request = PutPushDevice(platform: "apple", token: "token", preferences: saved)
        let body = try #require(try JSONSerialization.jsonObject(with: Wire.encoder().encode(request)) as? [String: Any])
        #expect(body["reactions"] as? Bool == true)
        #expect(body["membershipId"] as? String == "membership")
    }

    @Test func consentCannotCrossIdentityMembershipOrRecovery() {
        #expect(preferences.matches(identityId: "me", group: group, credentialFingerprint: "generation"))
        #expect(!preferences.matches(identityId: "other", group: group, credentialFingerprint: "generation"))
        #expect(!preferences.matches(identityId: "me", group: group, credentialFingerprint: "recovered"))
        #expect(!preferences.matches(identityId: "me", group: nil, credentialFingerprint: "generation"))
        var rejoined = group
        rejoined.membershipId = "new-incarnation"
        #expect(!preferences.matches(identityId: "me", group: rejoined, credentialFingerprint: "generation"))
    }

    @Test func registrationPreservesIndependentSwitchesAndExplicitNullOptOut() throws {
        let enabled = try #require(try JSONSerialization.jsonObject(with: Wire.encoder().encode(
            PutPushDevice(platform: "apple", token: "token", preferences: preferences))) as? [String: Any])
        #expect(enabled["logs"] as? Bool == true)
        #expect(enabled["wishlist"] as? Bool == false)
        #expect(enabled["replies"] as? Bool == true)
        #expect(enabled["membershipId"] as? String == "membership")
        let disabled = try #require(try JSONSerialization.jsonObject(with: Wire.encoder().encode(
            PutPushDevice(platform: "apple", token: "token", preferences: nil))) as? [String: Any])
        #expect(disabled["groupId"] is NSNull)
        #expect(disabled["membershipId"] is NSNull)
        #expect(disabled["logs"] as? Bool == false)
        #expect(disabled["wishlist"] as? Bool == false)
        #expect(disabled["replies"] as? Bool == false)
    }

    @Test func legacySavedPreferencesKeepRepliesAndReactionsOff() throws {
        let json = """
        {"identityId":"me","groupId":"circle","membershipId":"membership",
         "credentialFingerprint":"generation","logs":true,"wishlist":false}
        """
        let decoded = try Wire.decoder().decode(PushPreferences.self, from: Data(json.utf8))
        #expect(decoded.logs)
        #expect(!decoded.replies)
        #expect(!decoded.reactions)
    }

    @Test func completeRegistrationOmitsDisabledPairsAndLegacyScope() throws {
        let second = PushPreferences(identityId: "me", groupId: "family", membershipId: "other",
                                     credentialFingerprint: "generation", wishlist: true)
        var disabled = preferences
        disabled.logs = false; disabled.replies = false
        for desired in [[preferences, second, disabled], [disabled], []] {
            let request = PutPushDevice(platform: "apple", token: "token", preferences: preferences,
                                        subscriptions: desired)
            let body = try #require(try JSONSerialization.jsonObject(with: Wire.encoder().encode(request)) as? [String: Any])
            #expect(body["groupId"] is NSNull && body["membershipId"] is NSNull)
            #expect(body["logs"] as? Bool == false)
            let pairs = try #require(body["subscriptions"] as? [[String: Any]])
            #expect(pairs.compactMap { $0["membershipId"] as? String } == desired.filter(\.hasEnabledAlerts).map(\.membershipId))
            #expect(pairs.allSatisfy { $0.count == 6 && $0["credentialFingerprint"] == nil })
        }
    }
}
