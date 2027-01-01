import Foundation

public struct AppSettings: Codable, Equatable, Sendable {
    public static let validReplayDurations: [Int] = [30, 60, 120]
    public static let defaultReplayDurationSeconds: Int = 60
    public static let defaultReplayMaxMemoryMb: Int = 384
    public static let minReplayMaxMemoryMb: Int = 64
    public static let maxReplayMaxMemoryMb: Int = 2048

    public static func normalizeReplayDurationSeconds(_ raw: Int?) -> Int {
        guard let raw else { return defaultReplayDurationSeconds }
        if validReplayDurations.contains(raw) {
            return raw
        }
        if raw <= 45 { return 30 }
        if raw <= 90 { return 60 }
        return 120
    }

    public static func normalizeReplayMaxMemoryMb(_ raw: Int?) -> Int {
        guard let raw, raw > 0 else { return defaultReplayMaxMemoryMb }
        return min(max(raw, minReplayMaxMemoryMb), maxReplayMaxMemoryMb)
    }

    public var devices: [DeviceProfile]
    public var sunshinePath: String?
    public var easyTierPath: String?
    public var easyTier: EasyTierConfig?
    public var downloadMirrorPrefix: String?
    public var updateRepository: String?
    public var useDarkTheme: Bool
    public var hostModeEnabled: Bool
    public var defaultStream: StreamOptions?
    public var account: AccountSettings?
    public var networkMode: NetworkMode?
    public var directP2P: DirectP2PConfig?
    public var directP2PCachedDevices: [DirectP2PCachedDevice]?
    public var publicRelayCache: PublicRelayCache?
    public var localDeviceKey: String?
    public var localDeviceName: String?
    public var deviceAliases: [String: String]?
    public var pairedDeviceIds: [String]?
    public var securityPinRequired: Bool
    public var securityPinSalt: String?
    public var securityPinHash: String?
    // Old settings encoded true by default. Require explicit consent after upgrade.
    private var autoMatchResolutionOptIn: Bool
    public var autoMatchResolution: Bool {
        get { autoMatchResolutionOptIn }
        set { autoMatchResolutionOptIn = newValue }
    }
    public var autoSyncClipboard: Bool
    public var autoCheckUpdates: Bool
    public var ignoredUpdateVersion: String?
    public var replayBufferEnabled: Bool
    public var replayDurationSeconds: Int
    public var replayMaxMemoryMb: Int
    public var screenshotCopyToClipboard: Bool
    public var liteConsoleFilesEnabled: Bool
    public var liteConsoleProcessesEnabled: Bool
    public var liteConsoleTerminalEnabled: Bool
    public var liveThumbnailEnabled: Bool

    enum CodingKeys: String, CodingKey {
        case devices
        case sunshinePath
        case easyTierPath
        case easyTier
        case downloadMirrorPrefix
        case updateRepository
        case useDarkTheme
        case hostModeEnabled
        case defaultStream
        case account
        case networkMode
        case directP2P
        case directP2PCachedDevices
        case publicRelayCache
        case localDeviceKey
        case localDeviceName
        case deviceAliases
        case pairedDeviceIds
        case securityPinRequired
        case securityPinSalt
        case securityPinHash
        case autoMatchResolutionOptIn
        case autoSyncClipboard
        case autoCheckUpdates
        case ignoredUpdateVersion
        case replayBufferEnabled
        case replayDurationSeconds
        case replayMaxMemoryMb
        case screenshotCopyToClipboard
        case liteConsoleFilesEnabled
        case liteConsoleProcessesEnabled
        case liteConsoleTerminalEnabled
        case liveThumbnailEnabled
    }

