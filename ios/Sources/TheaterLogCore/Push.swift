import Foundation

public struct PushConfiguration: Decodable, Sendable {
    public let enabled: Bool
}

public struct PushPreferences: Codable, Equatable, Sendable {
    public let identityId: String
    public let groupId: String
    public let membershipId: String
    public let credentialFingerprint: String
    public var logs: Bool
    public var wishlist: Bool

    public init(identityId: String, groupId: String, membershipId: String, credentialFingerprint: String,
                logs: Bool = false, wishlist: Bool = false) {
        self.identityId = identityId; self.groupId = groupId; self.membershipId = membershipId
        self.credentialFingerprint = credentialFingerprint; self.logs = logs; self.wishlist = wishlist
    }

    public func matches(identityId: String?, group: Group?, credentialFingerprint: String?) -> Bool {
        self.identityId == identityId && groupId == group?.id && membershipId == group?.membershipId &&
            self.credentialFingerprint == credentialFingerprint
    }
}

public struct PutPushDevice: Encodable, Equatable, Sendable {
    public let platform: String
    public let token: String
    public let groupId: String?
    public let membershipId: String?
    public let logs: Bool
    public let wishlist: Bool

    public init(platform: String, token: String, preferences: PushPreferences?) {
        self.platform = platform; self.token = token
        let enabled = preferences?.logs == true || preferences?.wishlist == true
        groupId = enabled ? preferences?.groupId : nil
        membershipId = enabled ? preferences?.membershipId : nil
        logs = preferences?.logs ?? false; wishlist = preferences?.wishlist ?? false
    }

    enum CodingKeys: String, CodingKey { case platform, token, groupId, membershipId, logs, wishlist }
    public func encode(to encoder: any Encoder) throws {
        var values = encoder.container(keyedBy: CodingKeys.self)
        try values.encode(platform, forKey: .platform)
        try values.encode(token, forKey: .token)
        try values.encode(groupId, forKey: .groupId)
        try values.encode(membershipId, forKey: .membershipId)
        try values.encode(logs, forKey: .logs)
        try values.encode(wishlist, forKey: .wishlist)
    }
}
