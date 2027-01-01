import Foundation
import CryptoKit

// MARK: - Network Mode

public enum NetworkMode: String, Codable, CaseIterable, Equatable, Sendable {
    case cloudSync = "cloud_sync"
    case directP2P = "direct_p2p"
    case manual = "manual"

    public var jsonValue: String { rawValue }

    public var displayLabel: String {
        switch self {
        case .directP2P:
            return "免服务器 P2P 组网"
        case .manual:
            return "手动 / 局域网模式"
        case .cloudSync:
            return "自建云同步账号"
        }
    }

    public init(from decoder: Decoder) throws {
        let container = try decoder.singleValueContainer()
        if let raw = try? container.decode(String.self) {
            let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
            if trimmed.isEmpty {
                self = .manual
                return
            }
            let lower = trimmed.lowercased()
            if lower == "direct_p2p" || lower == "directp2p" || lower == "p2p" {
                self = .directP2P
                return
            }
            if lower == "cloud_sync" || lower == "cloudsync" || lower == "cloud" {
                self = .cloudSync
                return
            }
            if lower == "manual" {
                self = .manual
                return
            }
            self = .manual
            return
        }

        if let intValue = try? container.decode(Int.self) {
            switch intValue {
            case 0:
                self = .cloudSync
            case 1:
                self = .directP2P
            case 2:
                self = .manual
            default:
                self = .manual
            }
            return
        }

        self = .manual
    }

    public func encode(to encoder: Encoder) throws {
        var container = encoder.singleValueContainer()
        try container.encode(rawValue)
    }

    public static func resolveEffective(settings: AppSettings?) -> NetworkMode {
        guard let settings else { return .manual }

        if let explicitMode = settings.networkMode {
            return explicitMode
        }

        if let account = settings.account,
           (account.meshConfig != nil ||
            !account.protectedSessionToken.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty) {
            return .cloudSync
        }

        if settings.directP2P?.enabled == true {
            return .directP2P
        }

        return .manual
    }
}

// MARK: - Direct P2P Config

public struct DirectP2PConfig: Codable, Equatable, Sendable {
    public var enabled: Bool
    public var label: String?
    public var networkName: String
    public var protectedNetworkSecret: String
    public var peerUrls: [String]?
    public var useBuiltinPublicPeers: Bool
    public var routeMode: EasyTierRouteMode
    public var autoStartWithApp: Bool

    public var hasCredentials: Bool {
        !networkName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty &&
        !protectedNetworkSecret.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    }

    public init(
        enabled: Bool = false,
        label: String? = nil,
        networkName: String = "",
        protectedNetworkSecret: String = "",
        peerUrls: [String]? = nil,
        useBuiltinPublicPeers: Bool = true,
        routeMode: EasyTierRouteMode = .autoDirect,
        autoStartWithApp: Bool = true
    ) {
        self.enabled = enabled
        self.label = label
        self.networkName = networkName
        self.protectedNetworkSecret = protectedNetworkSecret
        self.peerUrls = peerUrls
        self.useBuiltinPublicPeers = useBuiltinPublicPeers
        self.routeMode = routeMode
        self.autoStartWithApp = autoStartWithApp
    }

    enum CodingKeys: String, CodingKey {
        case enabled
        case label
        case networkName
        case protectedNetworkSecret
        case peerUrls
        case useBuiltinPublicPeers
        case routeMode
        case autoStartWithApp
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.enabled = try c.decodeIfPresent(Bool.self, forKey: .enabled) ?? false
        self.label = try c.decodeIfPresent(String.self, forKey: .label)
        self.networkName = try c.decodeIfPresent(String.self, forKey: .networkName) ?? ""
        self.protectedNetworkSecret = try c.decodeIfPresent(String.self, forKey: .protectedNetworkSecret) ?? ""
        self.peerUrls = try c.decodeIfPresent([String].self, forKey: .peerUrls)
        self.useBuiltinPublicPeers = try c.decodeIfPresent(Bool.self, forKey: .useBuiltinPublicPeers) ?? true
        self.routeMode = try c.decodeIfPresent(EasyTierRouteMode.self, forKey: .routeMode) ?? .autoDirect
        self.autoStartWithApp = try c.decodeIfPresent(Bool.self, forKey: .autoStartWithApp) ?? true
    }