    public init(
        devices: [DeviceProfile] = [],
        sunshinePath: String? = nil,
        easyTierPath: String? = nil,
        easyTier: EasyTierConfig? = nil,
        downloadMirrorPrefix: String? = nil,
        updateRepository: String? = nil,
        useDarkTheme: Bool = false,
        hostModeEnabled: Bool = false,
        defaultStream: StreamOptions? = nil,
        account: AccountSettings? = nil,
        networkMode: NetworkMode? = nil,
        directP2P: DirectP2PConfig? = nil,
        directP2PCachedDevices: [DirectP2PCachedDevice]? = nil,
        publicRelayCache: PublicRelayCache? = nil,
        localDeviceKey: String? = nil,
        localDeviceName: String? = nil,
        deviceAliases: [String: String]? = nil,
        pairedDeviceIds: [String]? = nil,
        securityPinRequired: Bool = false,
        securityPinSalt: String? = nil,
        securityPinHash: String? = nil,
        autoMatchResolution: Bool = false,
        autoSyncClipboard: Bool = true,
        autoCheckUpdates: Bool = true,
        ignoredUpdateVersion: String? = nil,
        replayBufferEnabled: Bool = false,
        replayDurationSeconds: Int = AppSettings.defaultReplayDurationSeconds,
        replayMaxMemoryMb: Int = AppSettings.defaultReplayMaxMemoryMb,
        screenshotCopyToClipboard: Bool = true,
        liteConsoleFilesEnabled: Bool = LiteConsolePolicy.defaultFilesEnabled,
        liteConsoleProcessesEnabled: Bool = LiteConsolePolicy.defaultProcessesEnabled,
        liteConsoleTerminalEnabled: Bool = LiteConsolePolicy.defaultTerminalEnabled,
        liveThumbnailEnabled: Bool = LiteConsolePolicy.defaultLiveThumbnailEnabled
    ) {
        self.devices = devices
        self.sunshinePath = sunshinePath
        self.easyTierPath = easyTierPath
        self.easyTier = easyTier
        self.downloadMirrorPrefix = downloadMirrorPrefix
        self.updateRepository = updateRepository
        self.useDarkTheme = useDarkTheme
        self.hostModeEnabled = hostModeEnabled
        self.defaultStream = defaultStream
        self.account = account
        self.networkMode = networkMode
        self.directP2P = directP2P
        self.directP2PCachedDevices = directP2PCachedDevices
        self.publicRelayCache = publicRelayCache
        self.localDeviceKey = localDeviceKey
        self.localDeviceName = localDeviceName
        self.deviceAliases = deviceAliases
        self.pairedDeviceIds = pairedDeviceIds
        self.securityPinRequired = securityPinRequired
        self.securityPinSalt = securityPinSalt
        self.securityPinHash = securityPinHash
        self.autoMatchResolutionOptIn = autoMatchResolution
        self.autoSyncClipboard = autoSyncClipboard
        self.autoCheckUpdates = autoCheckUpdates
        let trimmedIgnored = ignoredUpdateVersion?.trimmingCharacters(in: .whitespacesAndNewlines)
        self.ignoredUpdateVersion = (trimmedIgnored?.isEmpty == false) ? trimmedIgnored : nil
        self.replayBufferEnabled = replayBufferEnabled
        self.replayDurationSeconds = Self.normalizeReplayDurationSeconds(replayDurationSeconds)
        self.replayMaxMemoryMb = Self.normalizeReplayMaxMemoryMb(replayMaxMemoryMb)
        self.screenshotCopyToClipboard = screenshotCopyToClipboard
        self.liteConsoleFilesEnabled = liteConsoleFilesEnabled
        self.liteConsoleProcessesEnabled = liteConsoleProcessesEnabled
        self.liteConsoleTerminalEnabled = liteConsoleTerminalEnabled
        self.liveThumbnailEnabled = liveThumbnailEnabled
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.devices = try c.decodeIfPresent([DeviceProfile].self, forKey: .devices) ?? []
        self.sunshinePath = try c.decodeIfPresent(String.self, forKey: .sunshinePath)
        self.easyTierPath = try c.decodeIfPresent(String.self, forKey: .easyTierPath)
        self.easyTier = try c.decodeIfPresent(EasyTierConfig.self, forKey: .easyTier)
        self.downloadMirrorPrefix = try c.decodeIfPresent(String.self, forKey: .downloadMirrorPrefix)
        self.updateRepository = try c.decodeIfPresent(String.self, forKey: .updateRepository)
        self.useDarkTheme = try c.decodeIfPresent(Bool.self, forKey: .useDarkTheme) ?? false
        self.hostModeEnabled = try c.decodeIfPresent(Bool.self, forKey: .hostModeEnabled) ?? false
        self.defaultStream = try c.decodeIfPresent(StreamOptions.self, forKey: .defaultStream)
        self.account = try c.decodeIfPresent(AccountSettings.self, forKey: .account)
        self.networkMode = try c.decodeIfPresent(NetworkMode.self, forKey: .networkMode)
        self.directP2P = try c.decodeIfPresent(DirectP2PConfig.self, forKey: .directP2P)
        self.directP2PCachedDevices = try c.decodeIfPresent([DirectP2PCachedDevice].self, forKey: .directP2PCachedDevices)
        self.publicRelayCache = try c.decodeIfPresent(PublicRelayCache.self, forKey: .publicRelayCache)
        self.localDeviceKey = try c.decodeIfPresent(String.self, forKey: .localDeviceKey)
        self.localDeviceName = try c.decodeIfPresent(String.self, forKey: .localDeviceName)
        self.deviceAliases = try c.decodeIfPresent([String: String].self, forKey: .deviceAliases)
        self.pairedDeviceIds = try c.decodeIfPresent([String].self, forKey: .pairedDeviceIds)
        self.securityPinRequired = try c.decodeIfPresent(Bool.self, forKey: .securityPinRequired) ?? false
        self.securityPinSalt = try c.decodeIfPresent(String.self, forKey: .securityPinSalt)
        self.securityPinHash = try c.decodeIfPresent(String.self, forKey: .securityPinHash)
        self.autoMatchResolutionOptIn = try c.decodeIfPresent(Bool.self, forKey: .autoMatchResolutionOptIn) ?? false
        self.autoSyncClipboard = try c.decodeIfPresent(Bool.self, forKey: .autoSyncClipboard) ?? true
        self.autoCheckUpdates = try c.decodeIfPresent(Bool.self, forKey: .autoCheckUpdates) ?? true
        let rawIgnored = try c.decodeIfPresent(String.self, forKey: .ignoredUpdateVersion)?
            .trimmingCharacters(in: .whitespacesAndNewlines)
        self.ignoredUpdateVersion = (rawIgnored?.isEmpty == false) ? rawIgnored : nil
        self.replayBufferEnabled = try c.decodeIfPresent(Bool.self, forKey: .replayBufferEnabled) ?? false
        let rawReplayDuration = try c.decodeIfPresent(Int.self, forKey: .replayDurationSeconds)
        self.replayDurationSeconds = Self.normalizeReplayDurationSeconds(rawReplayDuration)
        let rawReplayMaxMem = try c.decodeIfPresent(Int.self, forKey: .replayMaxMemoryMb)
        self.replayMaxMemoryMb = Self.normalizeReplayMaxMemoryMb(rawReplayMaxMem)
        self.screenshotCopyToClipboard = try c.decodeIfPresent(Bool.self, forKey: .screenshotCopyToClipboard) ?? true
        self.liteConsoleFilesEnabled = try c.decodeIfPresent(Bool.self, forKey: .liteConsoleFilesEnabled) ?? LiteConsolePolicy.defaultFilesEnabled
        self.liteConsoleProcessesEnabled = try c.decodeIfPresent(Bool.self, forKey: .liteConsoleProcessesEnabled) ?? LiteConsolePolicy.defaultProcessesEnabled
        self.liteConsoleTerminalEnabled = try c.decodeIfPresent(Bool.self, forKey: .liteConsoleTerminalEnabled) ?? LiteConsolePolicy.defaultTerminalEnabled
        self.liveThumbnailEnabled = try c.decodeIfPresent(Bool.self, forKey: .liveThumbnailEnabled) ?? LiteConsolePolicy.defaultLiveThumbnailEnabled
    }

