import Foundation

public struct ConsoleTokenValidationResult: Equatable, Sendable {
    public let allowed: Bool
    public let errorCode: String?
    public let message: String?

    public init(allowed: Bool, errorCode: String? = nil, message: String? = nil) {
        self.allowed = allowed
        self.errorCode = errorCode
        self.message = message
    }
}

/// Manages short-lived, device-bound Console Security PIN tokens for Phase 2 Lite Console
/// endpoints (files, processes, terminal). Changing the host Security PIN automatically
/// invalidates all previously issued tokens.
public final class ConsoleAuthManager: @unchecked Sendable {
    public static let defaultTokenTtlSeconds: Int64 = 30 * 60 // 30 minutes sliding TTL
    private static let maxActiveTokens = 64

    private struct ConsoleSessionEntry {
        let deviceKey: String
        let deviceName: String
        let pinHashBinding: String
        var expiresAtUtc: Int64
    }

    private let lock = NSLock()
    private let tokenTtlSeconds: Int64
    private let clockUtc: @Sendable () -> Int64
    private var tokens: [String: ConsoleSessionEntry] = [:]

    public init(
        tokenTtlSeconds: Int64 = ConsoleAuthManager.defaultTokenTtlSeconds,
        clockUtc: (@Sendable () -> Int64)? = nil
    ) {
        self.tokenTtlSeconds = tokenTtlSeconds > 0 ? tokenTtlSeconds : Self.defaultTokenTtlSeconds
        self.clockUtc = clockUtc ?? { Int64(Date().timeIntervalSince1970) }
    }

    public var activeTokenCount: Int {
        lock.lock()
        defer { lock.unlock() }
        pruneExpiredLocked(now: clockUtc())
        return tokens.count
    }

    public func authenticate(
        securityPinRequired: Bool,
        securityPinSalt: String?,
        securityPinHash: String?,
        request: AgentConsoleAuthRequestDto?
    ) -> (statusCode: Int, response: AgentConsoleAuthResponseDto) {
        guard let request else {
            return (400, AgentConsoleAuthResponseDto(
                ok: false,
                pinRequired: securityPinRequired,
                errorCode: LiteConsoleErrorCodes.invalidRequest,
                error: LiteConsoleErrorCodes.invalidRequest,
                message: "缺少控制端设备标识 (controllerDeviceKey)。"
            ))
        }

        let deviceKey = request.controllerDeviceKey.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !deviceKey.isEmpty else {
            return (400, AgentConsoleAuthResponseDto(
                ok: false,
                pinRequired: securityPinRequired,
                errorCode: LiteConsoleErrorCodes.invalidRequest,
                error: LiteConsoleErrorCodes.invalidRequest,
                message: "缺少控制端设备标识 (controllerDeviceKey)。"
            ))
        }

        let deviceName: String
        if let rawName = request.controllerDeviceName?.trimmingCharacters(in: .whitespacesAndNewlines), !rawName.isEmpty {
            deviceName = rawName
        } else {
            deviceName = deviceKey
        }

        if !securityPinRequired {
            return (200, AgentConsoleAuthResponseDto(
                ok: true,
                token: nil,
                expiresAtUtc: 0,
                pinRequired: false,
                message: "当前主机未开启独立安全密码，可直接访问轻控制台。"
            ))
        }

        guard let providedPin = request.securityPin, !providedPin.isEmpty else {
            return (401, AgentConsoleAuthResponseDto(
                ok: false,
                pinRequired: true,
                errorCode: LiteConsoleErrorCodes.consolePinRequired,
                error: LiteConsoleErrorCodes.consolePinRequired,
                message: "目标主机已开启独立安全密码，请输入安全密码解锁轻控制台。"
            ))
        }

        guard SecurityPinHasher.verifyPin(providedPin, saltHex: securityPinSalt, expectedHashHex: securityPinHash) else {
            return (401, AgentConsoleAuthResponseDto(
                ok: false,
                pinRequired: true,
                errorCode: LiteConsoleErrorCodes.invalidSecurityPin,
                error: LiteConsoleErrorCodes.invalidSecurityPin,
                message: "独立安全密码错误，请核对后重试。"
            ))
        }

        let now = clockUtc()
        let expiresAt = now + tokenTtlSeconds
        let token = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(32))
        let pinBinding = securityPinHash ?? ""