    public func tryUnprotectNetworkSecret(keyDirectoryOverride: URL? = nil) -> String? {
        guard let secret = SecretProtector.tryUnprotect(
            protectedNetworkSecret,
            keyDirectoryOverride: keyDirectoryOverride
        ), !secret.isEmpty else {
            return nil
        }
        return secret
    }

    public func ensureSecretProtected(keyDirectoryOverride: URL? = nil) throws -> DirectP2PConfig {
        if protectedNetworkSecret.isEmpty || Self.isAlreadyProtected(protectedNetworkSecret) {
            return self
        }
        var copy = self
        copy.protectedNetworkSecret = try SecretProtector.protectCurrentUser(
            protectedNetworkSecret,
            keyDirectoryOverride: keyDirectoryOverride
        )
        return copy
    }

    public func toEasyTierConfig(
        plaintextNetworkSecret: String,
        cachedRemotePublicPeerUrls: [String]? = nil
    ) throws -> EasyTierConfig {
        guard !plaintextNetworkSecret.isEmpty else {
            throw RemoteDeskError.validationError("组网密钥不能为空。")
        }

        let effectivePeers = PublicRelayCatalog.mergeEffectivePeerUrls(
            useBuiltinPublicPeers: useBuiltinPublicPeers,
            customPeerUrls: peerUrls,
            cachedRemotePublicPeerUrls: cachedRemotePublicPeerUrls
        )

        let primaryPeer = effectivePeers.first ?? ""
        let fallbackPeer = effectivePeers.count > 1 ? effectivePeers[1] : nil
        let extraPeers: [String]? = effectivePeers.count > 2
            ? Array(effectivePeers.dropFirst(2))
            : nil

        return try EasyTierConfig.validate(EasyTierConfig(
            enabled: enabled,
            networkName: networkName,
            networkSecret: plaintextNetworkSecret,
            virtualIpv4: nil,
            autoAssignIpv4: true,
            peerUrl: primaryPeer,
            fallbackPeerUrl: fallbackPeer,
            peerUrls: extraPeers,
            enableRelayFallback: true,
            autoStartWithApp: autoStartWithApp,
            routeMode: routeMode
        ))
    }

    public static func createProtected(
        networkName: String,
        plaintextNetworkSecret: String,
        label: String? = nil,
        peerUrls: [String]? = nil,
        useBuiltinPublicPeers: Bool = true,
        routeMode: EasyTierRouteMode = .autoDirect,
        enabled: Bool = true,
        autoStartWithApp: Bool = true,
        keyDirectoryOverride: URL? = nil
    ) throws -> DirectP2PConfig {
        try DirectP2PInviteUri.validateStrength(networkName: networkName, networkSecret: plaintextNetworkSecret)
        let normalizedLabel = try DirectP2PInviteUri.normalizeLabel(label)
        let normalizedPeers = try normalizePeerUrls(peerUrls)
        let protectedSecret = try SecretProtector.protectCurrentUser(
            plaintextNetworkSecret,
            keyDirectoryOverride: keyDirectoryOverride
        )

        return DirectP2PConfig(
            enabled: enabled,
            label: normalizedLabel,
            networkName: networkName,
            protectedNetworkSecret: protectedSecret,
            peerUrls: normalizedPeers.isEmpty ? nil : normalizedPeers,
            useBuiltinPublicPeers: useBuiltinPublicPeers,
            routeMode: routeMode,
            autoStartWithApp: autoStartWithApp
        )
    }