    public func getEffectiveNetworkMode() -> NetworkMode {
        NetworkMode.resolveEffective(settings: self)
    }

    public var effectiveNetworkMode: NetworkMode {
        getEffectiveNetworkMode()
    }
}

public final class SettingsStore: @unchecked Sendable {
    public let settingsURL: URL
    public let secretKeyDirectoryOverride: URL?

    public convenience init() {
        self.init(url: Self.getDefaultSettingsURL(), secretKeyDirectoryOverride: nil)
    }

    public init(url: URL, secretKeyDirectoryOverride: URL? = nil) {
        self.settingsURL = url
        self.secretKeyDirectoryOverride = secretKeyDirectoryOverride
    }

    public init(path: String, secretKeyDirectoryOverride: URL? = nil) {
        self.settingsURL = URL(fileURLWithPath: path)
        self.secretKeyDirectoryOverride = secretKeyDirectoryOverride
    }

    public static func getDefaultSettingsURL() -> URL {
        AgentIpcConstants.getUserApplicationSupportDirectory().appendingPathComponent("settings.json")
    }

    private struct StoredDeviceEntry: Decodable {
        let name: String?
        let hostAddress: String?
        let stream: StreamOptions?
        let streamAppName: String?
    }

    private struct StoredSettingsDocument: Decodable {
        let devices: [StoredDeviceEntry?]?
        let sunshinePath: String?
        let easyTierPath: String?
        let easyTier: EasyTierConfig?
        let downloadMirrorPrefix: String?
        let updateRepository: String?
        let useDarkTheme: Bool?
        let hostModeEnabled: Bool?
        let defaultStream: StreamOptions?
        let account: AccountSettings?
        let networkMode: NetworkMode?
        let directP2P: DirectP2PConfig?
        let directP2PCachedDevices: [DirectP2PCachedDevice?]?
        let publicRelayCache: PublicRelayCache?
        let localDeviceKey: String?
        let localDeviceName: String?
        let deviceAliases: [String: String]?
        let pairedDeviceIds: [String]?
        let securityPinRequired: Bool?
        let securityPinSalt: String?
        let securityPinHash: String?
        let autoMatchResolutionOptIn: Bool?
        let autoSyncClipboard: Bool?
        let autoCheckUpdates: Bool?
        let ignoredUpdateVersion: String?
        let replayBufferEnabled: Bool?
        let replayDurationSeconds: Int?
        let replayMaxMemoryMb: Int?
        let screenshotCopyToClipboard: Bool?
        let liteConsoleFilesEnabled: Bool?
        let liteConsoleProcessesEnabled: Bool?
        let liteConsoleTerminalEnabled: Bool?
        let liveThumbnailEnabled: Bool?
        let device: StoredDeviceEntry?
    }

