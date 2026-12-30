import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

public enum Wire {
    public static func encoder() -> JSONEncoder {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys]
        encoder.dateEncodingStrategy = .custom { date, encoder in
            var container = encoder.singleValueContainer()
            let formatter = ISO8601DateFormatter()
            formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
            try container.encode(formatter.string(from: date))
        }
        return encoder
    }
    public static func decoder() -> JSONDecoder {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .custom { decoder in
            let container = try decoder.singleValueContainer()
            let text = try container.decode(String.self)
            let formatter = ISO8601DateFormatter()
            formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
            if let date = formatter.date(from: text) { return date }
            formatter.formatOptions = [.withInternetDateTime]
            guard let date = formatter.date(from: text) else {
                throw DecodingError.dataCorruptedError(in: container, debugDescription: "Invalid UTC date")
            }
            return date
        }
        return decoder
    }
}

public struct APIError: Error, Sendable, LocalizedError {
    public let status: Int
    public let code: String
    public let message: String
    public init(status: Int, code: String, message: String) {
        self.status = status; self.code = code; self.message = message
    }
    public var errorDescription: String? { message }
    public var retryable: Bool { status == 429 || status >= 500 }
}

public enum SyncFailurePolicy {
    public static func isTransient(_ error: any Error) -> Bool {
        if let error = error as? APIError { return error.retryable }
        guard let error = error as? URLError else { return false }
        switch error.code {
        case .timedOut, .cannotFindHost, .cannotConnectToHost, .networkConnectionLost,
             .dnsLookupFailed, .notConnectedToInternet, .internationalRoamingOff,
             .callIsActive, .dataNotAllowed:
            return true
        default:
            return false
        }
    }
}

public enum ConfigurationError: Error, Sendable, LocalizedError {
    case missingAPI
    public var errorDescription: String? {
        "Configure THEATERLOG_API_URL with your deployed HTTPS API URL (/api/v1). The placeholder server is not a demo."
    }
}

public protocol HTTPTransport: Sendable {
    func data(for request: URLRequest) async throws -> (Data, HTTPURLResponse)
}

public struct SessionTransport: HTTPTransport {
    private let session: URLSession
    public init() {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.urlCache = nil
        configuration.requestCachePolicy = .reloadIgnoringLocalCacheData
        configuration.timeoutIntervalForRequest = 30
        session = URLSession(configuration: configuration)
    }
    public func data(for request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        let (data, response) = try await session.data(for: request)
        guard let response = response as? HTTPURLResponse else { throw URLError(.badServerResponse) }
        return (data, response)
    }
}

public actor APIClient {
    private let baseURL: URL
    private let transport: any HTTPTransport
    private var credential: String?

    public init(baseURL: URL, transport: any HTTPTransport = SessionTransport()) {
        self.baseURL = baseURL
        self.transport = transport
    }
    public func setCredential(_ value: String?) { credential = value }

    private func request(_ method: String, path: String, query: [URLQueryItem], body: Data?) async throws -> Data {
        guard baseURL.scheme == "https", let host = baseURL.host,
              !host.hasSuffix(".invalid"), baseURL.user == nil, baseURL.password == nil else {
            throw ConfigurationError.missingAPI
        }
        var components = URLComponents(url: baseURL.appendingPathComponent(path), resolvingAgainstBaseURL: false)!
        if !query.isEmpty { components.queryItems = query }
        guard let url = components.url else { throw URLError(.badURL) }
        var request = URLRequest(url: url)
        request.httpMethod = method
        request.httpBody = body
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        if body != nil { request.setValue("application/json", forHTTPHeaderField: "Content-Type") }
        if let credential { request.setValue("Bearer " + credential, forHTTPHeaderField: "Authorization") }
        let (data, response) = try await transport.data(for: request)
        guard (200..<300).contains(response.statusCode) else {
            struct Envelope: Decodable { let code: String; let message: String }
            let envelope = try? Wire.decoder().decode(Envelope.self, from: data)
            throw APIError(status: response.statusCode, code: envelope?.code ?? "http_error",
                           message: envelope?.message ?? "The server could not complete this request (\(response.statusCode)).")
        }
        return data
    }

    public func get<T: Decodable & Sendable>(_ path: String, query: [URLQueryItem] = []) async throws -> T {
        try Wire.decoder().decode(T.self, from: await request("GET", path: path, query: query, body: nil))
    }
    public func send<B: Encodable & Sendable, T: Decodable & Sendable>(
        _ method: String, _ path: String, body: B
    ) async throws -> T {
        try Wire.decoder().decode(T.self, from: await request(method, path: path, query: [], body: Wire.encoder().encode(body)))
    }
    public func perform<B: Encodable & Sendable>(_ method: String, _ path: String, body: B) async throws {
        _ = try await request(method, path: path, query: [], body: Wire.encoder().encode(body))
    }
    public func delete(_ path: String) async throws {
        _ = try await request("DELETE", path: path, query: [], body: nil)
    }
    /// A bodiless DELETE that returns JSON.
    public func remove<T: Decodable & Sendable>(_ path: String) async throws -> T {
        try Wire.decoder().decode(T.self, from: await request("DELETE", path: path, query: [], body: nil))
    }
}

public struct EmptyBody: Encodable, Sendable { public init() {} }
public struct CreateIdentityBody: Encodable, Sendable {
    #if targetEnvironment(simulator)
    let automatedTest = true
    #endif
    public init() {}
}
public struct RecoveryBody: Encodable, Sendable {
    public let recoveryCode: String
    public init(recoveryCode: String) { self.recoveryCode = recoveryCode }
}
public struct CreateGroupBody: Encodable, Sendable {
    public let name: String
    public let displayName: String
    public init(name: String, displayName: String) { self.name = name; self.displayName = displayName }
}
public struct JoinGroupBody: Encodable, Sendable {
    public let joinCode: String
    public let displayName: String
    public init(joinCode: String, displayName: String) { self.joinCode = joinCode; self.displayName = displayName }
}
public struct OwnerBody: Encodable, Sendable {
    public let identityId: String
    public init(identityId: String) { self.identityId = identityId }
}
public struct GroupNameBody: Encodable, Sendable {
    public let name: String
    public init(name: String) { self.name = name }
}
public struct InviteBody: Encodable, Sendable {
    public let enabled: Bool
    public init(enabled: Bool) { self.enabled = enabled }
}