    public static func normalizePeerUrls(_ peerUrls: [String]?) throws -> [String] {
        guard let peerUrls, !peerUrls.isEmpty else { return [] }
        var result: [String] = []
        var seen = Set<String>()
        for raw in peerUrls {
            if raw.isEmpty { continue }
            let validated = try EasyTierConfig.validatePeerUrl(raw)
            if !validated.isEmpty && seen.insert(validated.lowercased()).inserted {
                result.append(validated)
            }
        }
        return result
    }

    public static func isAlreadyProtected(_ value: String) -> Bool {
        value.hasPrefix("dpapi-u:") ||
        value.hasPrefix("dpapi-m:") ||
        value.hasPrefix("aesgcm-u:") ||
        value.hasPrefix("aesgcm-m:") ||
        value.hasPrefix("plain:")
    }
}

// MARK: - Direct P2P Cached Device

public struct DirectP2PCachedDevice: Codable, Equatable, Sendable {
    public static let defaultSunshinePort = 47989
    public static let defaultAgentPort = AgentIpcConstants.defaultAgentPort

    public var deviceKey: String
    public var deviceName: String
    public var lastVirtualIpv4: String?
    public var lastSeenUtc: Int64
    public var sunshinePort: Int
    public var agentPort: Int
    public var securityPinRequired: Bool
    public var supportsLiteConsole: Bool
    public var agentVersion: String?
    public var hardwareSummary: String?

    public init(
        deviceKey: String = "",
        deviceName: String = "",
        lastVirtualIpv4: String? = nil,
        lastSeenUtc: Int64 = 0,
        sunshinePort: Int = DirectP2PCachedDevice.defaultSunshinePort,
        agentPort: Int = DirectP2PCachedDevice.defaultAgentPort,
        securityPinRequired: Bool = false,
        supportsLiteConsole: Bool = false,
        agentVersion: String? = nil,
        hardwareSummary: String? = nil
    ) {
        self.deviceKey = deviceKey
        self.deviceName = deviceName
        self.lastVirtualIpv4 = lastVirtualIpv4
        self.lastSeenUtc = lastSeenUtc
        self.sunshinePort = sunshinePort
        self.agentPort = agentPort
        self.securityPinRequired = securityPinRequired
        self.supportsLiteConsole = supportsLiteConsole
        self.agentVersion = agentVersion
        self.hardwareSummary = hardwareSummary
    }

    enum CodingKeys: String, CodingKey {
        case deviceKey
        case deviceName
        case lastVirtualIpv4
        case lastSeenUtc
        case sunshinePort
        case agentPort
        case securityPinRequired
        case supportsLiteConsole
        case agentVersion
        case hardwareSummary
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.deviceKey = try c.decodeIfPresent(String.self, forKey: .deviceKey) ?? ""
        self.deviceName = try c.decodeIfPresent(String.self, forKey: .deviceName) ?? ""
        self.lastVirtualIpv4 = try c.decodeIfPresent(String.self, forKey: .lastVirtualIpv4)
        self.lastSeenUtc = try c.decodeIfPresent(Int64.self, forKey: .lastSeenUtc) ?? 0
        self.sunshinePort = try c.decodeIfPresent(Int.self, forKey: .sunshinePort) ?? Self.defaultSunshinePort
        self.agentPort = try c.decodeIfPresent(Int.self, forKey: .agentPort) ?? Self.defaultAgentPort
        self.securityPinRequired = try c.decodeIfPresent(Bool.self, forKey: .securityPinRequired) ?? false
        self.supportsLiteConsole = try c.decodeIfPresent(Bool.self, forKey: .supportsLiteConsole) ?? false
        self.agentVersion = try c.decodeIfPresent(String.self, forKey: .agentVersion)
        self.hardwareSummary = try c.decodeIfPresent(String.self, forKey: .hardwareSummary)
    }
}

// MARK: - HKDF-SHA256 Key Deriver

public enum DirectP2PKeyDeriver {
    public static let saltPrefix = "remotedesk:p2p:salt:v1:"
    public static let infoString = "remotedesk-p2p-agent-auth-v1"
    public static let derivedKeyBytes = 32