    public func load() throws -> AppSettings {
        let fm = FileManager.default
        guard fm.fileExists(atPath: settingsURL.path) else {
            return AppSettings()
        }

        let data = try Data(contentsOf: settingsURL)
        let decoder = JSONDecoder()
        let stored = try decoder.decode(StoredSettingsDocument.self, from: data)

        var migratedDevices: [DeviceProfile] = []
        if let rawDevices = stored.devices {
            for maybeEntry in rawDevices {
                guard let entry = maybeEntry else {
                    throw RemoteDeskError.invalidData("设备列表包含空记录。")
                }
                guard let name = entry.name?.trimmingCharacters(in: .whitespacesAndNewlines), !name.isEmpty,
                      let host = entry.hostAddress?.trimmingCharacters(in: .whitespacesAndNewlines), !host.isEmpty else {
                    continue
                }
                let profile = try DeviceProfile.create(
                    name: name,
                    hostAddress: host,
                    stream: entry.stream,
                    streamAppName: entry.streamAppName
                )
                migratedDevices.append(profile)
            }
        }

        if migratedDevices.isEmpty,
           let legacy = stored.device,
           let name = legacy.name?.trimmingCharacters(in: .whitespacesAndNewlines), !name.isEmpty,
           let host = legacy.hostAddress?.trimmingCharacters(in: .whitespacesAndNewlines), !host.isEmpty {
            let profile = try DeviceProfile.create(
                name: name,
                hostAddress: host,
                stream: legacy.stream,
                streamAppName: legacy.streamAppName
            )
            migratedDevices.append(profile)
        }

        let validatedDefaultStream = try stored.defaultStream?.validate()
        let validatedEasyTier: EasyTierConfig?
        if let et = stored.easyTier, et.enabled {
            validatedEasyTier = try EasyTierConfig.validate(et)
        } else {
            validatedEasyTier = stored.easyTier
        }

        let normalizedDirectP2P = Self.normalizeDirectP2POnLoad(stored.directP2P)
        let normalizedCachedDevices = Self.normalizeCachedDevices(stored.directP2PCachedDevices)
        let normalizedPublicRelayCache = Self.normalizePublicRelayCache(stored.publicRelayCache)

        let normalizedLocalName: String?
        if let rawName = stored.localDeviceName?.trimmingCharacters(in: .whitespacesAndNewlines), !rawName.isEmpty {
            normalizedLocalName = rawName
        } else {
            normalizedLocalName = nil
        }

        var normalizedAliases: [String: String]? = nil
        if let rawAliases = stored.deviceAliases, !rawAliases.isEmpty {
            var dict: [String: String] = [:]
            for (k, v) in rawAliases {
                let kt = k.trimmingCharacters(in: .whitespacesAndNewlines)
                let vt = v.trimmingCharacters(in: .whitespacesAndNewlines)
                if !kt.isEmpty && !vt.isEmpty {
                    dict[kt] = vt
                }
            }
            if !dict.isEmpty {
                normalizedAliases = dict
            }
        }

        return AppSettings(
            devices: migratedDevices,
            sunshinePath: stored.sunshinePath,
            easyTierPath: stored.easyTierPath,
            easyTier: validatedEasyTier,
            downloadMirrorPrefix: stored.downloadMirrorPrefix,
            updateRepository: stored.updateRepository,
            useDarkTheme: stored.useDarkTheme ?? false,
            hostModeEnabled: stored.hostModeEnabled ?? false,
            defaultStream: validatedDefaultStream,
            account: stored.account,
            networkMode: stored.networkMode,
            directP2P: normalizedDirectP2P,
            directP2PCachedDevices: normalizedCachedDevices,
            publicRelayCache: normalizedPublicRelayCache,
            localDeviceKey: stored.localDeviceKey,
            localDeviceName: normalizedLocalName,
            deviceAliases: normalizedAliases,
            pairedDeviceIds: stored.pairedDeviceIds,
            securityPinRequired: stored.securityPinRequired ?? false,
            securityPinSalt: stored.securityPinSalt,
            securityPinHash: stored.securityPinHash,
            autoMatchResolution: stored.autoMatchResolutionOptIn ?? false,
            autoSyncClipboard: stored.autoSyncClipboard ?? true,
            autoCheckUpdates: stored.autoCheckUpdates ?? true,
            ignoredUpdateVersion: stored.ignoredUpdateVersion,
            replayBufferEnabled: stored.replayBufferEnabled ?? false,
            replayDurationSeconds: AppSettings.normalizeReplayDurationSeconds(stored.replayDurationSeconds),
            replayMaxMemoryMb: AppSettings.normalizeReplayMaxMemoryMb(stored.replayMaxMemoryMb),
            screenshotCopyToClipboard: stored.screenshotCopyToClipboard ?? true,
            liteConsoleFilesEnabled: stored.liteConsoleFilesEnabled ?? LiteConsolePolicy.defaultFilesEnabled,
            liteConsoleProcessesEnabled: stored.liteConsoleProcessesEnabled ?? LiteConsolePolicy.defaultProcessesEnabled,
            liteConsoleTerminalEnabled: stored.liteConsoleTerminalEnabled ?? LiteConsolePolicy.defaultTerminalEnabled,
            liveThumbnailEnabled: stored.liveThumbnailEnabled ?? LiteConsolePolicy.defaultLiveThumbnailEnabled
        )
    }

