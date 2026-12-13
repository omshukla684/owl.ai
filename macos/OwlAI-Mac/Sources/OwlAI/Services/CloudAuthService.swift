import Foundation

public struct CloudAccountInfo {
    public let token: String
    public let email: String
    public let name: String
    public let planName: String
    public let status: String
    public let audioSecondsUsed: Int
    public let audioMinutesLimit: Int
    public let aiRequestsUsed: Int
    public let aiRequestsLimit: Int
    public let screenScansUsed: Int
    public let screenScansLimit: Int
}

public final class CloudAuthService {
    private let session = URLSession.shared

    public init() {}

    public func login(serverUrl: String, email: String, password: String) async throws -> CloudAccountInfo {
        try await postAuth(serverUrl: serverUrl, path: "/api/auth/login", payload: ["email": email, "password": password])
    }

    public func register(serverUrl: String, email: String, name: String, password: String) async throws -> CloudAccountInfo {
        try await postAuth(serverUrl: serverUrl, path: "/api/auth/register", payload: ["email": email, "name": name, "password": password])
    }

    public func getAccount(serverUrl: String, token: String) async throws -> CloudAccountInfo {
        let base = serverUrl.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        guard let url = URL(string: "\(base)/api/auth/me") else { throw authError("Invalid server URL") }
        var req = URLRequest(url: url)
        req.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        let (data, resp) = try await session.data(for: req)
        try validate(resp: resp, data: data)
        return try parseAccount(data: data, fallbackToken: token)
    }

    public func redeemLicense(serverUrl: String, token: String, licenseKey: String) async throws -> CloudAccountInfo {
        let base = serverUrl.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        guard let url = URL(string: "\(base)/api/subscriptions/redeem") else { throw authError("Invalid server URL") }
        var req = URLRequest(url: url)
        req.httpMethod = "POST"
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        req.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        req.httpBody = try JSONSerialization.data(withJSONObject: ["licenseKey": licenseKey])
        let (data, resp) = try await session.data(for: req)
        try validate(resp: resp, data: data)
        return try parseAccount(data: data, fallbackToken: token)
    }

    private func postAuth(serverUrl: String, path: String, payload: [String: Any]) async throws -> CloudAccountInfo {
        let base = serverUrl.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        guard let url = URL(string: "\(base)\(path)") else { throw authError("Invalid server URL") }
        var req = URLRequest(url: url)
        req.httpMethod = "POST"
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        req.httpBody = try JSONSerialization.data(withJSONObject: payload)
        let (data, resp) = try await session.data(for: req)
        try validate(resp: resp, data: data)
        return try parseAccount(data: data, fallbackToken: "")
    }

    private func parseAccount(data: Data, fallbackToken: String) throws -> CloudAccountInfo {
        guard let root = try JSONSerialization.jsonObject(with: data) as? [String: Any],
              let user = root["user"] as? [String: Any],
              let sub = root["subscription"] as? [String: Any],
              let usage = root["usage"] as? [String: Any] else {
            throw authError("Malformed account response from server.")
        }
        return CloudAccountInfo(
            token: (root["token"] as? String) ?? fallbackToken,
            email: (user["email"] as? String) ?? "",
            name: (user["name"] as? String) ?? "",
            planName: (sub["plan_name"] as? String) ?? "Free Trial",
            status: (sub["status"] as? String) ?? "inactive",
            audioSecondsUsed: (usage["audio_seconds"] as? Int) ?? 0,
            audioMinutesLimit: (sub["audio_minutes_limit"] as? Int) ?? 0,
            aiRequestsUsed: (usage["ai_requests"] as? Int) ?? 0,
            aiRequestsLimit: (sub["ai_requests_limit"] as? Int) ?? 0,
            screenScansUsed: (usage["screen_scans"] as? Int) ?? 0,
            screenScansLimit: (sub["screen_scans_limit"] as? Int) ?? 0
        )
    }

    private func validate(resp: URLResponse, data: Data) throws {
        guard let http = resp as? HTTPURLResponse, !(200..<300).contains(http.statusCode) else { return }
        if let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
           let err = json["error"] as? String {
            throw authError(err)
        }
        throw authError("HTTP \(http.statusCode)")
    }

    private func authError(_ msg: String) -> NSError {
        NSError(domain: "OwlAI", code: -1, userInfo: [NSLocalizedDescriptionKey: msg])
    }
}