    /// Derives the 64-char lowercase hex AgentAuthKey using RFC 5869 HKDF-SHA256:
    /// IKM    = UTF8(networkSecret)
    /// Salt   = UTF8("remotedesk:p2p:salt:v1:" + networkName)
    /// Info   = UTF8("remotedesk-p2p-agent-auth-v1")
    /// Output = 32 bytes -> 64 lowercase hex chars.
    public static func deriveAgentAuthKey(networkName: String, networkSecret: String) throws -> String {
        if networkName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            throw RemoteDeskError.validationError("组网名称不能为空。")
        }
        if networkSecret.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            throw RemoteDeskError.validationError("组网密钥不能为空。")
        }

        let ikm = SymmetricKey(data: Data(networkSecret.utf8))
        let salt = Data((saltPrefix + networkName).utf8)
        let info = Data(infoString.utf8)

        let derived = HKDF<SHA256>.deriveKey(
            inputKeyMaterial: ikm,
            salt: salt,
            info: info,
            outputByteCount: derivedKeyBytes
        )
        let bytes = derived.withUnsafeBytes { Data($0) }
        return CryptoHexHelpers.toLowerHex(bytes)
    }
}

// MARK: - Direct P2P Invite URI

public struct DirectP2PInvitePayload: Equatable, Sendable {
    public let version: Int
    public let networkName: String
    public let networkSecret: String
    public let peerUrls: [String]
    public let label: String?

    public init(
        version: Int = DirectP2PInviteUri.currentVersion,
        networkName: String,
        networkSecret: String,
        peerUrls: [String] = [],
        label: String? = nil
    ) {
        self.version = version
        self.networkName = networkName
        self.networkSecret = networkSecret
        self.peerUrls = peerUrls
        self.label = label
    }
}

public enum DirectP2PInviteUri {
    public static let uriPrefix = "remotedesk://p2p/v1/"
    public static let currentVersion = 1
    public static let minNetworkNameLength = 10
    public static let minNetworkSecretLength = 16
    public static let maxLabelLength = 32
    public static let generatedNameRandomBytes = 8
    public static let generatedSecretLength = 32

    private static let maxUriLength = 4096
    private static let minDistinctCharacters = 4

    private static let secretUpperChars: [Character] = Array("ABCDEFGHIJKLMNOPQRSTUVWXYZ")
    private static let secretLowerChars: [Character] = Array("abcdefghijklmnopqrstuvwxyz")
    private static let secretDigitChars: [Character] = Array("0123456789")
    private static let secretAlphabet: [Character] = secretUpperChars + secretLowerChars + secretDigitChars

    private static let weakNetworkNames: Set<String> = [
        "test",
        "testing",
        "home",
        "default",
        "remotedesk",
        "easytier",
        "admin",
        "root",
        "guest",
        "public",
        "private",
        "network",
        "mynetwork",
        "my-network",
        "remotedesk-p2p",
        "remotedesk-test",
        "remotedesk-home",
        "remotedesk-default",
        "easytier-default",
        "easytier-test",
        "1234567890",
        "0123456789",
        "abcdefghij",
        "qwertyuiop",
    ]

    private struct WireInviteDto: Codable {
        let version: Int?
        let networkName: String?
        let networkSecret: String?
        let peerUrls: [String]?
        let label: String?

        enum CodingKeys: String, CodingKey {
            case version = "v"
            case networkName = "n"
            case networkSecret = "s"
            case peerUrls = "p"
            case label = "l"
        }
    }

    public static func generateNetworkName() -> String {
        let bytes = CryptoHexHelpers.randomBytes(generatedNameRandomBytes)
        return "rdp2p-" + CryptoHexHelpers.toLowerHex(bytes)
    }