    public func save(_ settings: AppSettings) throws {
        _ = try settings.defaultStream?.validate()
        if let et = settings.easyTier, et.enabled {
            _ = try EasyTierConfig.validate(et)
        }

        var normalized = settings
        normalized.directP2P = try Self.normalizeDirectP2POnSave(
            settings.directP2P,
            keyDirectoryOverride: secretKeyDirectoryOverride
        )
        normalized.directP2PCachedDevices = Self.normalizeCachedDevices(
            settings.directP2PCachedDevices?.map { Optional($0) }
        )
        normalized.publicRelayCache = Self.normalizePublicRelayCache(settings.publicRelayCache)
        normalized.replayDurationSeconds = AppSettings.normalizeReplayDurationSeconds(settings.replayDurationSeconds)
        normalized.replayMaxMemoryMb = AppSettings.normalizeReplayMaxMemoryMb(settings.replayMaxMemoryMb)

        let fm = FileManager.default
        let dir = settingsURL.deletingLastPathComponent()
        try fm.createDirectory(at: dir, withIntermediateDirectories: true)

        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
        let data = try encoder.encode(normalized)

        let tempURL = dir.appendingPathComponent(".\(settingsURL.lastPathComponent).\(UUID().uuidString).tmp")
        defer { try? fm.removeItem(at: tempURL) }

        try data.write(to: tempURL, options: .atomic)
        if fm.fileExists(atPath: settingsURL.path) {
            _ = try fm.replaceItemAt(settingsURL, withItemAt: tempURL)
        } else {
            try fm.moveItem(at: tempURL, to: settingsURL)
        }
    }

