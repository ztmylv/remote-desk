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
}

public final class SettingsStore: @unchecked Sendable {
    public let settingsURL: URL

    public convenience init() {
        self.init(url: Self.getDefaultSettingsURL())
    }

    public init(url: URL) {
        self.settingsURL = url
    }

    public init(path: String) {
        self.settingsURL = URL(fileURLWithPath: path)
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

        let fm = FileManager.default
        let dir = settingsURL.deletingLastPathComponent()
        try fm.createDirectory(at: dir, withIntermediateDirectories: true)

        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
        let data = try encoder.encode(settings)

        let tempURL = dir.appendingPathComponent(".\(settingsURL.lastPathComponent).\(UUID().uuidString).tmp")
        defer { try? fm.removeItem(at: tempURL) }

        try data.write(to: tempURL, options: .atomic)
        if fm.fileExists(atPath: settingsURL.path) {
            _ = try fm.replaceItemAt(settingsURL, withItemAt: tempURL)
        } else {
            try fm.moveItem(at: tempURL, to: settingsURL)
        }
    }
}
