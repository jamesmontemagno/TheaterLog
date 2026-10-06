import Foundation
import Security

enum KeychainVault {
    private static let service = "app.theaterlog.credentials"

    static func read(_ account: String) throws -> String? {
        var query = base(account)
        query[kSecReturnData as String] = true
        query[kSecMatchLimit as String] = kSecMatchLimitOne
        var result: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &result)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let data = result as? Data, let value = String(data: data, encoding: .utf8) else {
            throw VaultError(status: status)
        }
        return value
    }
    static func write(_ value: String, account: String) throws {
        let query = base(account)
        let attributes: [String: Any] = [
            kSecValueData as String: Data(value.utf8),
            kSecAttrAccessible as String: kSecAttrAccessibleWhenUnlockedThisDeviceOnly
        ]
        let status = SecItemUpdate(query as CFDictionary, attributes as CFDictionary)
        if status == errSecItemNotFound {
            var insert = query
            attributes.forEach { insert[$0.key] = $0.value }
            let addStatus = SecItemAdd(insert as CFDictionary, nil)
            guard addStatus == errSecSuccess else { throw VaultError(status: addStatus) }
        } else if status != errSecSuccess { throw VaultError(status: status) }
    }
    static func remove(_ account: String) throws {
        let status = SecItemDelete(base(account) as CFDictionary)
        guard status == errSecSuccess || status == errSecItemNotFound else { throw VaultError(status: status) }
    }
    static func deviceID() throws -> String {
        if let id = try read("deviceUUID") { return id }
        let id = UUID().uuidString.lowercased()
        try write(id, account: "deviceUUID")
        return id
    }
    private static func base(_ account: String) -> [String: Any] {
        [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service,
         kSecAttrAccount as String: account]
    }
    struct VaultError: LocalizedError {
        let status: OSStatus
        var errorDescription: String? { "Secure storage is unavailable (\(status)). Unlock your device and retry." }
    }
}