    // MARK: - Direct P2P Normalization

    private static func normalizeDirectP2POnLoad(_ raw: DirectP2PConfig?) -> DirectP2PConfig? {
        guard let raw else { return nil }

        var normalizedLabel: String? = nil
        if let rawLabel = raw.label, !rawLabel.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            let strippedScalars = rawLabel.trimmingCharacters(in: .whitespacesAndNewlines).unicodeScalars.filter { scalar in
                let v = scalar.value
                return !(v < 0x20 || (v >= 0x7F && v <= 0x9F))
            }
            let cleaned = String(String.UnicodeScalarView(strippedScalars)).trimmingCharacters(in: .whitespacesAndNewlines)
            if !cleaned.isEmpty {
                normalizedLabel = cleaned.count > DirectP2PInviteUri.maxLabelLength
                    ? String(cleaned.prefix(DirectP2PInviteUri.maxLabelLength))
                    : cleaned
            }
        }

        var normalizedPeers: [String]? = nil
        if let rawPeers = raw.peerUrls, !rawPeers.isEmpty {
            var validPeers: [String] = []
            validPeers.reserveCapacity(rawPeers.count)
            var seen = Set<String>()
            for item in rawPeers {
                let trimmed = item.trimmingCharacters(in: .whitespacesAndNewlines)
                guard !trimmed.isEmpty else { continue }
                if let validated = try? EasyTierConfig.validatePeerUrl(trimmed),
                   !validated.isEmpty,
                   seen.insert(validated.lowercased()).inserted {
                    validPeers.append(validated)
                }
            }
            if !validPeers.isEmpty {
                normalizedPeers = validPeers
            }
        }

