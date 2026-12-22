import Foundation

public struct PushConfiguration: Decodable, Sendable {
    public let enabled: Bool

    public func introMode(hasSeen: Bool, preferences: PushPreferences?) -> PushIntroMode? {
        guard enabled, !hasSeen else { return nil }
        return preferences?.hasEnabledAlerts == true ? .alertsSelected : .chooseAlerts
    }
}

public enum PushIntroMode: Hashable, Identifiable, Sendable {
    case chooseAlerts, alertsSelected

    public var id: Self { self }
}

public struct PushPreferences: Codable, Equatable, Sendable {
    public let identityId: String
    public let groupId: String
    public let membershipId: String
    public let credentialFingerprint: String
    public var logs: Bool
    public var wishlist: Bool
    public var replies: Bool
    public var reactions: Bool

    public var hasEnabledAlerts: Bool { logs || wishlist || replies || reactions }

    public init(identityId: String, groupId: String, membershipId: String, credentialFingerprint: String,
                logs: Bool = false, wishlist: Bool = false, replies: Bool = false, reactions: Bool = false) {
        self.identityId = identityId; self.groupId = groupId; self.membershipId = membershipId
        self.credentialFingerprint = credentialFingerprint; self.logs = logs; self.wishlist = wishlist
        self.replies = replies
        self.reactions = reactions
    }

    public func matches(identityId: String?, group: Group?, credentialFingerprint: String?) -> Bool {
        self.identityId == identityId && groupId == group?.id && membershipId == group?.membershipId &&
            self.credentialFingerprint == credentialFingerprint
    }

    private enum CodingKeys: String, CodingKey {
        case identityId, groupId, membershipId, credentialFingerprint, logs, wishlist, replies, reactions
    }

    public init(from decoder: any Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        identityId = try values.decode(String.self, forKey: .identityId)
        groupId = try values.decode(String.self, forKey: .groupId)
        membershipId = try values.decode(String.self, forKey: .membershipId)
        credentialFingerprint = try values.decode(String.self, forKey: .credentialFingerprint)
        logs = try values.decodeIfPresent(Bool.self, forKey: .logs) ?? false
        wishlist = try values.decodeIfPresent(Bool.self, forKey: .wishlist) ?? false
        replies = try values.decodeIfPresent(Bool.self, forKey: .replies) ?? false
        reactions = try values.decodeIfPresent(Bool.self, forKey: .reactions) ?? false
    }
}

public struct PushSubscription: Encodable, Equatable, Sendable {
    public let groupId: String
    public let membershipId: String
    public let logs: Bool
    public let wishlist: Bool
    public let replies: Bool
    public let reactions: Bool

    init(_ preferences: PushPreferences) {
        groupId = preferences.groupId; membershipId = preferences.membershipId
        logs = preferences.logs; wishlist = preferences.wishlist
        replies = preferences.replies; reactions = preferences.reactions
    }
}

public struct PutPushDevice: Encodable, Equatable, Sendable {
    public let platform: String
    public let token: String
    public let groupId: String?
    public let membershipId: String?
    public let logs: Bool
    public let wishlist: Bool
    public let replies: Bool
    public let reactions: Bool
    public let subscriptions: [PushSubscription]?

    public init(platform: String, token: String, preferences: PushPreferences?, subscriptions: [PushPreferences]? = nil) {
        self.platform = platform; self.token = token
        self.subscriptions = subscriptions?.filter(\.hasEnabledAlerts).map(PushSubscription.init)
        let preferences = subscriptions == nil ? preferences : nil
        let enabled = preferences?.hasEnabledAlerts == true
        groupId = enabled ? preferences?.groupId : nil
        membershipId = enabled ? preferences?.membershipId : nil
        logs = preferences?.logs ?? false; wishlist = preferences?.wishlist ?? false
        replies = preferences?.replies ?? false
        reactions = preferences?.reactions ?? false
    }

    enum CodingKeys: String, CodingKey { case platform, token, groupId, membershipId, logs, wishlist, replies, reactions, subscriptions }
    public func encode(to encoder: any Encoder) throws {
        var values = encoder.container(keyedBy: CodingKeys.self)
        try values.encode(platform, forKey: .platform)
        try values.encode(token, forKey: .token)
        try values.encode(groupId, forKey: .groupId)
        try values.encode(membershipId, forKey: .membershipId)
        try values.encode(logs, forKey: .logs)
        try values.encode(wishlist, forKey: .wishlist)
        try values.encode(replies, forKey: .replies)
        try values.encode(reactions, forKey: .reactions)
        try values.encodeIfPresent(subscriptions, forKey: .subscriptions)
    }
}