    public static func generateNetworkSecret() -> String {
        var rng = SystemRandomNumberGenerator()
        var chars = [Character]()
        chars.reserveCapacity(generatedSecretLength)

        // Guarantee at least one uppercase, lowercase, and digit character.
        chars.append(secretUpperChars[Int.random(in: 0..<secretUpperChars.count, using: &rng)])
        chars.append(secretLowerChars[Int.random(in: 0..<secretLowerChars.count, using: &rng)])
        chars.append(secretDigitChars[Int.random(in: 0..<secretDigitChars.count, using: &rng)])

        while chars.count < generatedSecretLength {
            chars.append(secretAlphabet[Int.random(in: 0..<secretAlphabet.count, using: &rng)])
        }

        // Fisher-Yates shuffle using system CSPRNG.
        for i in stride(from: chars.count - 1, through: 1, by: -1) {
            let j = Int.random(in: 0...i, using: &rng)
            if i != j {
                chars.swapAt(i, j)
            }
        }

        return String(chars)
    }

    public static func generate(
        label: String? = nil,
        peerUrls: [String]? = nil
    ) throws -> DirectP2PInvitePayload {
        let normalizedLabel = try normalizeLabel(label)
        let normalizedPeers = try validateAndDeduplicatePeerUrls(peerUrls)
        return DirectP2PInvitePayload(
            version: currentVersion,
            networkName: generateNetworkName(),
            networkSecret: generateNetworkSecret(),
            peerUrls: normalizedPeers,
            label: normalizedLabel
        )
    }

    public static func format(_ payload: DirectP2PInvitePayload) throws -> String {
        guard payload.version == currentVersion else {
            throw RemoteDeskError.validationError("不支持的组网口令版本：v\(payload.version)（仅支持 v\(currentVersion)）。")
        }

        try validateStrength(networkName: payload.networkName, networkSecret: payload.networkSecret)
        let normalizedLabel = try normalizeLabel(payload.label)
        let normalizedPeers = try validateAndDeduplicatePeerUrls(payload.peerUrls)

        let wire = WireInviteDto(
            version: currentVersion,
            networkName: payload.networkName,
            networkSecret: payload.networkSecret,
            peerUrls: normalizedPeers.isEmpty ? nil : normalizedPeers,
            label: normalizedLabel
        )

        let encoder = JSONEncoder()
        encoder.outputFormatting = [.withoutEscapingSlashes]
        let jsonData = try encoder.encode(wire)
        let encoded = base64UrlEncode(jsonData)
        return uriPrefix + encoded
    }

    public static func format(
        config: DirectP2PConfig,
        plaintextNetworkSecret: String,
        includeCustomPeers: Bool = true
    ) throws -> String {
        let payload = DirectP2PInvitePayload(
            version: currentVersion,
            networkName: config.networkName,
            networkSecret: plaintextNetworkSecret,
            peerUrls: includeCustomPeers ? (config.peerUrls ?? []) : [],
            label: config.label
        )
        return try format(payload)
    }

    public static func parse(_ uri: String) throws -> DirectP2PInvitePayload {
        let (payload, error) = tryParse(uri)
        guard let payload else {
            throw RemoteDeskError.validationError(error ?? "组网口令格式无效。")
        }
        return payload
    }

    public static func tryParse(_ uri: String?) -> (payload: DirectP2PInvitePayload?, error: String?) {
        guard let uri, !uri.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return (nil, "请输入组网口令（remotedesk://p2p/v1/...）。")
        }

        let trimmed = uri.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.count > maxUriLength {
            return (nil, "组网口令过长，请确认粘贴内容完整且无多余文本。")
        }

        if DeviceProfile.containsControlCharacter(trimmed) || trimmed.contains(where: { $0.isWhitespace }) {
            return (nil, "组网口令不能包含空白或控制字符。")
        }

        guard trimmed.lowercased().hasPrefix(uriPrefix) else {
            return (nil, "组网口令必须以 \"\(uriPrefix)\" 开头。")
        }