        var copy = raw
        copy.label = normalizedLabel
        copy.networkName = raw.networkName.trimmingCharacters(in: .whitespacesAndNewlines)
        copy.peerUrls = normalizedPeers
        return copy
    }

    private static func normalizeDirectP2POnSave(
        _ raw: DirectP2PConfig?,
        keyDirectoryOverride: URL?
    ) throws -> DirectP2PConfig? {
        guard let raw else { return nil }

        let normalizedLabel = try DirectP2PInviteUri.normalizeLabel(raw.label)
        let normalizedPeers = try DirectP2PConfig.normalizePeerUrls(raw.peerUrls)
        var networkName = raw.networkName.trimmingCharacters(in: .whitespacesAndNewlines)

        if raw.enabled && !networkName.isEmpty {
            networkName = try EasyTierConfig.validateNetworkToken(networkName)
        }

        var copy = raw
        copy.label = normalizedLabel
        copy.networkName = networkName
        copy.peerUrls = normalizedPeers.isEmpty ? nil : normalizedPeers
        return try copy.ensureSecretProtected(keyDirectoryOverride: keyDirectoryOverride)
    }

    private static func normalizeCachedDevices(
        _ raw: [DirectP2PCachedDevice?]?
    ) -> [DirectP2PCachedDevice]? {
        guard let raw, !raw.isEmpty else { return nil }

        var byLowerKey: [String: DirectP2PCachedDevice] = [:]
        for maybeEntry in raw {
            guard let entry = maybeEntry else { continue }
            let key = entry.deviceKey.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !key.isEmpty else { continue }

            let trimmedName = entry.deviceName.trimmingCharacters(in: .whitespacesAndNewlines)
            let trimmedIp = entry.lastVirtualIpv4?.trimmingCharacters(in: .whitespacesAndNewlines)
            let trimmedVersion = entry.agentVersion?.trimmingCharacters(in: .whitespacesAndNewlines)
            let trimmedSummary = entry.hardwareSummary?.trimmingCharacters(in: .whitespacesAndNewlines)

            let normalizedEntry = DirectP2PCachedDevice(
                deviceKey: key,
                deviceName: trimmedName.isEmpty ? key : trimmedName,
                lastVirtualIpv4: (trimmedIp?.isEmpty == false) ? trimmedIp : nil,
                lastSeenUtc: entry.lastSeenUtc,
                sunshinePort: (1...65535).contains(entry.sunshinePort)
                    ? entry.sunshinePort
                    : DirectP2PCachedDevice.defaultSunshinePort,
                agentPort: (1...65535).contains(entry.agentPort)
                    ? entry.agentPort
                    : DirectP2PCachedDevice.defaultAgentPort,
                securityPinRequired: entry.securityPinRequired,
                supportsLiteConsole: entry.supportsLiteConsole,
                agentVersion: (trimmedVersion?.isEmpty == false) ? trimmedVersion : nil,
                hardwareSummary: (trimmedSummary?.isEmpty == false) ? trimmedSummary : nil
            )

            let lowerKey = key.lowercased()
            if let existing = byLowerKey[lowerKey], normalizedEntry.lastSeenUtc < existing.lastSeenUtc {
                continue
            }
            byLowerKey[lowerKey] = normalizedEntry
        }

        if byLowerKey.isEmpty {
            return nil
        }

        return byLowerKey.values.sorted { a, b in
            if a.lastSeenUtc != b.lastSeenUtc {
                return a.lastSeenUtc > b.lastSeenUtc
            }
            return a.deviceKey.caseInsensitiveCompare(b.deviceKey) == .orderedAscending
        }
    }

    private static func normalizePublicRelayCache(_ raw: PublicRelayCache?) -> PublicRelayCache? {
        guard let raw, !raw.peers.isEmpty else { return nil }

        var valid: [PublicRelayPeerEntry] = []
        valid.reserveCapacity(raw.peers.count)
        var seen = Set<String>()

        for entry in raw.peers {
            let trimmedUrl = entry.url.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmedUrl.isEmpty else { continue }
            if let validatedUrl = try? EasyTierConfig.validatePeerUrl(trimmedUrl),
               !validatedUrl.isEmpty,
               seen.insert(validatedUrl.lowercased()).inserted {
                let trimmedLabel = entry.label.trimmingCharacters(in: .whitespacesAndNewlines)
                let trimmedRegion = entry.region?.trimmingCharacters(in: .whitespacesAndNewlines)
                valid.append(PublicRelayPeerEntry(
                    url: validatedUrl,
                    label: trimmedLabel.isEmpty ? validatedUrl : trimmedLabel,
                    region: (trimmedRegion?.isEmpty == false) ? trimmedRegion : nil,
                    enabledByDefault: entry.enabledByDefault
                ))
            }
        }

        if valid.isEmpty {
            return nil
        }

        let trimmedSource = raw.sourceUrl?.trimmingCharacters(in: .whitespacesAndNewlines)
        return PublicRelayCache(
            peers: valid,
            fetchedAtUtc: raw.fetchedAtUtc,
            sourceUrl: (trimmedSource?.isEmpty == false) ? trimmedSource : nil
        )
    }
}