        lock.lock()
        pruneExpiredLocked(now: now)
        if tokens.count >= Self.maxActiveTokens {
            if let oldestKey = tokens.min(by: { $0.value.expiresAtUtc < $1.value.expiresAtUtc })?.key {
                tokens.removeValue(forKey: oldestKey)
            }
        }
        tokens[token] = ConsoleSessionEntry(
            deviceKey: deviceKey,
            deviceName: deviceName,
            pinHashBinding: pinBinding,
            expiresAtUtc: expiresAt
        )
        lock.unlock()

        return (200, AgentConsoleAuthResponseDto(
            ok: true,
            token: token,
            expiresAtUtc: expiresAt,
            pinRequired: true
        ))
    }

    public func validate(
        securityPinRequired: Bool,
        currentSecurityPinHash: String?,
        providedToken: String?,
        controllerDeviceKey: String?
    ) -> ConsoleTokenValidationResult {
        if !securityPinRequired {
            return ConsoleTokenValidationResult(allowed: true)
        }

        guard let providedToken else {
            return ConsoleTokenValidationResult(
                allowed: false,
                errorCode: LiteConsoleErrorCodes.consolePinRequired,
                message: "目标主机已开启独立安全密码，请先验证安全密码获取轻控制台令牌。"
            )
        }
        let trimmedToken = providedToken.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmedToken.isEmpty else {
            return ConsoleTokenValidationResult(
                allowed: false,
                errorCode: LiteConsoleErrorCodes.consolePinRequired,
                message: "目标主机已开启独立安全密码，请先验证安全密码获取轻控制台令牌。"
            )
        }

        let trimmedDeviceKey = controllerDeviceKey?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        guard !trimmedDeviceKey.isEmpty else {
            return ConsoleTokenValidationResult(
                allowed: false,
                errorCode: LiteConsoleErrorCodes.consoleTokenInvalid,
                message: "缺少控制端设备标识，无法校验轻控制台访问令牌。"
            )
        }

        let now = clockUtc()
        let expectedBinding = currentSecurityPinHash ?? ""

        lock.lock()
        defer { lock.unlock() }
        pruneExpiredLocked(now: now)

        guard var entry = tokens[trimmedToken] else {
            return ConsoleTokenValidationResult(
                allowed: false,
                errorCode: LiteConsoleErrorCodes.consoleTokenInvalid,
                message: "轻控制台访问令牌无效或已过期，请重新验证安全密码。"
            )
        }

        if now > entry.expiresAtUtc {
            tokens.removeValue(forKey: trimmedToken)
            return ConsoleTokenValidationResult(
                allowed: false,
                errorCode: LiteConsoleErrorCodes.consoleTokenInvalid,
                message: "轻控制台访问令牌已过期，请重新验证安全密码。"
            )
        }

        if entry.pinHashBinding != expectedBinding {
            tokens.removeValue(forKey: trimmedToken)
            return ConsoleTokenValidationResult(
                allowed: false,
                errorCode: LiteConsoleErrorCodes.consoleTokenInvalid,
                message: "主机安全密码已变更，请重新验证安全密码。"
            )
        }

        if entry.deviceKey.caseInsensitiveCompare(trimmedDeviceKey) != .orderedSame {
            return ConsoleTokenValidationResult(
                allowed: false,
                errorCode: LiteConsoleErrorCodes.consoleTokenInvalid,
                message: "轻控制台访问令牌与当前控制端设备不匹配。"
            )
        }

        // Sliding expiration renewal on valid use.
        entry.expiresAtUtc = now + tokenTtlSeconds
        tokens[trimmedToken] = entry
        return ConsoleTokenValidationResult(allowed: true)
    }

    public func revokeAll() {
        lock.lock()
        tokens.removeAll()
        lock.unlock()
    }

    private func pruneExpiredLocked(now: Int64) {
        let expiredKeys = tokens.compactMap { (key, value) in
            now > value.expiresAtUtc ? key : nil
        }
        for key in expiredKeys {
            tokens.removeValue(forKey: key)
        }
    }
}