        let encodedPart = String(trimmed.dropFirst(uriPrefix.count))
        guard !encodedPart.isEmpty else {
            return (nil, "组网口令缺少数据载荷。")
        }

        guard let jsonData = base64UrlDecode(encodedPart) else {
            return (nil, "组网口令编码损坏（无效的 Base64Url 数据）。")
        }

        let wire: WireInviteDto
        do {
            wire = try JSONDecoder().decode(WireInviteDto.self, from: jsonData)
        } catch {
            return (nil, "组网口令载荷不是有效的 JSON 格式。")
        }

        guard let version = wire.version, version == currentVersion else {
            let vStr = wire.version.map(String.init) ?? "0"
            return (nil, "不支持的组网口令版本：v\(vStr)（请升级客户端后重试）。")
        }

        let (strengthOk, strengthError) = tryValidateStrength(
            networkName: wire.networkName,
            networkSecret: wire.networkSecret
        )
        guard strengthOk, let networkName = wire.networkName, let networkSecret = wire.networkSecret else {
            return (nil, strengthError ?? "组网名称或密钥不符合安全强度要求。")
        }

        let normalizedLabel: String?
        do {
            normalizedLabel = try normalizeLabel(wire.label)
        } catch {
            return (nil, error.localizedDescription)
        }

        let normalizedPeers: [String]
        do {
            normalizedPeers = try validateAndDeduplicatePeerUrls(wire.peerUrls)
        } catch {
            return (nil, "组网口令中的引导节点地址无效：\(error.localizedDescription)")
        }

        let payload = DirectP2PInvitePayload(
            version: version,
            networkName: networkName,
            networkSecret: networkSecret,
            peerUrls: normalizedPeers,
            label: normalizedLabel
        )
        return (payload, nil)
    }

    public static func validateStrength(networkName: String?, networkSecret: String?) throws {
        let (ok, error) = tryValidateStrength(networkName: networkName, networkSecret: networkSecret)
        if !ok {
            throw RemoteDeskError.validationError(error ?? "组网名称或密钥不符合安全强度要求。")
        }
    }

    public static func tryValidateStrength(
        networkName: String?,
        networkSecret: String?
    ) -> (valid: Bool, error: String?) {
        let name: String
        do {
            name = try EasyTierConfig.validateNetworkToken(networkName)
        } catch {
            return (false, error.localizedDescription)
        }

        let secret: String
        do {
            secret = try EasyTierConfig.validateNetworkToken(networkSecret)
        } catch {
            return (false, error.localizedDescription)
        }

        if name.count < minNetworkNameLength {
            return (false, "免服务器公共节点模式下，组网名称至少需要 \(minNetworkNameLength) 个字符以防止撞车。")
        }

        if isWeakNetworkName(name) {
            return (false, "组网名称过于简单或为常见弱名称，请使用随机生成或更复杂的名称以防止公共节点蹭网。")
        }

        if secret.count < minNetworkSecretLength {
            return (false, "免服务器公共节点模式下，组网密钥至少需要 \(minNetworkSecretLength) 个字符。")
        }

        if countCharacterClasses(secret) < 2 {
            return (false, "组网密钥需至少包含两类字符（大写字母、小写字母、数字或允许的符号）。")
        }

        if countDistinctCharacters(secret) < minDistinctCharacters {
            return (false, "组网密钥重复字符过多，强度不足，请使用更高随机性的密钥。")
        }

        return (true, nil)
    }

    public static func normalizeLabel(_ label: String?) throws -> String? {
        guard let label, !label.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return nil
        }

        let trimmed = label.trimmingCharacters(in: .whitespacesAndNewlines)
        if DeviceProfile.containsControlCharacter(trimmed) {
            throw RemoteDeskError.validationError("组网备注不能包含控制字符。")
        }

        if trimmed.count > maxLabelLength {
            throw RemoteDeskError.validationError("组网备注长度不能超过 \(maxLabelLength) 个字符。")
        }

        return trimmed
    }

    public static func maskForDisplay(_ uri: String?) -> String {
        guard let uri, !uri.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return ""
        }

        let trimmed = uri.trimmingCharacters(in: .whitespacesAndNewlines)
        guard trimmed.lowercased().hasPrefix(uriPrefix) else {
            return "••••••••"
        }

        let body = String(trimmed.dropFirst(uriPrefix.count))
        if body.count <= 10 {
            return uriPrefix + "••••••••"
        }

        return "\(uriPrefix)\(body.prefix(6))••••••••\(body.suffix(4))"
    }

    // MARK: - Private Helpers

    private static func isWeakNetworkName(_ name: String) -> Bool {
        let lower = name.lowercased()
        if weakNetworkNames.contains(lower) {
            return true
        }

        let effectiveBody: String
        if lower.hasPrefix("rdp2p-") {
            effectiveBody = String(name.dropFirst(6))
        } else {
            effectiveBody = name
        }

        if !effectiveBody.isEmpty && weakNetworkNames.contains(effectiveBody.lowercased()) {
            return true
        }

        if countDistinctCharacters(effectiveBody) < minDistinctCharacters {
            return true
        }

        return false
    }

    private static func countCharacterClasses(_ value: String) -> Int {
        var hasLower = false
        var hasUpper = false
        var hasDigit = false
        var hasSymbol = false

        for scalar in value.unicodeScalars {
            let v = scalar.value
            if v >= 0x61 && v <= 0x7A {
                hasLower = true
            } else if v >= 0x41 && v <= 0x5A {
                hasUpper = true
            } else if v >= 0x30 && v <= 0x39 {
                hasDigit = true
            } else {
                hasSymbol = true
            }
        }

        var count = 0
        if hasLower { count += 1 }
        if hasUpper { count += 1 }
        if hasDigit { count += 1 }
        if hasSymbol { count += 1 }
        return count
    }

    private static func countDistinctCharacters(_ value: String) -> Int {
        guard !value.isEmpty else { return 0 }
        return Set(value).count
    }

    private static func validateAndDeduplicatePeerUrls(_ peerUrls: [String]?) throws -> [String] {
        guard let peerUrls, !peerUrls.isEmpty else { return [] }
        var result: [String] = []
        result.reserveCapacity(min(peerUrls.count, EasyTierConfig.maxEffectivePeerUrls))
        var seen = Set<String>()

        for raw in peerUrls {
            if raw.isEmpty { continue }
            let validated = try EasyTierConfig.validatePeerUrl(raw)
            if !validated.isEmpty &&
               seen.insert(validated.lowercased()).inserted &&
               result.count < EasyTierConfig.maxEffectivePeerUrls {
                result.append(validated)
            }
        }

        return result
    }

    private static func base64UrlEncode(_ data: Data) -> String {
        data.base64EncodedString()
            .replacingOccurrences(of: "+", with: "-")
            .replacingOccurrences(of: "/", with: "_")
            .replacingOccurrences(of: "=", with: "")
    }

    private static func base64UrlDecode(_ encoded: String) -> Data? {
        guard !encoded.isEmpty else { return nil }

        for scalar in encoded.unicodeScalars {
            let v = scalar.value
            let isValid = (v >= 0x41 && v <= 0x5A) || // A-Z
                          (v >= 0x61 && v <= 0x7A) || // a-z
                          (v >= 0x30 && v <= 0x39) || // 0-9
                          v == 0x2D ||                // '-'
                          v == 0x5F                   // '_'
            if !isValid {
                return nil
            }
        }

        let remainder = encoded.count % 4
        if remainder == 1 {
            return nil
        }

        var padded = encoded
            .replacingOccurrences(of: "-", with: "+")
            .replacingOccurrences(of: "_", with: "/")
        if remainder == 2 {
            padded += "=="
        } else if remainder == 3 {
            padded += "="
        }

        guard let data = Data(base64Encoded: padded), !data.isEmpty else {
            return nil
        }
        return data
    }
}
