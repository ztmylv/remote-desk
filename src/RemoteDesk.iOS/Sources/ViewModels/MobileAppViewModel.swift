import Foundation
import SwiftUI
import UIKit
import Metal
import CoreMedia
import VideoToolbox
import Combine
import RemoteDeskCore

// MARK: - Unified Device & Peer Row Models

public struct UnifiedDeviceItem: Identifiable, Equatable, Sendable {
    public let uniqueKey: String
    public let isCloudSynced: Bool
    public let isDirectP2P: Bool
    public let syncedDevice: SyncedDeviceInfo?
    public let directP2PDevice: DirectP2PDiscoveredDevice?
    public let manualProfile: DeviceProfile?
    public let displayName: String
    public let primaryHost: String
    public let targetSubtitle: String
    public let osBadge: String?
    public let isOnline: Bool
    public let isPublicRelay: Bool
    public let linkBadgeText: String
    public let linkBadgeTone: RDStatusBadge.Tone
    public let isBusy: Bool
    public let busyDetail: String?
    public let streamOptions: StreamOptions
    public let streamAppName: String
    public let securityPinRequired: Bool
    public let deviceKey: String?

    public var id: String { uniqueKey }

    public init(
        uniqueKey: String,
        isCloudSynced: Bool,
        isDirectP2P: Bool = false,
        syncedDevice: SyncedDeviceInfo?,
        directP2PDevice: DirectP2PDiscoveredDevice? = nil,
        manualProfile: DeviceProfile?,
        displayName: String,
        primaryHost: String,
        targetSubtitle: String,
        osBadge: String?,
        isOnline: Bool,
        isPublicRelay: Bool = false,
        linkBadgeText: String,
        linkBadgeTone: RDStatusBadge.Tone,
        isBusy: Bool,
        busyDetail: String?,
        streamOptions: StreamOptions,
        streamAppName: String,
        securityPinRequired: Bool,
        deviceKey: String?
    ) {
        self.uniqueKey = uniqueKey
        self.isCloudSynced = isCloudSynced
        self.isDirectP2P = isDirectP2P
        self.syncedDevice = syncedDevice
        self.directP2PDevice = directP2PDevice
        self.manualProfile = manualProfile
        self.displayName = displayName
        self.primaryHost = primaryHost
        self.targetSubtitle = targetSubtitle
        self.osBadge = osBadge
        self.isOnline = isOnline
        self.isPublicRelay = isPublicRelay
        self.linkBadgeText = linkBadgeText
        self.linkBadgeTone = linkBadgeTone
        self.isBusy = isBusy
        self.busyDetail = busyDetail
        self.streamOptions = streamOptions
        self.streamAppName = streamAppName
        self.securityPinRequired = securityPinRequired
        self.deviceKey = deviceKey
    }

    public func toDeviceProfile(overrideHost: String? = nil) -> DeviceProfile {
        if let manualProfile, overrideHost == nil {
            return manualProfile
        }
        let host = overrideHost ?? primaryHost
        return (try? DeviceProfile.create(
            name: displayName,
            hostAddress: host.isEmpty ? "127.0.0.1" : host,
            stream: streamOptions,
            streamAppName: streamAppName
        )) ?? (try! DeviceProfile.create(name: "远程设备", hostAddress: "127.0.0.1"))
    }
}

public struct EasyTierPeerRow: Identifiable, Equatable, Sendable {
    public let id: String
    public let peer: EasyTierPeerInfo
    public let isSelf: Bool
    public let classification: PeerClassification
    public let displayHostname: String
    public let displayVirtualIpv4: String
    public let connectionBadgeText: String
    public let connectionBadgeTone: RDStatusBadge.Tone
    public let latencyText: String
    public let protocolText: String

    public var canAddAsDevice: Bool { classification.state == .canAdd }
    public var isAlreadyAdded: Bool {
        classification.state == .alreadySynced || classification.state == .alreadyLocal
    }
}

public struct AgentPeerSessionContext: Sendable {
    public let agentPort: Int
    public let agentAuthKey: String

    public init(agentPort: Int, agentAuthKey: String) {
        self.agentPort = agentPort
        self.agentAuthKey = agentAuthKey
    }
}

public struct RemoteSessionLockContext: Sendable {
    public let localDeviceKey: String
    public let localDeviceName: String
    public let targetDeviceKey: String?
    public let syncServerUrl: String?
    public let syncSessionToken: String?
    public let syncServerCertThumbprint: String?
    public let onSyncedDevicesUpdated: (@Sendable ([SyncedDeviceInfo]) -> Void)?

    public init(
        localDeviceKey: String,
        localDeviceName: String,
        targetDeviceKey: String?,
        syncServerUrl: String?,
        syncSessionToken: String?,
        syncServerCertThumbprint: String?,
        onSyncedDevicesUpdated: (@Sendable ([SyncedDeviceInfo]) -> Void)?
    ) {
        self.localDeviceKey = localDeviceKey
        self.localDeviceName = localDeviceName
        self.targetDeviceKey = targetDeviceKey
        self.syncServerUrl = syncServerUrl
        self.syncSessionToken = syncSessionToken
        self.syncServerCertThumbprint = syncServerCertThumbprint
        self.onSyncedDevicesUpdated = onSyncedDevicesUpdated
    }
}

public struct ActiveMobileSessionLaunch: Identifiable, Sendable {
    public let id: String = UUID().uuidString
    public let device: DeviceProfile
    public let targetHost: String
    public let linkHint: String
    public let usingEasyTierTunnel: Bool
    public let isPublicRelay: Bool
    public let targetVirtualIp: String?
    public let targetSunshinePort: Int
    public let targetAgentPort: Int
    public let peerContext: AgentPeerSessionContext?
    public let lockContext: RemoteSessionLockContext?
}

public struct TlsFingerprintMismatchPrompt: Identifiable, Equatable, Sendable {
    public let id: String = UUID().uuidString
    public let expectedThumbprint: String
    public let actualThumbprint: String
}

public struct IOSLiteConsoleTarget: Identifiable, Sendable {
    public let id: String = UUID().uuidString
    public let deviceName: String
    public let deviceKey: String?
    public let targetHost: String
    public let linkHint: String
    public let agentPort: Int
    public let agentAuthKey: String
    public let controllerDeviceKey: String
    public let controllerDeviceName: String
    public let peerInfo: AgentPeerInfoDto?
    public let initialMetrics: HardwareMetricsSnapshot?

    public init(
        deviceName: String,
        deviceKey: String?,
        targetHost: String,
        linkHint: String,
        agentPort: Int,
        agentAuthKey: String,
        controllerDeviceKey: String,
        controllerDeviceName: String,
        peerInfo: AgentPeerInfoDto?,
        initialMetrics: HardwareMetricsSnapshot?
    ) {
        self.deviceName = deviceName
        self.deviceKey = deviceKey
        self.targetHost = targetHost
        self.linkHint = linkHint
        self.agentPort = agentPort
        self.agentAuthKey = agentAuthKey
        self.controllerDeviceKey = controllerDeviceKey
        self.controllerDeviceName = controllerDeviceName
        self.peerInfo = peerInfo
        self.initialMetrics = initialMetrics
    }
}

public struct IOSPendingQuickSendFile: Identifiable, Equatable, Sendable {
    public let id: String = UUID().uuidString
    public let localFileURL: URL
    public let fileName: String
    public let sizeBytes: Int64
    public let isTemporaryCopy: Bool

    public init(
        localFileURL: URL,
        fileName: String,
        sizeBytes: Int64,
        isTemporaryCopy: Bool = true
    ) {
        self.localFileURL = localFileURL
        self.fileName = fileName
        self.sizeBytes = sizeBytes
        self.isTemporaryCopy = isTemporaryCopy
    }
}

// MARK: - Main iOS App ViewModel

@MainActor
public final class MobileAppViewModel: ObservableObject {
    public static let appVersion = AgentIpcConstants.agentVersion

    private static let themeModeDefaultsKey = "com.remotedesk.ios.themeMode"
    private static let touchModeDefaultsKey = "com.remotedesk.ios.defaultTouchMode"
    private static let hudVisibleDefaultsKey = "com.remotedesk.ios.hudVisibleByDefault"
    private static let preferLandscapeDefaultsKey = "com.remotedesk.ios.preferLandscapeSession"
    private static let trackpadSensDefaultsKey = "com.remotedesk.ios.trackpadSensitivity"
    private static let statusDisplayModeDefaultsKey = "com.remotedesk.ios.sessionStatusDisplayMode"
    private static let capsuleDockEdgeDefaultsKey = "com.remotedesk.ios.capsuleDockEdge"
    private static let capsuleAlongEdgeDefaultsKey = "com.remotedesk.ios.capsuleAlongEdgeFraction"

    // MARK: - Core Services
    private let settingsStore = SettingsStore()
    private let syncApi = SyncApiClient()
    private let peerClient = AgentPeerClient()
    private let autoPairOrchestrator: AutoPairOrchestrator
    private let easyTierBridge = EasyTierFfiBridge.shared
    private let updateService = AppUpdateService()
    private var cachedIdentity: GameStreamIdentity?

    // MARK: - Navigation & Theme
    @Published public var themeMode: AppThemeMode = .system {
        didSet {
            guard !isBootstrappingInitialState else { return }
            UserDefaults.standard.set(themeMode.rawValue, forKey: Self.themeModeDefaultsKey)
            settings.useDarkTheme = (themeMode == .dark)
            MobileThemeApplier.apply(themeMode)
            persistSettingsQuietly()
        }
    }
    @Published public var bannerMessage: String?
    @Published public var bannerTone: RDStatusBadge.Tone = .accent

    // MARK: - Settings & Capabilities
    @Published public var settings: AppSettings = AppSettings()
    @Published public var streamCoreAvailable: Bool = false
    @Published public var easyTierAvailable: Bool = false
    @Published public var supportedCodecMask: UInt32 = StreamViewportMapper.codecMaskH264
    @Published public var codecCapabilityHint: String = "本机解码支持：检测中…"

    @Published public var defaultTouchMode: IOSTouchMode = .directTouch {
        didSet {
            guard !isBootstrappingInitialState else { return }
            UserDefaults.standard.set(defaultTouchMode.rawValue, forKey: Self.touchModeDefaultsKey)
        }
    }
    @Published public var hudVisibleByDefault: Bool = false {
        didSet {
            guard !isBootstrappingInitialState else { return }
            UserDefaults.standard.set(hudVisibleByDefault, forKey: Self.hudVisibleDefaultsKey)
        }
    }
    @Published public var preferLandscapeSession: Bool = true {
        didSet {
            guard !isBootstrappingInitialState else { return }
            UserDefaults.standard.set(preferLandscapeSession, forKey: Self.preferLandscapeDefaultsKey)
        }
    }
    @Published public var trackpadSensitivity: Double = 1.25 {
        didSet {
            guard !isBootstrappingInitialState else { return }
            UserDefaults.standard.set(trackpadSensitivity, forKey: Self.trackpadSensDefaultsKey)
        }
    }
    @Published public var sessionStatusDisplayMode: MobileSessionStatusDisplayMode = .floatingCapsule {
        didSet {
            guard !isBootstrappingInitialState else { return }
            UserDefaults.standard.set(sessionStatusDisplayMode.rawValue, forKey: Self.statusDisplayModeDefaultsKey)
        }
    }
    @Published public var capsuleDockState: MobileCapsuleDockState = .defaultState {
        didSet {
            guard !isBootstrappingInitialState else { return }
            UserDefaults.standard.set(capsuleDockState.edge.rawValue, forKey: Self.capsuleDockEdgeDefaultsKey)
            UserDefaults.standard.set(capsuleDockState.alongEdgeFraction, forKey: Self.capsuleAlongEdgeDefaultsKey)
        }
    }
    @Published public private(set) var supportsDynamicIsland: Bool = false

    public var effectiveSessionStatusDisplayMode: MobileSessionStatusDisplayMode {
        MobileCapsuleLayoutPolicy.resolveEffectiveDisplayMode(
            preferred: sessionStatusDisplayMode,
            supportsDynamicIsland: supportsDynamicIsland
        )
    }

    public func updateCapsuleDockState(_ state: MobileCapsuleDockState) {
        let clamped = MobileCapsuleDockState(edge: state.edge, alongEdgeFraction: state.alongEdgeFraction)
        if capsuleDockState != clamped {
            capsuleDockState = clamped
        }
    }

    public func refreshDynamicIslandSupport() {
        let supported = IOSDeviceHardwareInfo.supportsDynamicIsland()
        if supportsDynamicIsland != supported {
            supportsDynamicIsland = supported
        }
    }

    // MARK: - Devices & Pairing State
    @Published public var syncedDevices: [SyncedDeviceInfo] = []
    @Published public var unifiedDevices: [UnifiedDeviceItem] = []
    @Published public var selectedDeviceKey: String?
    @Published public var deviceSearchText: String = ""
    @Published public var activeStreamOptions: StreamOptions = StreamOptions.fromPreset(.high2K)

    @Published public var isPresentingDeviceSheet: Bool = false
    @Published public var editingManualDevice: DeviceProfile?
    @Published public var pendingDeleteDevice: UnifiedDeviceItem?
    @Published public var isDeletingDevice: Bool = false
    private var syncMutationVersion: UInt64 = 0

    @Published public var renamingDeviceItem: UnifiedDeviceItem?
    @Published public var renameDeviceInput: String = ""

    @Published public var securityPinPromptDevice: UnifiedDeviceItem?
    @Published public var securityPinPromptHint: String = "目标设备已启用独立安全密码，请输入安全密码后继续连接："
    @Published public var connectSecurityPinInput: String = ""

    @Published public var manualPairPin: String?
    @Published public var manualPairDeviceName: String?
    @Published public var isConnectingOrPairing: Bool = false
    @Published public var connectingStatusMessage: String?

    // MARK: - Phase 2 Lite Console & Zero-.appex Quick Send
    @Published public var activeLiteConsoleTarget: IOSLiteConsoleTarget?
    @Published public var isOpeningLiteConsole: Bool = false
    @Published public var pendingQuickSendFile: IOSPendingQuickSendFile?

    @Published public var activeSessionLaunch: ActiveMobileSessionLaunch? {
        didSet {
            if oldValue != nil && activeSessionLaunch == nil {
                handleRemoteSessionEnded()
            }
        }
    }

    // MARK: - App Updates State
    @Published public var latestReleaseResult: ReleaseCheckResult?
    @Published public var updatePromptRelease: ReleaseCheckResult?
    @Published public var isPresentingUpdatePrompt: Bool = false
    @Published public var isCheckingUpdate: Bool = false
    @Published public var hasPendingDeferredUpdate: Bool = false
    @Published public var updateStatusText: String = "点击「检查更新」检测 GitHub 最新 iOS (.ipa) 发行版。"
    @Published public var updateRepoInput: String = AppUpdateService.defaultRepository

    // MARK: - Network Mode & Serverless DirectP2P State
    @Published public var activeNetworkMode: NetworkMode = .directP2P
    @Published public var directP2PDiscoveredDevices: [DirectP2PDiscoveredDevice] = []
    @Published public var isDiscoveringDirectP2P: Bool = false
    @Published public var isRefreshingPublicRelays: Bool = false
    @Published public var directP2PFeedback: String?
    @Published public var directP2PFeedbackIsError: Bool = false
    @Published public var directP2PLabelInput: String = ""
    @Published public var directP2PNetworkNameInput: String = ""
    @Published public var directP2PNetworkSecretInput: String = ""
    @Published public var directP2PUseBuiltinPeers: Bool = true
    @Published public var directP2PCustomPeerUrls: [String] = []
    @Published public var directP2PNewPeerUrlInput: String = ""
    @Published public var directP2PRouteMode: EasyTierRouteMode = .autoDirect
    @Published public var directP2PImportUriInput: String = ""
    @Published public var publicRelayFeedback: String?
    @Published public var isPresentingDirectP2PQRCode: Bool = false
    @Published public var isPresentingDirectP2PQRScanner: Bool = false
    @Published public var isPresentingDirectP2PImportSheet: Bool = false
    @Published public var pendingAutoConnectTarget: DirectP2PInviteTargetHost?
    @Published public var pendingAutoConnectStatusText: String?
    @Published public var highlightedTargetDeviceKey: String?
    @Published public var switchToDevicesTabToken: UUID?

    // MARK: - Network & Account Sync
    @Published public var isRegisterMode: Bool = false
    @Published public var syncServerUrlInput: String = ""
    @Published public var syncUsernameInput: String = ""
    @Published public var syncPasswordInput: String = ""
    @Published public var syncInviteCodeInput: String = ""
    @Published public var isAuthBusy: Bool = false
    @Published public var isSyncingDevices: Bool = false
    @Published public var syncAccountFeedback: String?
    @Published public var syncAccountFeedbackIsError: Bool = false
    @Published public var showResetTlsTrustButton: Bool = false
    @Published public var pendingTlsMismatchPrompt: TlsFingerprintMismatchPrompt?

    // MARK: - EasyTier No-Tun Mesh State
    @Published public var easyTierRunning: Bool = false
    @Published public var easyTierVirtualIpv4: String?
    @Published public var easyTierDetailMessage: String = "EasyTier no-tun 隧道待命"
    @Published public var easyTierPeerRows: [EasyTierPeerRow] = []
    @Published public var manualEasyTierPeerUrl: String = ""
    @Published public var manualEasyTierNetworkName: String = ""
    @Published public var manualEasyTierSecret: String = ""
    @Published public var manualEasyTierVirtualIpv4: String = ""
    @Published public var manualEasyTierAutoAssign: Bool = true
    @Published public var easyTierRouteMode: EasyTierRouteMode = .autoDirect
    @Published public var easyTierFeedback: String?
    @Published public var localNetworkInfo: LocalNetworkInfo = LocalNetworkInfo(hostName: UIDevice.current.name, ipv4Addresses: [], ipv6Addresses: [])
    @Published public var localHostRenameInput: String = ""

    private var activeTunnelTargetIp: String?
    private var activeTunnelSunshinePort: Int = 47989
    private var activeTunnelAgentPort: Int = AgentIpcConstants.defaultAgentPort
    private var activeTunnelRouteMode: EasyTierRouteMode?
    private var activeTunnelNetworkMode: NetworkMode?
    private var tunnelConfigGeneration: UInt64 = 0
    private var directP2PDiscoveryGeneration: UInt64 = 0
    private var lastDirectP2PDiscoveryAt: Date = .distantPast
    private var lastRouteFailureReason: String?
    private var lastAgentProbeError: String?
    private var heartbeatTimer: Timer?
    private var isBootstrappingInitialState: Bool = false
    private var hasCompletedInitialSceneBoot: Bool = false
    private var isStartingEasyTier: Bool = false
    private var easyTierRouteRefreshTask: Task<Void, Never>?
    private var runtimeRefreshTask: Task<Void, Never>?
    private var lastRuntimeRefreshStartedAt: Date = .distantPast
    private var dismissedUpdateSessionVersion: String?
    private var pendingDeferredUpdateRelease: ReleaseCheckResult?
    private var hasTriggeredStartupUpdateCheck: Bool = false
    private var startupUpdateCheckTask: Task<Void, Never>?
    private var deferredUpdateResumeTask: Task<Void, Never>?
    private var pendingAutoConnectGeneration: UInt64 = 0
    private var pendingAutoConnectTask: Task<Void, Never>?
    private var pendingAutoConnectTriggered: Bool = false

    public init() {
        self.autoPairOrchestrator = AutoPairOrchestrator(peerClient: peerClient)
        loadInitialState()
    }

    deinit {
        heartbeatTimer?.invalidate()
        runtimeRefreshTask?.cancel()
        startupUpdateCheckTask?.cancel()
        deferredUpdateResumeTask?.cancel()
        pendingAutoConnectTask?.cancel()
    }

    // MARK: - Computed Properties

    public var isLoggedIn: Bool {
        guard let acct = settings.account,
              !acct.serverUrl.isEmpty,
              !acct.username.isEmpty,
              let token = SecretProtector.tryUnprotect(acct.protectedSessionToken),
              !token.isEmpty else {
            return false
        }
        return true
    }

    public var hasUnreadableLegacySession: Bool {
        guard let acct = settings.account,
              !acct.serverUrl.isEmpty,
              !acct.username.isEmpty,
              !acct.protectedSessionToken.isEmpty else {
            return false
        }
        return SecretProtector.tryUnprotect(acct.protectedSessionToken)?.isEmpty ?? true
    }

    public var localDeviceKey: String {
        let resolved = StableDeviceKeyStore.resolveOrCreateKey(settingsKey: settings.localDeviceKey)
        if settings.localDeviceKey != resolved {
            settings.localDeviceKey = resolved
            persistSettingsQuietly()
        }
        return resolved
    }

    public var localDisplayName: String {
        DeviceIdentityHelper.getEffectiveLocalDeviceName(
            configuredLocalName: settings.localDeviceName,
            osHostName: UIDevice.current.name
        )
    }

    public var isDirectP2PMode: Bool {
        activeNetworkMode == .directP2P
    }

    public var isCloudSyncMode: Bool {
        activeNetworkMode == .cloudSync
    }

    /// Two-way mutually exclusive UI mode selector (`directP2P` vs `cloudSync`).
    /// Legacy `.manual` installations default to displaying the `.directP2P` tab until switched.
    public var selectedNetworkPanelMode: NetworkMode {
        activeNetworkMode == .cloudSync ? .cloudSync : .directP2P
    }

    public func activeDirectP2PPlaintextSecret() -> String? {
        guard let d2p = settings.directP2P, d2p.hasCredentials else { return nil }
        return d2p.tryUnprotectNetworkSecret()
    }

    public var hasDirectP2PConfig: Bool {
        guard let d2p = settings.directP2P, d2p.hasCredentials else { return false }
        return d2p.tryUnprotectNetworkSecret() != nil
    }

    public var activeDirectP2PInviteUri: String? {
        guard let d2p = settings.directP2P,
              let secret = d2p.tryUnprotectNetworkSecret() else {
            return nil
        }
        return try? DirectP2PInviteUri.format(
            config: d2p,
            plaintextNetworkSecret: secret,
            includeCustomPeers: true
        )
    }

    public var maskedDirectP2PInviteUri: String {
        DirectP2PInviteUri.maskForDisplay(activeDirectP2PInviteUri)
    }

    public var activeDirectP2PAgentAuthKey: String? {
        guard let d2p = settings.directP2P,
              let secret = d2p.tryUnprotectNetworkSecret() else {
            return nil
        }
        return try? DirectP2PKeyDeriver.deriveAgentAuthKey(
            networkName: d2p.networkName,
            networkSecret: secret
        )
    }

    public var activeAgentAuthKey: String? {
        switch activeNetworkMode {
        case .directP2P:
            return activeDirectP2PAgentAuthKey
        case .cloudSync:
            let key = settings.account?.meshConfig?.agentAuthKey.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            return key.isEmpty ? nil : key
        case .manual:
            if let key = settings.account?.meshConfig?.agentAuthKey.trimmingCharacters(in: .whitespacesAndNewlines), !key.isEmpty {
                return key
            }
            return activeDirectP2PAgentAuthKey
        }
    }

    public var activePublicRelayPeers: [PublicRelayPeerEntry] {
        PublicRelayCatalog.getActivePublicPeers(cache: settings.publicRelayCache)
    }

    public var cachedRemotePublicPeerUrls: [String]? {
        settings.publicRelayCache?.peers
            .filter(\.enabledByDefault)
            .map(\.url)
    }

    public var effectiveDirectP2PPeerUrls: [String] {
        if let d2p = settings.directP2P {
            return PublicRelayCatalog.mergeEffectivePeerUrls(
                config: d2p,
                cache: settings.publicRelayCache
            )
        }
        return PublicRelayCatalog.mergeEffectivePeerUrls(
            useBuiltinPublicPeers: directP2PUseBuiltinPeers,
            customPeerUrls: directP2PCustomPeerUrls,
            cachedRemotePublicPeerUrls: cachedRemotePublicPeerUrls
        )
    }

    public var isUsingPublicRelayPeers: Bool {
        if let d2p = settings.directP2P {
            return PublicRelayCatalog.usesPublicRelayPeers(config: d2p, cache: settings.publicRelayCache)
        }
        return directP2PUseBuiltinPeers
    }

    public var onlineDirectP2PDeviceCount: Int {
        directP2PDiscoveredDevices.filter(\.isOnline).count
    }

    public var effectiveLocalVirtualIpv4: String? {
        if let v4 = easyTierVirtualIpv4, !v4.isEmpty {
            return v4
        }
        if activeNetworkMode == .cloudSync,
           let assigned = settings.account?.assignedVirtualIpv4, !assigned.isEmpty {
            return assigned
        }
        return nil
    }

    public var remoteSyncedDevices: [SyncedDeviceInfo] {
        let myKey = localDeviceKey
        return syncedDevices
            .filter {
                $0.isControllableDevice &&
                $0.deviceKey.caseInsensitiveCompare(myKey) != .orderedSame
            }
            .sorted { a, b in
                if a.isOnline != b.isOnline { return a.isOnline && !b.isOnline }
                return a.name.localizedCaseInsensitiveCompare(b.name) == .orderedAscending
            }
    }

    public var onlineRemoteDeviceCount: Int {
        remoteSyncedDevices.filter(\.isOnline).count
    }

    public var filteredDevices: [UnifiedDeviceItem] {
        let query = deviceSearchText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !query.isEmpty else { return unifiedDevices }
        return unifiedDevices.filter {
            $0.displayName.localizedCaseInsensitiveContains(query) ||
            $0.primaryHost.localizedCaseInsensitiveContains(query) ||
            $0.targetSubtitle.localizedCaseInsensitiveContains(query) ||
            ($0.osBadge?.localizedCaseInsensitiveContains(query) == true)
        }
    }

    public var selectedDevice: UnifiedDeviceItem? {
        guard let key = selectedDeviceKey else { return nil }
        return unifiedDevices.first(where: { $0.uniqueKey == key })
    }

    public var isInRemoteSession: Bool {
        activeSessionLaunch != nil || OrientationManager.shared.isSessionActive
    }

    public var hasAvailableUpdateBadge: Bool {
        UpdatePromptPolicy.shouldShowUpdateBadge(
            release: latestReleaseResult,
            ignoredUpdateVersion: settings.ignoredUpdateVersion
        )
    }

    // MARK: - Startup & Lifecycle

    private func loadInitialState() {
        isBootstrappingInitialState = true
        defer { isBootstrappingInitialState = false }

        do {
            settings = try settingsStore.load()
        } catch {
            settings = AppSettings()
            showBanner("读取本地配置失败，已使用默认配置。", tone: .warning)
        }

        if settings.localDeviceKey == nil || settings.localDeviceKey?.isEmpty == true {
            settings.localDeviceKey = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(16))
            persistSettingsQuietly()
        }

        if let savedRaw = UserDefaults.standard.string(forKey: Self.themeModeDefaultsKey),
           let savedMode = AppThemeMode(rawValue: savedRaw) {
            themeMode = savedMode
        } else {
            themeMode = settings.useDarkTheme ? .dark : .system
        }

        if let touchRaw = UserDefaults.standard.string(forKey: Self.touchModeDefaultsKey),
           let touch = IOSTouchMode(rawValue: touchRaw) {
            defaultTouchMode = touch
        }
        if UserDefaults.standard.object(forKey: Self.hudVisibleDefaultsKey) != nil {
            hudVisibleByDefault = UserDefaults.standard.bool(forKey: Self.hudVisibleDefaultsKey)
        }
        if UserDefaults.standard.object(forKey: Self.preferLandscapeDefaultsKey) != nil {
            preferLandscapeSession = UserDefaults.standard.bool(forKey: Self.preferLandscapeDefaultsKey)
        }
        let savedSens = UserDefaults.standard.double(forKey: Self.trackpadSensDefaultsKey)
        if savedSens >= 0.4 && savedSens <= 3.0 {
            trackpadSensitivity = savedSens
        }
        if let displayModeRaw = UserDefaults.standard.string(forKey: Self.statusDisplayModeDefaultsKey),
           let displayMode = MobileSessionStatusDisplayMode(rawValue: displayModeRaw) {
            sessionStatusDisplayMode = displayMode
        }
        let savedEdge = UserDefaults.standard.string(forKey: Self.capsuleDockEdgeDefaultsKey)
            .flatMap(MobileCapsuleEdge.init(rawValue:)) ?? .top
        let savedAlong: Double
        if UserDefaults.standard.object(forKey: Self.capsuleAlongEdgeDefaultsKey) != nil {
            savedAlong = UserDefaults.standard.double(forKey: Self.capsuleAlongEdgeDefaultsKey)
        } else {
            savedAlong = 0.5
        }
        capsuleDockState = MobileCapsuleDockState(edge: savedEdge, alongEdgeFraction: savedAlong)
        supportsDynamicIsland = IOSDeviceHardwareInfo.supportsDynamicIsland()

        activeStreamOptions = StreamOptions.normalize(settings.defaultStream)
        localHostRenameInput = localDisplayName
        updateRepoInput = (settings.updateRepository?.isEmpty == false)
            ? settings.updateRepository!
            : AppUpdateService.defaultRepository

        if let acct = settings.account {
            syncServerUrlInput = acct.serverUrl
            syncUsernameInput = acct.username
            showResetTlsTrustButton = (acct.serverCertThumbprint?.isEmpty == false)
        }
        activeNetworkMode = settings.effectiveNetworkMode
        syncDirectP2PFieldsFromSettings()
        syncManualEasyTierFieldsFromSettings()
        hydrateDirectP2PCachedDevicesForDisplay()
        rebuildUnifiedDevices()

        // Intentionally do NOT invoke network probes, ProcessInfo.hostName, dlopen/dlsym,
        // VideoToolbox, or EasyTier FFI during init() so SwiftUI renders frame 1 immediately.
        // Runtime startup runs asynchronously after MainTabView mounts and scenePhase == .active.
    }

    /// Called from `RemoteDeskIOSApp`'s `.task` after the root `MainTabView` is mounted.
    /// Waits for first-frame presentation before starting any local-network / EasyTier / cloud tasks
    /// so iOS never freezes on a white launch screen or stalls Local Network permission alerts.
    public func handleInitialSceneReady() async {
        MobileThemeApplier.apply(themeMode)
        refreshDynamicIslandSupport()
        await Task.yield()
        try? await Task.sleep(nanoseconds: 150_000_000)
        guard !Task.isCancelled else { return }

        hasCompletedInitialSceneBoot = true
        if UIApplication.shared.applicationState == .active {
            startBackgroundLoop()
            scheduleStartupUpdateCheckIfNeeded()
        }
    }

    public func handleSceneDidBecomeActive() {
        MobileThemeApplier.apply(themeMode)
        refreshDynamicIslandSupport()
        guard hasCompletedInitialSceneBoot else { return }
        startBackgroundLoop()
        scheduleStartupUpdateCheckIfNeeded()
        tryPresentPendingDeferredUpdateIfReady()
    }

    public func handleSceneDidEnterBackground() {
        heartbeatTimer?.invalidate()
        heartbeatTimer = nil
        runtimeRefreshTask?.cancel()
        runtimeRefreshTask = nil
        deferredUpdateResumeTask?.cancel()
        deferredUpdateResumeTask = nil
        if !hasTriggeredStartupUpdateCheck {
            startupUpdateCheckTask?.cancel()
            startupUpdateCheckTask = nil
        }
    }

    public func startBackgroundLoop() {
        heartbeatTimer?.invalidate()
        scheduleRuntimeRefresh(includeCloudSync: true, minInterval: 2.0)
        heartbeatTimer = Timer.scheduledTimer(withTimeInterval: 15.0, repeats: true) { [weak self] _ in
            Task { @MainActor [weak self] in
                guard let self, UIApplication.shared.applicationState == .active else { return }
                self.scheduleRuntimeRefresh(includeCloudSync: true, minInterval: 0)
            }
        }
    }

    private func scheduleRuntimeRefresh(includeCloudSync: Bool, minInterval: TimeInterval) {
        if runtimeRefreshTask != nil {
            return
        }
        let now = Date()
        if minInterval > 0 && now.timeIntervalSince(lastRuntimeRefreshStartedAt) < minInterval {
            return
        }
        lastRuntimeRefreshStartedAt = now
        runtimeRefreshTask = Task { [weak self] in
            guard let self else { return }
            defer { self.runtimeRefreshTask = nil }
            await self.refreshAllRuntimeState(includeCloudSync: includeCloudSync)
        }
    }

    public func refreshAllRuntimeState(includeCloudSync: Bool) async {
        await refreshLocalSystemInfoAsync()
        await refreshCapabilitiesAsync()
        guard !Task.isCancelled else { return }

        if activeNetworkMode == .cloudSync && includeCloudSync && isLoggedIn {
            await performCloudCheckin(silent: true)
        }
        guard !Task.isCancelled else { return }

        if UIApplication.shared.applicationState == .active {
            await ensureEasyTierStartedIfConfigured()
            await refreshEasyTierStatus()
            if activeNetworkMode == .directP2P && hasDirectP2PConfig {
                await discoverDirectP2PPeers(silent: true)
            }
        }
        rebuildUnifiedDevices()
    }

    public func refreshLocalSystemInfo() {
        localNetworkInfo = IOSLocalNetworkProbe.collectLocalNetworkInfo(hostName: UIDevice.current.name)
    }

    public func refreshLocalSystemInfoAsync() async {
        let hostName = UIDevice.current.name
        let info = await Task.detached(priority: .utility) {
            IOSLocalNetworkProbe.collectLocalNetworkInfo(hostName: hostName)
        }.value
        guard !Task.isCancelled else { return }
        localNetworkInfo = info
    }

    public func refreshCapabilities() {
        let scAvail = StreamCoreBridge.shared.isAvailable()
        streamCoreAvailable = scAvail
        let mask = StreamCoreBridge.shared.querySupportedCodecs()
        supportedCodecMask = mask
        let summary = StreamViewportMapper.formatCapabilitySummary(mask)
        codecCapabilityHint = scAvail ? "\(summary) · VideoToolbox" : "\(summary)（等待原生库就绪）"
        easyTierAvailable = easyTierBridge.isAvailable
    }

    public func refreshCapabilitiesAsync() async {
        let bridge = easyTierBridge
        let result = await Task.detached(priority: .utility) { () -> (Bool, UInt32, Bool) in
            let scAvail = StreamCoreBridge.shared.isAvailable()
            let mask = StreamCoreBridge.shared.querySupportedCodecs()
            let etAvail = bridge.isAvailable
            return (scAvail, mask, etAvail)
        }.value
        guard !Task.isCancelled else { return }

        let (scAvail, mask, etAvail) = result
        streamCoreAvailable = scAvail
        supportedCodecMask = mask
        let summary = StreamViewportMapper.formatCapabilitySummary(mask)
        codecCapabilityHint = scAvail ? "\(summary) · VideoToolbox" : "\(summary)（等待原生库就绪）"
        easyTierAvailable = etAvail
    }

    // MARK: - Banner Helpers

    public func showBanner(_ message: String, tone: RDStatusBadge.Tone = .accent) {
        bannerMessage = message
        bannerTone = tone
    }

    public func dismissBanner() {
        bannerMessage = nil
    }

    // MARK: - Device List & CRUD

    public func rebuildUnifiedDevices() {
        let myKey = localDeviceKey
        let aliases = settings.deviceAliases
        let peers = easyTierPeerRows.map(\.peer)
        var list: [UnifiedDeviceItem] = []
        var meshVirtualIps = Set<String>()

        if activeNetworkMode == .directP2P {
            for dev in directP2PDiscoveredDevices {
                if !dev.virtualIpv4.isEmpty {
                    meshVirtualIps.insert(dev.virtualIpv4.lowercased())
                }
                let displayName = Self.resolveAliasName(
                    deviceKey: dev.deviceKey,
                    fallback: dev.displayName,
                    aliases: aliases
                )
                let primaryHost = dev.virtualIpv4
                var subtitleParts: [String] = []
                if !dev.virtualIpv4.isEmpty { subtitleParts.append(dev.virtualIpv4) }
                if !dev.hostname.isEmpty && dev.hostname.caseInsensitiveCompare(displayName) != .orderedSame {
                    subtitleParts.append(dev.hostname)
                }
                if let hw = dev.hardwareSummary, !hw.isEmpty {
                    subtitleParts.append(hw)
                } else if !dev.isOnline {
                    subtitleParts.append("离线缓存")
                } else if let lat = dev.latencyMs {
                    subtitleParts.append(String(format: "%.0fms", lat))
                }
                let subtitle = subtitleParts.isEmpty ? "P2P 直连设备" : subtitleParts.joined(separator: " · ")

                let (badgeText, badgeTone, isBusy, busyDetail) = Self.resolveDirectP2PDeviceBadge(device: dev)

                list.append(UnifiedDeviceItem(
                    uniqueKey: "p2p:\(dev.deviceKey.lowercased())",
                    isCloudSynced: false,
                    isDirectP2P: true,
                    syncedDevice: nil,
                    directP2PDevice: dev,
                    manualProfile: nil,
                    displayName: displayName,
                    primaryHost: primaryHost,
                    targetSubtitle: subtitle,
                    osBadge: nil,
                    isOnline: dev.isOnline,
                    isPublicRelay: dev.isOnline && dev.isPublicRelay,
                    linkBadgeText: badgeText,
                    linkBadgeTone: badgeTone,
                    isBusy: isBusy,
                    busyDetail: busyDetail,
                    streamOptions: StreamOptions.normalize(settings.defaultStream),
                    streamAppName: DeviceProfile.defaultStreamAppName,
                    securityPinRequired: dev.securityPinRequired,
                    deviceKey: dev.deviceKey
                ))
            }
        } else if activeNetworkMode == .cloudSync {
            let sortedCloud = syncedDevices
                .filter {
                    $0.isControllableDevice &&
                    $0.deviceKey.caseInsensitiveCompare(myKey) != .orderedSame
                }
                .sorted { a, b in
                    if a.isOnline != b.isOnline { return a.isOnline && !b.isOnline }
                    let nameA = DeviceIdentityHelper.resolveSyncedDeviceDisplayName(
                        device: a, aliases: aliases, localDeviceKey: myKey, configuredLocalName: settings.localDeviceName
                    )
                    let nameB = DeviceIdentityHelper.resolveSyncedDeviceDisplayName(
                        device: b, aliases: aliases, localDeviceKey: myKey, configuredLocalName: settings.localDeviceName
                    )
                    return nameA.localizedCaseInsensitiveCompare(nameB) == .orderedAscending
                }

            for synced in sortedCloud {
                if !synced.virtualIpv4.isEmpty {
                    meshVirtualIps.insert(synced.virtualIpv4.lowercased())
                }
                let displayName = DeviceIdentityHelper.resolveSyncedDeviceDisplayName(
                    device: synced,
                    aliases: aliases,
                    localDeviceKey: myKey,
                    configuredLocalName: settings.localDeviceName
                )
                let osBadge = Self.parseOsBadge(synced.osVersion)
                let primaryHost = !synced.virtualIpv4.isEmpty
                    ? synced.virtualIpv4
                    : (synced.lanIpv4 ?? synced.hostname)

                var subtitleParts: [String] = []
                if !synced.virtualIpv4.isEmpty { subtitleParts.append(synced.virtualIpv4) }
                if let lan = synced.lanIpv4, !lan.isEmpty, lan != synced.virtualIpv4 {
                    subtitleParts.append("LAN \(lan)")
                }
                if let gpu = synced.gpuEncoder, !gpu.isEmpty {
                    subtitleParts.append(gpu)
                }
                let subtitle = subtitleParts.isEmpty ? synced.hostname : subtitleParts.joined(separator: " · ")

                let lockStatus = RemoteControlLockPolicy.parseStatus(synced.remoteControlState)
                let isControlledByMe = synced.controlledByDeviceKey?.caseInsensitiveCompare(myKey) == .orderedSame
                let (badgeText, badgeTone, isBusy, busyDetail) = Self.resolveCloudDeviceBadge(
                    synced: synced,
                    peers: peers,
                    lockStatus: lockStatus,
                    isControlledByMe: isControlledByMe
                )

                list.append(UnifiedDeviceItem(
                    uniqueKey: "cloud:\(synced.id)",
                    isCloudSynced: true,
                    isDirectP2P: false,
                    syncedDevice: synced,
                    directP2PDevice: nil,
                    manualProfile: nil,
                    displayName: displayName,
                    primaryHost: primaryHost,
                    targetSubtitle: subtitle,
                    osBadge: osBadge,
                    isOnline: synced.isOnline,
                    isPublicRelay: false,
                    linkBadgeText: badgeText,
                    linkBadgeTone: badgeTone,
                    isBusy: isBusy,
                    busyDetail: busyDetail,
                    streamOptions: StreamOptions.normalize(settings.defaultStream),
                    streamAppName: DeviceProfile.defaultStreamAppName,
                    securityPinRequired: synced.securityPinRequired,
                    deviceKey: synced.deviceKey
                ))
            }
        }

        for profile in settings.devices {
            if meshVirtualIps.contains(profile.hostAddress.lowercased()) &&
                profile.streamAppName.caseInsensitiveCompare(DeviceProfile.defaultStreamAppName) == .orderedSame {
                continue
            }
            let peerMatch = peers.first {
                !$0.isSelf && $0.virtualIpv4.caseInsensitiveCompare(profile.hostAddress) == .orderedSame
            }
            let badgeText: String
            let badgeTone: RDStatusBadge.Tone
            let isManualPublicRelay: Bool
            if let peerMatch {
                if peerMatch.connectionType == EasyTierPeerHelpers.connectionTypeP2P {
                    badgeText = "P2P"
                    badgeTone = .ready
                    isManualPublicRelay = false
                } else if peerMatch.connectionType == EasyTierPeerHelpers.connectionTypeRelay {
                    isManualPublicRelay = activeNetworkMode == .directP2P && isUsingPublicRelayPeers
                    badgeText = isManualPublicRelay ? "公共中继 · 带宽受限" : "中继"
                    badgeTone = .warning
                } else {
                    badgeText = "虚拟网"
                    badgeTone = .accent
                    isManualPublicRelay = false
                }
            } else {
                badgeText = "手动"
                badgeTone = .neutral
                isManualPublicRelay = false
            }

            list.append(UnifiedDeviceItem(
                uniqueKey: "local:\(profile.name):\(profile.hostAddress)",
                isCloudSynced: false,
                isDirectP2P: false,
                syncedDevice: nil,
                directP2PDevice: nil,
                manualProfile: profile,
                displayName: profile.name,
                primaryHost: profile.hostAddress,
                targetSubtitle: "\(profile.hostAddress) · \(profile.streamAppName)",
                osBadge: nil,
                isOnline: peerMatch != nil || !profile.hostAddress.isEmpty,
                isPublicRelay: isManualPublicRelay,
                linkBadgeText: badgeText,
                linkBadgeTone: badgeTone,
                isBusy: false,
                busyDetail: nil,
                streamOptions: StreamOptions.normalize(profile.stream),
                streamAppName: profile.streamAppName,
                securityPinRequired: false,
                deviceKey: nil
            ))
        }

        if let target = pendingAutoConnectTarget,
           let matched = findBestMatch(for: target, in: list),
           let idx = list.firstIndex(where: { $0.uniqueKey == matched.uniqueKey }) {
            if idx != 0 {
                let item = list.remove(at: idx)
                list.insert(item, at: 0)
            }
            highlightedTargetDeviceKey = matched.uniqueKey
            selectedDeviceKey = matched.uniqueKey
        } else if let hlKey = highlightedTargetDeviceKey,
                  let idx = list.firstIndex(where: { $0.uniqueKey == hlKey }) {
            if idx != 0 {
                let item = list.remove(at: idx)
                list.insert(item, at: 0)
            }
        }

        unifiedDevices = list
        if let key = selectedDeviceKey, let existing = list.first(where: { $0.uniqueKey == key }) {
            activeStreamOptions = existing.streamOptions
        } else {
            selectedDeviceKey = list.first?.uniqueKey
        }
    }

    public func presentAddDeviceSheet() {
        editingManualDevice = nil
        isPresentingDeviceSheet = true
    }

    public func presentEditDeviceSheet(_ item: UnifiedDeviceItem) {
        guard !item.isCloudSynced && !item.isDirectP2P, let profile = item.manualProfile else {
            let msg = item.isDirectP2P
                ? "P2P 设备请使用「重命名」，地址由组网自动维护。"
                : "账号同步设备请使用「重命名」，地址由同步服务器自动维护。"
            showBanner(msg, tone: .neutral)
            return
        }
        editingManualDevice = profile
        isPresentingDeviceSheet = true
    }

    public func saveManualDevice(name: String, hostAddress: String, streamAppName: String) -> String? {
        do {
            let profile = try DeviceProfile.create(
                name: name,
                hostAddress: hostAddress,
                stream: activeStreamOptions,
                streamAppName: streamAppName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? nil : streamAppName
            )

            if let original = editingManualDevice,
               let idx = settings.devices.firstIndex(of: original) {
                settings.devices[idx] = profile
            } else {
                settings.devices.removeAll {
                    $0.hostAddress.caseInsensitiveCompare(profile.hostAddress) == .orderedSame && $0.name == profile.name
                }
                settings.devices.append(profile)
            }

            try settingsStore.save(settings)
            isPresentingDeviceSheet = false
            editingManualDevice = nil
            rebuildUnifiedDevices()
            selectedDeviceKey = "local:\(profile.name):\(profile.hostAddress)"
            showBanner("已保存设备「\(profile.name)」。", tone: .ready)
            return nil
        } catch {
            return error.localizedDescription
        }
    }

    public func confirmDeleteDevice(_ item: UnifiedDeviceItem) async {
        pendingDeleteDevice = nil
        if isDeletingDevice { return }
        isDeletingDevice = true
        defer { isDeletingDevice = false }

        if item.isCloudSynced, let synced = item.syncedDevice {
            guard let acct = settings.account,
                  let token = SecretProtector.tryUnprotect(acct.protectedSessionToken), !token.isEmpty else {
                showBanner("当前未登录同步账号，无法移除云端设备。", tone: .warning)
                return
            }
            syncMutationVersion &+= 1
            do {
                let updatedDevices = try await syncApi.deleteDevice(
                    serverUrl: acct.serverUrl,
                    sessionToken: token,
                    deviceId: synced.id,
                    expectedThumbprint: acct.serverCertThumbprint,
                    allowTrustOnFirstUse: acct.serverCertThumbprint == nil
                )
                syncMutationVersion &+= 1
                if let updatedDevices {
                    syncedDevices = updatedDevices
                } else {
                    syncedDevices.removeAll {
                        $0.id == synced.id ||
                        $0.deviceKey.caseInsensitiveCompare(synced.deviceKey) == .orderedSame
                    }
                }
                settings.deviceAliases?.removeValue(forKey: synced.deviceKey)
                persistSettingsQuietly()
                rebuildUnifiedDevices()
                showBanner("已移除云端设备「\(item.displayName)」。", tone: .ready)
            } catch let SyncApiError.apiError(statusCode, _, _) where statusCode == 404 {
                syncMutationVersion &+= 1
                syncedDevices.removeAll {
                    $0.id == synced.id ||
                    $0.deviceKey.caseInsensitiveCompare(synced.deviceKey) == .orderedSame
                }
                settings.deviceAliases?.removeValue(forKey: synced.deviceKey)
                persistSettingsQuietly()
                rebuildUnifiedDevices()
                showBanner("「\(item.displayName)」已从云端移除。", tone: .ready)
            } catch {
                showBanner("移除云端设备失败：\(error.localizedDescription)", tone: .danger)
            }
        } else if item.isDirectP2P, let deviceKey = item.deviceKey {
            settings.directP2PCachedDevices = DirectP2PPeerDiscovery.removeCachedDevice(
                settings.directP2PCachedDevices,
                deviceKey: deviceKey
            )
            directP2PDiscoveredDevices.removeAll {
                $0.deviceKey.caseInsensitiveCompare(deviceKey) == .orderedSame
            }
            settings.deviceAliases?.removeValue(forKey: deviceKey)
            persistSettingsQuietly()
            rebuildUnifiedDevices()
            showBanner("已移除 P2P 缓存设备「\(item.displayName)」。", tone: .ready)
        } else if let profile = item.manualProfile {
            settings.devices.removeAll { $0 == profile }
            persistSettingsQuietly()
            rebuildUnifiedDevices()
            showBanner("已移除手动主机「\(item.displayName)」。", tone: .ready)
        }
    }

    public func beginRenameDevice(_ item: UnifiedDeviceItem) {
        renameDeviceInput = item.displayName
        renamingDeviceItem = item
    }

    public func confirmRenameDevice() async -> String? {
        guard let dev = renamingDeviceItem else { return nil }
        do {
            let normalized = try DeviceIdentityHelper.normalizeDeviceName(renameDeviceInput)
            if dev.isCloudSynced, let synced = dev.syncedDevice {
                if let acct = settings.account,
                   let token = SecretProtector.tryUnprotect(acct.protectedSessionToken), !token.isEmpty {
                    let updated = try await syncApi.renameDevice(
                        serverUrl: acct.serverUrl,
                        sessionToken: token,
                        deviceId: synced.id,
                        newName: normalized,
                        expectedThumbprint: acct.serverCertThumbprint,
                        allowTrustOnFirstUse: acct.serverCertThumbprint == nil
                    )
                    if let idx = syncedDevices.firstIndex(where: { $0.id == updated.id }) {
                        syncedDevices[idx] = updated
                    }
                }
                var aliases = settings.deviceAliases ?? [:]
                aliases[synced.deviceKey] = normalized
                settings.deviceAliases = aliases
                persistSettingsQuietly()
                renamingDeviceItem = nil
                rebuildUnifiedDevices()
                showBanner("设备名称已更新为「\(normalized)」。", tone: .ready)
            } else if dev.isDirectP2P, let deviceKey = dev.deviceKey {
                var aliases = settings.deviceAliases ?? [:]
                aliases[deviceKey] = normalized
                settings.deviceAliases = aliases
                persistSettingsQuietly()
                renamingDeviceItem = nil
                rebuildUnifiedDevices()
                showBanner("设备名称已更新为「\(normalized)」。", tone: .ready)
            } else if let profile = dev.manualProfile,
                      let idx = settings.devices.firstIndex(of: profile) {
                let updated = try DeviceProfile.create(
                    name: normalized,
                    hostAddress: profile.hostAddress,
                    stream: profile.stream,
                    streamAppName: profile.streamAppName
                )
                settings.devices[idx] = updated
                try settingsStore.save(settings)
                renamingDeviceItem = nil
                rebuildUnifiedDevices()
                showBanner("设备名称已更新为「\(normalized)」。", tone: .ready)
            }
            return nil
        } catch {
            return error.localizedDescription
        }
    }

    public func saveLocalDeviceName() {
        do {
            let normalized = try DeviceIdentityHelper.normalizeDeviceName(localHostRenameInput)
            settings.localDeviceName = normalized
            localHostRenameInput = normalized
            persistSettingsQuietly()
            showBanner("本机显示名称已更新为「\(normalized)」。", tone: .ready)
            if isLoggedIn {
                Task { await performCloudCheckin(silent: true) }
            }
        } catch {
            showBanner(error.localizedDescription, tone: .warning)
        }
    }

    // MARK: - Stream Options

    public func applyStreamPreset(_ preset: StreamQualityPreset) {
        if preset == .custom {
            var copy = activeStreamOptions
            copy.preset = .custom
            updateDefaultStreamOptions(copy)
        } else {
            updateDefaultStreamOptions(StreamOptions.fromPreset(preset))
        }
    }

    public func applyPreset1080p60() {
        let opts = StreamOptions(
            preset: .custom,
            width: 1920,
            height: 1080,
            fps: 60,
            bitrateMbps: 22,
            codec: activeStreamOptions.codec,
            hardwareDecoding: true,
            fullColorRange: activeStreamOptions.fullColorRange,
            enable10Bit: activeStreamOptions.enable10Bit,
            enableYuv444: activeStreamOptions.enableYuv444,
            sharpeningPercent: activeStreamOptions.sharpeningPercent
        )
        updateDefaultStreamOptions(opts)
    }

    public func updateDefaultStreamOptions(_ newOptions: StreamOptions) {
        let normalized = StreamOptions.normalize(newOptions)
        activeStreamOptions = normalized
        settings.defaultStream = normalized
        persistSettingsQuietly()
        rebuildUnifiedDevices()
    }

    public func updateSessionPreferences(autoMatch: Bool, autoClipboard: Bool) {
        settings.autoMatchResolution = autoMatch
        settings.autoSyncClipboard = autoClipboard
        persistSettingsQuietly()
    }

    public func updateReplayPreferences(enabled: Bool, durationSeconds: Int, maxMemoryMb: Int) {
        settings.replayBufferEnabled = enabled
        settings.replayDurationSeconds = AppSettings.normalizeReplayDurationSeconds(durationSeconds)
        settings.replayMaxMemoryMb = AppSettings.normalizeReplayMaxMemoryMb(maxMemoryMb)
        persistSettingsQuietly()
    }

    // MARK: - Smart Route Resolution & Connect / Pair

    private struct ResolvedRoute {
        let targetHost: String
        let linkHint: String
        let usingEasyTierTunnel: Bool
        let targetVirtualIp: String?
        let sunshinePort: Int
        let agentPort: Int
        let peerInfo: AgentPeerInfoDto?
    }

    private var hasEasyTierNetworkCredentials: Bool {
        if activeNetworkMode == .directP2P {
            return hasDirectP2PConfig
        }
        if let mesh = settings.account?.meshConfig,
           !mesh.networkName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
           !mesh.networkSecret.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return true
        }
        if let config = settings.easyTier,
           !config.networkName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
           !config.networkSecret.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return true
        }
        return false
    }

    private static func isLikelyLocalTunnelUnreachableError(_ error: String?) -> Bool {
        guard let error, !error.isEmpty else { return true }
        return error.contains("无法连接目标节点控制服务")
    }

    private func probeTunnelAgentWithRecovery(
        targetVirtualIp: String,
        sunshinePort: Int,
        agentPort: Int,
        agentAuthKey: String,
        linkHint: String
    ) async -> (route: ResolvedRoute?, failureReason: String?) {
        let tunnelResult = await configureAndAwaitNoTunTunnel(
            targetVirtualIp: targetVirtualIp,
            sunshinePort: sunshinePort,
            agentPort: agentPort,
            forceRestart: false
        )
        guard tunnelResult.ready else {
            return (nil, tunnelResult.failureReason)
        }

        var lastProbeError: String? = nil
        // Retry briefly to absorb EasyTier Tokio port_forward bind latency right after hot-patch/start.
        for attempt in 0..<3 {
            let (ok, info, err) = await peerClient.getInfo(
                targetHost: "127.0.0.1",
                agentPort: agentPort,
                agentAuthKey: agentAuthKey,
                timeoutOverride: 3.5
            )
            if ok, let info {
                lastAgentProbeError = nil
                return (
                    ResolvedRoute(
                        targetHost: "127.0.0.1",
                        linkHint: linkHint,
                        usingEasyTierTunnel: true,
                        targetVirtualIp: targetVirtualIp,
                        sunshinePort: sunshinePort,
                        agentPort: agentPort,
                        peerInfo: info
                    ),
                    nil
                )
            }
            lastProbeError = err
            if !Self.isLikelyLocalTunnelUnreachableError(err) {
                break
            }
            if attempt < 2 {
                try? await Task.sleep(nanoseconds: 300_000_000)
            }
        }

        // If 127.0.0.1:<agentPort> is still unreachable (e.g. hot-patch listener didn't bind or iOS
        // background suspension tore down sockets), perform one clean cold restart of EasyTier.
        if Self.isLikelyLocalTunnelUnreachableError(lastProbeError) {
            connectingStatusMessage = "隧道端口未就绪，正在重建 EasyTier 转发 (\(targetVirtualIp))…"
            let restartResult = await configureAndAwaitNoTunTunnel(
                targetVirtualIp: targetVirtualIp,
                sunshinePort: sunshinePort,
                agentPort: agentPort,
                forceRestart: true
            )
            if restartResult.ready {
                try? await Task.sleep(nanoseconds: 250_000_000)
                for attempt in 0..<2 {
                    let (ok, info, err) = await peerClient.getInfo(
                        targetHost: "127.0.0.1",
                        agentPort: agentPort,
                        agentAuthKey: agentAuthKey,
                        timeoutOverride: 4.5
                    )
                    if ok, let info {
                        lastAgentProbeError = nil
                        return (
                            ResolvedRoute(
                                targetHost: "127.0.0.1",
                                linkHint: linkHint,
                                usingEasyTierTunnel: true,
                                targetVirtualIp: targetVirtualIp,
                                sunshinePort: sunshinePort,
                                agentPort: agentPort,
                                peerInfo: info
                            ),
                            nil
                        )
                    }
                    lastProbeError = err
                    if !Self.isLikelyLocalTunnelUnreachableError(err) {
                        break
                    }
                    if attempt < 1 {
                        try? await Task.sleep(nanoseconds: 350_000_000)
                    }
                }
            } else if let restartReason = restartResult.failureReason {
                lastProbeError = restartReason
            }
        }

        lastAgentProbeError = lastProbeError
        return (
            ResolvedRoute(
                targetHost: "127.0.0.1",
                linkHint: linkHint,
                usingEasyTierTunnel: true,
                targetVirtualIp: targetVirtualIp,
                sunshinePort: sunshinePort,
                agentPort: agentPort,
                peerInfo: nil
            ),
            lastProbeError
        )
    }

    private func resolveRouteForDevice(
        _ dev: UnifiedDeviceItem,
        directLanHostOverride: String? = nil
    ) async -> ResolvedRoute? {
        if dev.isDirectP2P, let d2pDev = dev.directP2PDevice {
            guard let authKey = activeDirectP2PAgentAuthKey, !authKey.isEmpty else {
                lastRouteFailureReason = "P2P 直连组网凭据未就绪，请先创建或导入组网口令。"
                return nil
            }
            let agentPort = d2pDev.agentPort > 0 ? d2pDev.agentPort : AgentIpcConstants.defaultAgentPort
            let sunshinePort = d2pDev.sunshinePort > 0 ? d2pDev.sunshinePort : 47989

            // Fast path: direct LAN reachability (e.g., right after scanning a same-Wi-Fi host QR code).
            if let lanOverride = directLanHostOverride?.trimmingCharacters(in: .whitespacesAndNewlines),
               !lanOverride.isEmpty,
               !lanOverride.hasPrefix("127.") {
                connectingStatusMessage = "正在尝试局域网直连 \(lanOverride)…"
                let (ok, info, _) = await peerClient.getInfo(
                    targetHost: lanOverride,
                    agentPort: agentPort,
                    agentAuthKey: authKey,
                    timeoutOverride: 2.0
                )
                if ok, let info {
                    let keyMatches = d2pDev.deviceKey.isEmpty ||
                        info.deviceKey.isEmpty ||
                        info.deviceKey.caseInsensitiveCompare(d2pDev.deviceKey) == .orderedSame
                    if keyMatches {
                        lastAgentProbeError = nil
                        return ResolvedRoute(
                            targetHost: lanOverride,
                            linkHint: "局域网直连",
                            usingEasyTierTunnel: false,
                            targetVirtualIp: nil,
                            sunshinePort: info.sunshinePort > 0 ? info.sunshinePort : sunshinePort,
                            agentPort: agentPort,
                            peerInfo: info
                        )
                    }
                }
            }

            let virtualIp = EasyTierPeerHelpers.stripCidrSuffix(d2pDev.virtualIpv4)
                .trimmingCharacters(in: .whitespacesAndNewlines)
            guard !virtualIp.isEmpty else {
                lastRouteFailureReason = "设备「\(dev.displayName)」当前处于离线状态且暂无可用虚拟 IP，请等待对方上线后重试。"
                return nil
            }
            let linkHint: String
            if easyTierRouteMode == .forceRelay {
                linkHint = d2pDev.isPublicRelay ? "公共中继 · 强制中转" : "EasyTier 强制中转"
            } else if d2pDev.isPublicRelay {
                linkHint = "公共中继 · 带宽受限"
            } else if d2pDev.connectionType == EasyTierPeerHelpers.connectionTypeP2P {
                linkHint = "P2P 直连"
            } else {
                linkHint = "EasyTier 隧道"
            }

            connectingStatusMessage = "正在建立 P2P 隧道 (\(virtualIp))…"
            let probe = await probeTunnelAgentWithRecovery(
                targetVirtualIp: virtualIp,
                sunshinePort: sunshinePort,
                agentPort: agentPort,
                agentAuthKey: authKey,
                linkHint: linkHint
            )
            if let route = probe.route {
                return route
            }
            lastRouteFailureReason = probe.failureReason
                ?? "无法连接到 P2P 设备「\(dev.displayName)」(\(virtualIp))，请确认目标设备在线且已加入同一组网口令。"
            return nil
        }

        if dev.isCloudSynced, let synced = dev.syncedDevice, let acct = settings.account, let mesh = acct.meshConfig {
            let agentPort = synced.agentPort > 0 ? synced.agentPort : AgentIpcConstants.defaultAgentPort
            let sunshinePort = synced.sunshinePort > 0 ? synced.sunshinePort : 47989
            let virtualIp = EasyTierPeerHelpers.stripCidrSuffix(synced.virtualIpv4)
                .trimmingCharacters(in: .whitespacesAndNewlines)
            let hasVirtualIp = !virtualIp.isEmpty
            let activeMode = easyTierRouteMode
            let defaultTunnelHint = dev.linkBadgeText.contains("中继") ? "EasyTier 中继" : "EasyTier 隧道"

            if activeMode == .forceRelay && hasVirtualIp {
                // Skip LAN direct probe completely in forceRelay mode.
                connectingStatusMessage = "正在通过 EasyTier 强制中转连接 (\(virtualIp))…"
                let probe = await probeTunnelAgentWithRecovery(
                    targetVirtualIp: virtualIp,
                    sunshinePort: sunshinePort,
                    agentPort: agentPort,
                    agentAuthKey: mesh.agentAuthKey,
                    linkHint: "EasyTier 强制中转"
                )
                if let route = probe.route {
                    return route
                }
                lastRouteFailureReason = probe.failureReason
                    ?? "无法通过强制中转连接目标节点「\(synced.name)」：EasyTier 中转链路暂不可达，请等待节点同步完成或切换选路模式后重试。"
                return nil
            }

            if activeMode == .latencyFirst && hasVirtualIp {
                // Try EasyTier no-tun tunnel FIRST; fall back to LAN if tunnel or agent probe fails.
                connectingStatusMessage = "正在建立 EasyTier no-tun 隧道 (\(virtualIp))…"
                let probe = await probeTunnelAgentWithRecovery(
                    targetVirtualIp: virtualIp,
                    sunshinePort: sunshinePort,
                    agentPort: agentPort,
                    agentAuthKey: mesh.agentAuthKey,
                    linkHint: defaultTunnelHint
                )
                if let route = probe.route, route.peerInfo != nil {
                    return route
                }
                if let lanIp = synced.lanIpv4?.trimmingCharacters(in: .whitespacesAndNewlines),
                   !lanIp.isEmpty,
                   !lanIp.hasPrefix("127.") {
                    connectingStatusMessage = "隧道不可达，正在尝试局域网直连 \(lanIp)…"
                    let (ok, info, _) = await peerClient.getInfo(
                        targetHost: lanIp,
                        agentPort: agentPort,
                        agentAuthKey: mesh.agentAuthKey,
                        timeoutOverride: 2.0
                    )
                    if ok, let info,
                       (info.deviceKey.isEmpty || synced.deviceKey.isEmpty || info.deviceKey.caseInsensitiveCompare(synced.deviceKey) == .orderedSame) {
                        lastAgentProbeError = nil
                        return ResolvedRoute(
                            targetHost: lanIp,
                            linkHint: "局域网直连",
                            usingEasyTierTunnel: false,
                            targetVirtualIp: nil,
                            sunshinePort: sunshinePort,
                            agentPort: agentPort,
                            peerInfo: info
                        )
                    }
                }
                if let route = probe.route {
                    return route
                }
                lastRouteFailureReason = probe.failureReason
                return nil
            }

            // 1. Prefer LAN direct probe first (avoids local tunnel overhead on same Wi-Fi)
            if let lanIp = synced.lanIpv4?.trimmingCharacters(in: .whitespacesAndNewlines),
               !lanIp.isEmpty,
               !lanIp.hasPrefix("127.") {
                connectingStatusMessage = "正在探测局域网直连 \(lanIp)…"
                let (ok, info, _) = await peerClient.getInfo(
                    targetHost: lanIp,
                    agentPort: agentPort,
                    agentAuthKey: mesh.agentAuthKey,
                    timeoutOverride: 2.0
                )
                if ok, let info,
                   (info.deviceKey.isEmpty || synced.deviceKey.isEmpty || info.deviceKey.caseInsensitiveCompare(synced.deviceKey) == .orderedSame) {
                    lastAgentProbeError = nil
                    return ResolvedRoute(
                        targetHost: lanIp,
                        linkHint: "局域网直连",
                        usingEasyTierTunnel: false,
                        targetVirtualIp: nil,
                        sunshinePort: sunshinePort,
                        agentPort: agentPort,
                        peerInfo: info
                    )
                }
            }

            // 2. Fall back to EasyTier no-tun local 127.0.0.1 port_forward tunnel
            if hasVirtualIp {
                connectingStatusMessage = "正在建立 EasyTier no-tun 隧道 (\(virtualIp))…"
                let probe = await probeTunnelAgentWithRecovery(
                    targetVirtualIp: virtualIp,
                    sunshinePort: sunshinePort,
                    agentPort: agentPort,
                    agentAuthKey: mesh.agentAuthKey,
                    linkHint: defaultTunnelHint
                )
                if let route = probe.route {
                    return route
                }
                lastRouteFailureReason = probe.failureReason
                return nil
            }

            // 3. Final direct fallback only when no virtual IP is registered
            return ResolvedRoute(
                targetHost: dev.primaryHost,
                linkHint: dev.linkBadgeText,
                usingEasyTierTunnel: false,
                targetVirtualIp: nil,
                sunshinePort: sunshinePort,
                agentPort: agentPort,
                peerInfo: nil
            )
        }

        // Manual device: check if hostAddress matches an EasyTier virtual IP
        let host = dev.primaryHost.trimmingCharacters(in: .whitespacesAndNewlines)
        let isMeshPeerIp = easyTierPeerRows.contains {
            !$0.isSelf && EasyTierPeerHelpers.stripCidrSuffix($0.peer.virtualIpv4).caseInsensitiveCompare(host) == .orderedSame
        }
        let isMeshIpTarget = isMeshPeerIp || ((easyTierRunning || hasEasyTierNetworkCredentials) && isPrivateMeshIp(host))
        if isMeshIpTarget {
            connectingStatusMessage = "正在通过 EasyTier no-tun 转发至 \(host)…"
            if let authKey = activeAgentAuthKey, !authKey.isEmpty {
                let probe = await probeTunnelAgentWithRecovery(
                    targetVirtualIp: host,
                    sunshinePort: 47989,
                    agentPort: AgentIpcConstants.defaultAgentPort,
                    agentAuthKey: authKey,
                    linkHint: dev.isPublicRelay ? "公共中继 · 带宽受限" : "EasyTier 隧道"
                )
                if let route = probe.route {
                    return route
                }
                lastRouteFailureReason = probe.failureReason
                return nil
            }
            let tunnelResult = await configureAndAwaitNoTunTunnel(
                targetVirtualIp: host,
                sunshinePort: 47989,
                agentPort: AgentIpcConstants.defaultAgentPort
            )
            if tunnelResult.ready {
                return ResolvedRoute(
                    targetHost: "127.0.0.1",
                    linkHint: "EasyTier 隧道",
                    usingEasyTierTunnel: true,
                    targetVirtualIp: host,
                    sunshinePort: 47989,
                    agentPort: AgentIpcConstants.defaultAgentPort,
                    peerInfo: nil
                )
            }
            lastRouteFailureReason = tunnelResult.failureReason
            return nil
        }

        return ResolvedRoute(
            targetHost: host,
            linkHint: "局域网直连",
            usingEasyTierTunnel: false,
            targetVirtualIp: nil,
            sunshinePort: 47989,
            agentPort: AgentIpcConstants.defaultAgentPort,
            peerInfo: nil
        )
    }

    public func connectDevice(
        _ dev: UnifiedDeviceItem,
        securityPin: String? = nil,
        directLanHostOverride: String? = nil
    ) async {
        if isConnectingOrPairing { return }
        if pendingAutoConnectTarget != nil && dev.uniqueKey != highlightedTargetDeviceKey {
            cancelPendingAutoConnect()
        }
        selectedDeviceKey = dev.uniqueKey

        if dev.isCloudSynced, let synced = dev.syncedDevice {
            let lockStatus = RemoteControlLockPolicy.parseStatus(synced.remoteControlState)
            let isMine = synced.controlledByDeviceKey?.caseInsensitiveCompare(localDeviceKey) == .orderedSame
            let check = RemoteControlLockPolicy.canInitiateConnection(targetStatus: lockStatus, isControlledByLocal: isMine)
            if !check.allowed {
                showBanner(check.blockReason ?? "目标设备当前不可连接。", tone: .warning)
                return
            }
        } else if dev.isDirectP2P, let d2pDev = dev.directP2PDevice {
            if d2pDev.isBeingControlled {
                let by = d2pDev.controlledByName ?? "其他设备"
                showBanner("「\(dev.displayName)」正被「\(by)」远控中，暂不可连接。", tone: .warning)
                return
            }
            if d2pDev.isControllingOther {
                showBanner("「\(dev.displayName)」当前正在远控其他设备，期间不可被远控。", tone: .warning)
                return
            }
        }

        isConnectingOrPairing = true
        lastRouteFailureReason = nil
        connectingStatusMessage = "正在解析连接路径…"
        defer {
            isConnectingOrPairing = false
            connectingStatusMessage = nil
        }

        guard let route = await resolveRouteForDevice(dev, directLanHostOverride: directLanHostOverride) else {
            showBanner(lastRouteFailureReason ?? "无法解析「\(dev.displayName)」的有效网络路径。", tone: .danger)
            return
        }

        if let peerInfo = route.peerInfo {
            if peerInfo.isBeingControlled {
                let by = peerInfo.controlledByName ?? "其他设备"
                showBanner("「\(dev.displayName)」正被「\(by)」远控中，暂不可连接。", tone: .warning)
                return
            }
            if peerInfo.isControllingOther {
                showBanner("「\(dev.displayName)」当前正在远控其他设备，期间不可被远控。", tone: .warning)
                return
            }
        }

        var peerContext: AgentPeerSessionContext? = nil
        var lockContext: RemoteSessionLockContext? = nil

        if dev.isCloudSynced, let synced = dev.syncedDevice, let acct = settings.account, let mesh = acct.meshConfig {
            if !mesh.agentAuthKey.isEmpty {
                peerContext = AgentPeerSessionContext(agentPort: route.agentPort, agentAuthKey: mesh.agentAuthKey)
            }
            let sessionToken = SecretProtector.tryUnprotect(acct.protectedSessionToken)
            lockContext = RemoteSessionLockContext(
                localDeviceKey: localDeviceKey,
                localDeviceName: localDisplayName,
                targetDeviceKey: synced.deviceKey,
                syncServerUrl: acct.serverUrl,
                syncSessionToken: sessionToken,
                syncServerCertThumbprint: acct.serverCertThumbprint,
                onSyncedDevicesUpdated: { [weak self] devices in
                    Task { @MainActor [weak self] in
                        self?.syncedDevices = devices
                        self?.rebuildUnifiedDevices()
                    }
                }
            )
        } else if dev.isDirectP2P, let d2pDev = dev.directP2PDevice, let authKey = activeDirectP2PAgentAuthKey, !authKey.isEmpty {
            peerContext = AgentPeerSessionContext(agentPort: route.agentPort, agentAuthKey: authKey)
            lockContext = RemoteSessionLockContext(
                localDeviceKey: localDeviceKey,
                localDeviceName: localDisplayName,
                targetDeviceKey: d2pDev.deviceKey,
                syncServerUrl: nil,
                syncSessionToken: nil,
                syncServerCertThumbprint: nil,
                onSyncedDevicesUpdated: nil
            )
        }

        // Pre-flight zero-PIN auto-pair or security PIN check (shared across CloudSync and DirectP2P)
        if let peerCtx = peerContext {
            connectingStatusMessage = "正在核验设备配对状态…"
            let gsClient = makeGameStreamClient()
            let serverInfo: GameStreamServerInfo
            do {
                serverInfo = try await gsClient.getServerInfo(host: route.targetHost)
            } catch {
                let routeLabel = route.usingEasyTierTunnel
                    ? "\(route.targetHost) → \(route.targetVirtualIp ?? dev.primaryHost)"
                    : route.targetHost
                let agentHint = route.peerInfo != nil ? "（守护端口 \(route.agentPort) 可达，Sunshine 未响应）" : "（守护端口与 Sunshine 均未响应）"
                showBanner(
                    "无法连接「\(dev.displayName)」的 Sunshine 服务（\(routeLabel):47984/47989）\(agentHint)：\(error.localizedDescription)",
                    tone: .danger
                )
                return
            }
            if serverInfo.pairStatus != 1 {
                connectingStatusMessage = "正在自动配对…"
                let pairResult = await autoPairOrchestrator.nativeAutoPair(
                    gsClient: gsClient,
                    targetHost: route.targetHost,
                    agentPort: peerCtx.agentPort,
                    agentAuthKey: peerCtx.agentAuthKey,
                    clientName: localDisplayName,
                    securityPin: securityPin
                )
                switch pairResult.status {
                case .needSecurityPin, .invalidSecurityPin:
                    securityPinPromptDevice = dev
                    securityPinPromptHint = pairResult.message
                    showBanner(pairResult.message, tone: .warning)
                    return
                case .failed:
                    showBanner("自动配对失败：\(pairResult.message)", tone: .danger)
                    return
                case .succeeded:
                    securityPinPromptDevice = nil
                    connectSecurityPinInput = ""
                }
            }
        }

        securityPinPromptDevice = nil
        connectSecurityPinInput = ""

        var profile = dev.toDeviceProfile(overrideHost: route.targetHost)
        if dev.isCloudSynced || dev.isDirectP2P {
            profile = (try? DeviceProfile.create(
                name: dev.displayName,
                hostAddress: route.targetHost,
                stream: activeStreamOptions,
                streamAppName: dev.streamAppName
            )) ?? profile
        }

        activeSessionLaunch = ActiveMobileSessionLaunch(
            device: profile,
            targetHost: route.targetHost,
            linkHint: route.linkHint,
            usingEasyTierTunnel: route.usingEasyTierTunnel,
            isPublicRelay: dev.isPublicRelay,
            targetVirtualIp: route.targetVirtualIp,
            targetSunshinePort: route.sunshinePort,
            targetAgentPort: route.agentPort,
            peerContext: peerContext,
            lockContext: lockContext
        )
    }

    public func pairDevice(_ dev: UnifiedDeviceItem) async {
        if isConnectingOrPairing { return }
        selectedDeviceKey = dev.uniqueKey
        isConnectingOrPairing = true
        connectingStatusMessage = "正在准备配对…"
        defer {
            isConnectingOrPairing = false
            connectingStatusMessage = nil
        }

        let gsClient = makeGameStreamClient()
        let route = await resolveRouteForDevice(dev)
        let host = route?.targetHost ?? dev.primaryHost

        let autoPairAuthKey: String? = {
            if dev.isDirectP2P {
                return activeDirectP2PAgentAuthKey
            }
            if dev.isCloudSynced {
                return settings.account?.meshConfig?.agentAuthKey
            }
            return nil
        }()
        let autoPairPort: Int = {
            if let port = route?.agentPort { return port }
            if let d2pPort = dev.directP2PDevice?.agentPort, d2pPort > 0 { return d2pPort }
            if let cloudPort = dev.syncedDevice?.agentPort, cloudPort > 0 { return cloudPort }
            return AgentIpcConstants.defaultAgentPort
        }()

        if let authKey = autoPairAuthKey, !authKey.isEmpty {
            let result = await autoPairOrchestrator.nativeAutoPair(
                gsClient: gsClient,
                targetHost: host,
                agentPort: autoPairPort,
                agentAuthKey: authKey,
                clientName: localDisplayName,
                securityPin: connectSecurityPinInput.isEmpty ? nil : connectSecurityPinInput
            )
            switch result.status {
            case .succeeded:
                showBanner("「\(dev.displayName)」自动配对成功！", tone: .ready)
                return
            case .needSecurityPin, .invalidSecurityPin:
                securityPinPromptDevice = dev
                securityPinPromptHint = result.message
                showBanner(result.message, tone: .warning)
                return
            case .failed:
                break // Fall through to manual 4-digit PIN pairing
            }
        }

        let pin = String(format: "%04d", Int.random(in: 0..<10_000))
        manualPairPin = pin
        manualPairDeviceName = dev.displayName

        do {
            let (ok, message) = try await gsClient.pairWithPin(host: host, pin: pin)
            manualPairPin = nil
            manualPairDeviceName = nil
            showBanner(message, tone: ok ? .ready : .warning)
        } catch {
            manualPairPin = nil
            manualPairDeviceName = nil
            showBanner("配对失败：\(error.localizedDescription)", tone: .danger)
        }
    }

    public func cancelManualPinDisplay() {
        manualPairPin = nil
        manualPairDeviceName = nil
    }

    // MARK: - Account Sync & TOFU TLS

    public func submitSyncAuth(trustObservedThumbprint: String? = nil) async {
        if isAuthBusy { return }
        let serverUrl = syncServerUrlInput.trimmingCharacters(in: .whitespacesAndNewlines)
        let username = syncUsernameInput.trimmingCharacters(in: .whitespacesAndNewlines)
        let password = syncPasswordInput
        let inviteCode = syncInviteCodeInput.trimmingCharacters(in: .whitespacesAndNewlines)

        guard !serverUrl.isEmpty, !username.isEmpty, !password.isEmpty else {
            syncAccountFeedback = "请填写同步服务器地址、用户名和密码。"
            syncAccountFeedbackIsError = true
            return
        }
        if isRegisterMode && inviteCode.isEmpty {
            syncAccountFeedback = "注册账号时请填写管理员提供的邀请码。"
            syncAccountFeedbackIsError = true
            return
        }

        isAuthBusy = true
        syncAccountFeedback = nil
        syncAccountFeedbackIsError = false
        defer { isAuthBusy = false }

        do {
            let normalizedUrl = try SyncApiClient.normalizeServerUrl(serverUrl)
            let existingThumbprint: String?
            if let trustObservedThumbprint {
                existingThumbprint = trustObservedThumbprint
            } else if settings.account?.serverUrl.caseInsensitiveCompare(normalizedUrl) == .orderedSame {
                existingThumbprint = settings.account?.serverCertThumbprint
            } else {
                existingThumbprint = nil
            }

            let authResult: SyncAuthResult
            if isRegisterMode {
                authResult = try await syncApi.register(
                    serverUrl: normalizedUrl,
                    username: username,
                    password: password,
                    inviteCode: inviteCode,
                    expectedThumbprint: existingThumbprint,
                    allowTrustOnFirstUse: existingThumbprint == nil
                )
            } else {
                authResult = try await syncApi.login(
                    serverUrl: normalizedUrl,
                    username: username,
                    password: password,
                    expectedThumbprint: existingThumbprint,
                    allowTrustOnFirstUse: existingThumbprint == nil
                )
            }

            let protectedToken = try SecretProtector.protectCurrentUser(authResult.token)
            let thumbprint = authResult.observedCertThumbprint ?? existingThumbprint
            settings.account = AccountSettings(
                serverUrl: normalizedUrl,
                serverCertThumbprint: thumbprint,
                userId: authResult.user.id,
                username: authResult.user.username,
                protectedSessionToken: protectedToken,
                meshConfig: authResult.meshConfig,
                assignedVirtualIpv4: settings.account?.assignedVirtualIpv4,
                autoSyncEnabled: true
            )
            settings.networkMode = .cloudSync
            activeNetworkMode = .cloudSync

            let existingRouteMode = settings.easyTier?.routeMode ?? easyTierRouteMode
            settings.easyTier = EasyTierConfig(
                enabled: true,
                networkName: authResult.meshConfig.networkName,
                networkSecret: authResult.meshConfig.networkSecret,
                virtualIpv4: settings.account?.assignedVirtualIpv4,
                autoAssignIpv4: settings.account?.assignedVirtualIpv4 == nil,
                peerUrl: authResult.meshConfig.peerUrl,
                fallbackPeerUrl: authResult.meshConfig.fallbackWsUrl,
                enableRelayFallback: true,
                autoStartWithApp: true,
                routeMode: existingRouteMode
            )
            syncPasswordInput = ""
            syncInviteCodeInput = ""
            showResetTlsTrustButton = (thumbprint?.isEmpty == false)
            syncManualEasyTierFieldsFromSettings()
            try settingsStore.save(settings)

            await performCloudCheckin(silent: false)
            await startEasyTier(silent: true, forceRestart: true)

            syncAccountFeedback = "已登录账号「\(authResult.user.username)」，自动同步与 EasyTier no-tun 组网已就绪。"
            syncAccountFeedbackIsError = false
            showBanner("账号「\(authResult.user.username)」登录并同步成功。", tone: .ready)
        } catch let err as SyncApiError {
            if case let .certificateMismatch(expected, actual) = err {
                showResetTlsTrustButton = true
                pendingTlsMismatchPrompt = TlsFingerprintMismatchPrompt(expectedThumbprint: expected, actualThumbprint: actual)
            }
            syncAccountFeedback = err.localizedDescription
            syncAccountFeedbackIsError = true
        } catch {
            syncAccountFeedback = error.localizedDescription
            syncAccountFeedbackIsError = true
        }
    }

    public func trustPendingTlsFingerprintAndRetry() async {
        guard let prompt = pendingTlsMismatchPrompt else { return }
        pendingTlsMismatchPrompt = nil
        settings.account?.serverCertThumbprint = prompt.actualThumbprint
        persistSettingsQuietly()
        await submitSyncAuth(trustObservedThumbprint: prompt.actualThumbprint)
    }

    public func resetTlsTrust() {
        settings.account?.serverCertThumbprint = nil
        showResetTlsTrustButton = false
        pendingTlsMismatchPrompt = nil
        persistSettingsQuietly()
        syncAccountFeedback = "已清空本地服务器 TLS 指纹信任，下次登录将重新 TOFU 验证。"
        syncAccountFeedbackIsError = false
    }

    public func syncNow() async {
        await performCloudCheckin(silent: false)
        await refreshEasyTierStatus()
    }

    public func performCloudCheckin(silent: Bool) async {
        guard let acct = settings.account,
              let token = SecretProtector.tryUnprotect(acct.protectedSessionToken), !token.isEmpty else {
            return
        }
        if isSyncingDevices { return }
        isSyncingDevices = true
        let startMutationVersion = syncMutationVersion
        defer { isSyncingDevices = false }

        let v = ProcessInfo.processInfo.operatingSystemVersion
        let osStr = "iOS \(v.majorVersion).\(v.minorVersion).\(v.patchVersion) (arm64)"

        let req = SyncCheckinRequest(
            deviceKey: localDeviceKey,
            name: localDisplayName,
            hostname: UIDevice.current.name,
            lanIpv4: localNetworkInfo.ipv4Addresses.first,
            lanIpv6: localNetworkInfo.ipv6Addresses.first,
            sunshineReady: false,
            sunshinePort: 47989,
            agentPort: AgentIpcConstants.defaultAgentPort,
            securityPinRequired: false,
            gpuEncoder: nil,
            osVersion: osStr,
            controllable: false,
            deviceRole: "controller"
        )

        do {
            let assignedVirtualIp: String?
            let fetchedDevices: [SyncedDeviceInfo]
            let observedThumbprint: String?

            do {
                let result = try await syncApi.checkinController(
                    serverUrl: acct.serverUrl,
                    sessionToken: token,
                    requestBody: req,
                    expectedThumbprint: acct.serverCertThumbprint,
                    allowTrustOnFirstUse: acct.serverCertThumbprint == nil
                )
                assignedVirtualIp = result.device.virtualIpv4.isEmpty ? nil : result.device.virtualIpv4
                fetchedDevices = result.devices
                observedThumbprint = result.observedCertThumbprint
            } catch let SyncApiError.apiError(statusCode, _, _) where statusCode == 404 {
                // Legacy sync servers do not implement /api/v1/controllers/checkin.
                // Never fall back to POST /api/v1/devices/checkin from mobile clients,
                // as that would pollute the controllable desktop device list.
                let devicesResult = try await syncApi.getDevices(
                    serverUrl: acct.serverUrl,
                    sessionToken: token,
                    expectedThumbprint: acct.serverCertThumbprint,
                    allowTrustOnFirstUse: acct.serverCertThumbprint == nil
                )
                assignedVirtualIp = nil
                fetchedDevices = devicesResult.devices
                observedThumbprint = nil
            }

            if syncMutationVersion == startMutationVersion {
                syncedDevices = fetchedDevices
            }

            if let assignedVirtualIp {
                settings.account?.assignedVirtualIpv4 = assignedVirtualIp
                if var et = settings.easyTier {
                    et.virtualIpv4 = "\(assignedVirtualIp)/24"
                    et.autoAssignIpv4 = false
                    settings.easyTier = et
                    syncManualEasyTierFieldsFromSettings()
                }
            } else {
                // On legacy servers without controller IP leases, let EasyTier no-tun use DHCP.
                settings.account?.assignedVirtualIpv4 = nil
                if var et = settings.easyTier {
                    et.virtualIpv4 = nil
                    et.autoAssignIpv4 = true
                    settings.easyTier = et
                    syncManualEasyTierFieldsFromSettings()
                }
            }

            if let obs = observedThumbprint, settings.account?.serverCertThumbprint == nil {
                settings.account?.serverCertThumbprint = obs
            }
            persistSettingsQuietly()
            rebuildUnifiedDevices()
            await refreshEasyTierStatus()

            if !silent {
                let remoteCount = remoteSyncedDevices.count
                let onlineCount = onlineRemoteDeviceCount
                if let assignedVirtualIp {
                    syncAccountFeedback = "同步成功：控制端虚拟 IP \(assignedVirtualIp)，共 \(remoteCount) 台可控设备（\(onlineCount) 台在线）。"
                } else {
                    syncAccountFeedback = "同步成功：共 \(remoteCount) 台可控设备（\(onlineCount) 台在线）。"
                }
                syncAccountFeedbackIsError = false
                showBanner("已同步：\(onlineCount) 台在线 / 共 \(remoteCount) 台可控设备。", tone: .ready)
            }
        } catch let err as SyncApiError {
            if case let .certificateMismatch(expected, actual) = err {
                showResetTlsTrustButton = true
                pendingTlsMismatchPrompt = TlsFingerprintMismatchPrompt(expectedThumbprint: expected, actualThumbprint: actual)
            } else if case .apiError(let statusCode, _, _) = err, statusCode == 401 {
                settings.account?.protectedSessionToken = ""
                syncedDevices = []
                persistSettingsQuietly()
                rebuildUnifiedDevices()
                syncAccountFeedback = "账号会话已过期，请重新输入密码登录。"
                syncAccountFeedbackIsError = true
                showBanner("账号会话已过期，请前往「网络与账号」重新登录。", tone: .warning)
                return
            }
            if !silent {
                syncAccountFeedback = "同步失败：\(err.localizedDescription)"
                syncAccountFeedbackIsError = true
            }
        } catch {
            if !silent {
                syncAccountFeedback = "同步失败：\(error.localizedDescription)"
                syncAccountFeedbackIsError = true
            }
        }
    }

    public func logoutAccount() async {
        if let acct = settings.account,
           let token = SecretProtector.tryUnprotect(acct.protectedSessionToken), !token.isEmpty {
            try? await syncApi.logout(
                serverUrl: acct.serverUrl,
                sessionToken: token,
                expectedThumbprint: acct.serverCertThumbprint
            )
        }
        let preservedUrl = settings.account?.serverUrl ?? ""
        settings.account = nil
        syncedDevices = []
        syncServerUrlInput = preservedUrl
        syncAccountFeedback = "已退出同步账号。"
        syncAccountFeedbackIsError = false
        persistSettingsQuietly()
        await stopEasyTier(silent: true)
        rebuildUnifiedDevices()
        showBanner("已退出同步账号。", tone: .neutral)
    }

    // MARK: - Network Mode Switching & Serverless DirectP2P

    public func switchNetworkMode(to mode: NetworkMode) async {
        let target: NetworkMode = (mode == .cloudSync) ? .cloudSync : .directP2P
        if activeNetworkMode == target && settings.networkMode == target {
            return
        }

        cancelPendingAutoConnect()
        settings.networkMode = target
        activeNetworkMode = target
        if target == .directP2P, var d2p = settings.directP2P, d2p.hasCredentials {
            d2p.enabled = true
            settings.directP2P = d2p
            easyTierRouteMode = d2p.routeMode
        } else if target == .cloudSync {
            easyTierRouteMode = settings.easyTier?.routeMode ?? .autoDirect
        }
        persistSettingsQuietly()

        // Never cross-contaminate tunnels between CloudSync and DirectP2P.
        if target == .directP2P {
            hydrateDirectP2PCachedDevicesForDisplay()
            rebuildUnifiedDevices()
            if hasDirectP2PConfig {
                await startEasyTier(silent: true, forceRestart: true)
                await discoverDirectP2PPeers(silent: true)
                showBanner("已切换至「P2P 直连组网」模式，原有账号同步配置已保留。", tone: .ready)
            } else {
                await stopEasyTier(silent: true)
                showBanner("已切换至「P2P 直连组网」模式，请创建网络或导入组网口令。", tone: .accent)
            }
        } else {
            rebuildUnifiedDevices()
            if isLoggedIn {
                await performCloudCheckin(silent: true)
                await startEasyTier(silent: true, forceRestart: true)
                showBanner("已切换至「账号同步」模式，原有 P2P 组网配置已保留。", tone: .ready)
            } else {
                await stopEasyTier(silent: true)
                showBanner("已切换至「账号同步」模式，请登录同步账号。", tone: .accent)
            }
        }
    }

    public func createNewDirectP2PNetwork(label: String? = nil) async {
        cancelPendingAutoConnect()
        do {
            let requestedLabel = label ?? (directP2PLabelInput.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                ? "我的 P2P 网络"
                : directP2PLabelInput)
            let payload = try DirectP2PInviteUri.generate(
                label: requestedLabel,
                peerUrls: directP2PCustomPeerUrls
            )
            let config = try DirectP2PConfig.createProtected(
                networkName: payload.networkName,
                plaintextNetworkSecret: payload.networkSecret,
                label: payload.label,
                peerUrls: payload.peerUrls.isEmpty ? nil : payload.peerUrls,
                useBuiltinPublicPeers: directP2PUseBuiltinPeers,
                routeMode: directP2PRouteMode,
                enabled: true,
                autoStartWithApp: true
            )

            settings.directP2P = config
            settings.directP2PCachedDevices = []
            settings.networkMode = .directP2P
            activeNetworkMode = .directP2P
            directP2PDiscoveredDevices = []
            easyTierRouteMode = config.routeMode
            try settingsStore.save(settings)

            syncDirectP2PFieldsFromSettings()
            rebuildUnifiedDevices()

            directP2PFeedback = "已创建 P2P 网络（\(config.networkName)），请复制口令或扫码分享给本人其他设备。"
            directP2PFeedbackIsError = false
            showBanner("已创建 P2P 直连组网，正在启动隧道…", tone: .ready)

            await startEasyTier(silent: true, forceRestart: true)
            await discoverDirectP2PPeers(silent: true)
        } catch {
            directP2PFeedback = "创建 P2P 网络失败：\(error.localizedDescription)"
            directP2PFeedbackIsError = true
            showBanner(error.localizedDescription, tone: .danger)
        }
    }

    public func resetDirectP2PNetwork() async {
        cancelPendingAutoConnect()
        let existingLabel = settings.directP2P?.label ?? (directP2PLabelInput.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? "我的 P2P 网络" : directP2PLabelInput)
        let existingPeers = settings.directP2P?.peerUrls ?? directP2PCustomPeerUrls
        let existingUseBuiltin = settings.directP2P?.useBuiltinPublicPeers ?? directP2PUseBuiltinPeers
        let existingRoute = settings.directP2P?.routeMode ?? directP2PRouteMode

        do {
            let payload = try DirectP2PInviteUri.generate(
                label: existingLabel,
                peerUrls: existingPeers
            )
            let config = try DirectP2PConfig.createProtected(
                networkName: payload.networkName,
                plaintextNetworkSecret: payload.networkSecret,
                label: payload.label,
                peerUrls: payload.peerUrls.isEmpty ? nil : payload.peerUrls,
                useBuiltinPublicPeers: existingUseBuiltin,
                routeMode: existingRoute,
                enabled: true,
                autoStartWithApp: true
            )

            settings.directP2P = config
            settings.directP2PCachedDevices = []
            settings.networkMode = .directP2P
            activeNetworkMode = .directP2P
            directP2PDiscoveredDevices = []
            easyTierRouteMode = config.routeMode
            try settingsStore.save(settings)

            syncDirectP2PFieldsFromSettings()
            rebuildUnifiedDevices()

            directP2PFeedback = "已重置组网口令（新网络：\(config.networkName)），旧设备需重新导入新口令。"
            directP2PFeedbackIsError = false
            showBanner("组网口令已重置，旧设备已失效。", tone: .warning)

            await startEasyTier(silent: true, forceRestart: true)
            await discoverDirectP2PPeers(silent: true)
        } catch {
            directP2PFeedback = "重置组网口令失败：\(error.localizedDescription)"
            directP2PFeedbackIsError = true
            showBanner(error.localizedDescription, tone: .danger)
        }
    }

    /// Parses and imports a `remotedesk://p2p/v1/...` URI synchronously so QR scanner & paste sheets
    /// get instant validation feedback, then kicks off EasyTier startup + peer discovery (and
    /// auto-connect if `targetHost` is included) asynchronously. Never logs the URI or network secret.
    @discardableResult
    public func importDirectP2PInviteUri(_ rawUri: String) -> String? {
        let (payload, parseError) = DirectP2PInviteUri.tryParse(rawUri)
        guard let payload else {
            let msg = parseError ?? "无效的组网口令格式。"
            directP2PFeedback = msg
            directP2PFeedbackIsError = true
            return msg
        }

        let previousName = settings.directP2P?.networkName
        let keepCache = previousName?.caseInsensitiveCompare(payload.networkName) == .orderedSame
        let useBuiltin = settings.directP2P?.useBuiltinPublicPeers ?? true
        let routeMode = settings.directP2P?.routeMode ?? directP2PRouteMode

        do {
            let config = try DirectP2PConfig.createProtected(
                networkName: payload.networkName,
                plaintextNetworkSecret: payload.networkSecret,
                label: payload.label,
                peerUrls: payload.peerUrls.isEmpty ? nil : payload.peerUrls,
                useBuiltinPublicPeers: useBuiltin,
                routeMode: routeMode,
                enabled: true,
                autoStartWithApp: true
            )

            settings.directP2P = config
            if !keepCache {
                settings.directP2PCachedDevices = []
                directP2PDiscoveredDevices = []
            }
            settings.networkMode = .directP2P
            activeNetworkMode = .directP2P
            easyTierRouteMode = config.routeMode
            try settingsStore.save(settings)

            directP2PImportUriInput = ""
            syncDirectP2PFieldsFromSettings()
            hydrateDirectP2PCachedDevicesForDisplay()
            rebuildUnifiedDevices()

            let labelSuffix = payload.label.map { "（\($0)）" } ?? ""
            if let targetHost = payload.targetHost, !targetHost.isEmpty {
                let isSelfTarget = targetHost.deviceKey?.caseInsensitiveCompare(localDeviceKey) == .orderedSame
                if !isSelfTarget {
                    directP2PFeedback = "已加入网络\(labelSuffix)，正在连接「\(targetHost.displayName)」…"
                    directP2PFeedbackIsError = false
                    beginPendingAutoConnect(to: targetHost)
                    return nil
                }
            }

            directP2PFeedback = "已导入 P2P 组网\(labelSuffix)：\(payload.networkName)。"
            directP2PFeedbackIsError = false
            showBanner("已加入 P2P 组网「\(payload.label ?? payload.networkName)」，正在建立隧道…", tone: .ready)

            Task { @MainActor [weak self] in
                guard let self else { return }
                await self.startEasyTier(silent: true, forceRestart: true)
                await self.discoverDirectP2PPeers(silent: true)
            }
            return nil
        } catch {
            let msg = "保存组网配置失败：\(error.localizedDescription)"
            directP2PFeedback = msg
            directP2PFeedbackIsError = true
            return msg
        }
    }

    public func cancelPendingAutoConnect() {
        pendingAutoConnectGeneration &+= 1
        pendingAutoConnectTask?.cancel()
        pendingAutoConnectTask = nil
        pendingAutoConnectTarget = nil
        pendingAutoConnectStatusText = nil
        pendingAutoConnectTriggered = false
    }

    private func findBestMatch(
        for target: DirectP2PInviteTargetHost,
        in devices: [UnifiedDeviceItem]
    ) -> UnifiedDeviceItem? {
        target.findBestMatch(
            in: devices,
            deviceKey: { $0.deviceKey },
            virtualIpv4: { $0.directP2PDevice?.virtualIpv4 ?? $0.syncedDevice?.virtualIpv4 ?? $0.primaryHost },
            lanIpv4: { $0.syncedDevice?.lanIpv4 ?? $0.manualProfile?.hostAddress },
            hostName: { $0.directP2PDevice?.hostname ?? $0.syncedDevice?.hostname ?? $0.displayName },
            displayName: { $0.displayName }
        )
    }

    private func beginPendingAutoConnect(to targetHost: DirectP2PInviteTargetHost) {
        pendingAutoConnectGeneration &+= 1
        let gen = pendingAutoConnectGeneration
        pendingAutoConnectTask?.cancel()
        pendingAutoConnectTarget = targetHost
        pendingAutoConnectTriggered = false
        pendingAutoConnectStatusText = "正在探测「\(targetHost.displayName)」，在线后自动发起连接…"
        deviceSearchText = ""
        switchToDevicesTabToken = UUID()
        rebuildUnifiedDevices()
        showBanner("已加入组网，正在查找目标主机「\(targetHost.displayName)」…", tone: .accent)

        pendingAutoConnectTask = Task { @MainActor [weak self] in
            guard let self else { return }

            // Start/restart EasyTier tunnel for P2P discovery.
            await self.startEasyTier(silent: true, forceRestart: true)

            let maxAttempts = 18
            for attempt in 0..<maxAttempts {
                guard !Task.isCancelled,
                      gen == self.pendingAutoConnectGeneration,
                      self.pendingAutoConnectTarget != nil,
                      self.activeNetworkMode == .directP2P,
                      !self.pendingAutoConnectTriggered,
                      !self.isInRemoteSession else {
                    return
                }

                // Fast path: check direct LAN reachability on the first few iterations if lanIpv4 is present.
                if attempt < 3,
                   let lanIp = targetHost.lanIpv4, !lanIp.isEmpty,
                   let authKey = self.activeDirectP2PAgentAuthKey, !authKey.isEmpty {
                    self.pendingAutoConnectStatusText = "正在探测局域网直连 \(lanIp)…"
                    let (ok, info, _) = await self.peerClient.getInfo(
                        targetHost: lanIp,
                        agentPort: AgentIpcConstants.defaultAgentPort,
                        agentAuthKey: authKey,
                        timeoutOverride: 1.6
                    )
                    guard !Task.isCancelled,
                          gen == self.pendingAutoConnectGeneration,
                          self.pendingAutoConnectTarget != nil,
                          !self.pendingAutoConnectTriggered,
                          !self.isInRemoteSession else {
                        return
                    }
                    if ok, let info {
                        let keyMatches = targetHost.deviceKey == nil ||
                            info.deviceKey.isEmpty ||
                            info.deviceKey.caseInsensitiveCompare(targetHost.deviceKey!) == .orderedSame
                        if keyMatches && !info.isBeingControlled && !info.isControllingOther {
                            let resolvedKey = info.deviceKey.isEmpty ? (targetHost.deviceKey ?? lanIp) : info.deviceKey
                            let resolvedName = info.hostname.isEmpty ? targetHost.displayName : info.hostname
                            let discovered = DirectP2PDiscoveredDevice(
                                deviceKey: resolvedKey,
                                displayName: resolvedName,
                                hostname: resolvedName,
                                virtualIpv4: targetHost.virtualIpv4 ?? lanIp,
                                isOnline: true,
                                isPublicRelay: false,
                                connectionType: EasyTierPeerHelpers.connectionTypeP2P,
                                latencyMs: 1.0,
                                protocolName: "lan",
                                sunshineReady: info.sunshineReady,
                                sunshinePort: info.sunshinePort > 0 ? info.sunshinePort : DirectP2PCachedDevice.defaultSunshinePort,
                                agentPort: AgentIpcConstants.defaultAgentPort,
                                securityPinRequired: info.securityPinRequired,
                                supportsLiteConsole: info.supportsLiteConsole ?? false,
                                agentVersion: info.agentVersion,
                                lastSeenUtc: Int64(Date().timeIntervalSince1970)
                            )
                            self.directP2PDiscoveredDevices.removeAll {
                                $0.deviceKey.caseInsensitiveCompare(resolvedKey) == .orderedSame
                            }
                            self.directP2PDiscoveredDevices.insert(discovered, at: 0)
                            self.rebuildUnifiedDevices()
                            if let matched = self.findBestMatch(for: targetHost, in: self.unifiedDevices) {
                                self.highlightedTargetDeviceKey = matched.uniqueKey
                                self.selectedDeviceKey = matched.uniqueKey
                                self.pendingAutoConnectTriggered = true
                                self.pendingAutoConnectTarget = nil
                                self.pendingAutoConnectStatusText = nil
                                self.pendingAutoConnectTask = nil
                                await self.connectDevice(matched, directLanHostOverride: lanIp)
                                return
                            }
                        }
                    }
                }

                self.pendingAutoConnectStatusText = "正在探测「\(targetHost.displayName)」，在线后自动发起连接…"
                await self.refreshEasyTierStatus()
                await self.discoverDirectP2PPeers(silent: true)

                guard !Task.isCancelled,
                      gen == self.pendingAutoConnectGeneration,
                      self.pendingAutoConnectTarget != nil,
                      !self.pendingAutoConnectTriggered,
                      !self.isInRemoteSession else {
                    return
                }

                if let matched = self.findBestMatch(for: targetHost, in: self.unifiedDevices),
                   matched.isOnline && !matched.isBusy {
                    self.highlightedTargetDeviceKey = matched.uniqueKey
                    self.selectedDeviceKey = matched.uniqueKey
                    self.pendingAutoConnectTriggered = true
                    self.pendingAutoConnectTarget = nil
                    self.pendingAutoConnectStatusText = nil
                    self.pendingAutoConnectTask = nil
                    await self.connectDevice(matched)
                    return
                }

                try? await Task.sleep(nanoseconds: 2_000_000_000)
            }

            if gen == self.pendingAutoConnectGeneration && self.pendingAutoConnectTarget != nil {
                self.pendingAutoConnectTarget = nil
                self.pendingAutoConnectStatusText = nil
                self.pendingAutoConnectTask = nil
                self.showBanner("暂未探测到「\(targetHost.displayName)」在线，请确认目标电脑已启动 RemoteDesk 后在列表点击连接。", tone: .warning)
            }
        }
    }

    public func saveDirectP2PAdvancedConfig() async -> String? {
        let name = directP2PNetworkNameInput.trimmingCharacters(in: .whitespacesAndNewlines)
        let secret = directP2PNetworkSecretInput.trimmingCharacters(in: .whitespacesAndNewlines)

        let (valid, validationErr) = DirectP2PInviteUri.tryValidateStrength(
            networkName: name,
            networkSecret: secret
        )
        guard valid else {
            let msg = validationErr ?? "组网名称或密钥不符合安全强度要求。"
            directP2PFeedback = msg
            directP2PFeedbackIsError = true
            return msg
        }

        if !directP2PUseBuiltinPeers && directP2PCustomPeerUrls.isEmpty {
            let msg = "请开启内置公共节点，或至少添加一个自定义中继节点地址。"
            directP2PFeedback = msg
            directP2PFeedbackIsError = true
            return msg
        }

        let previousName = settings.directP2P?.networkName
        let keepCache = previousName?.caseInsensitiveCompare(name) == .orderedSame

        do {
            let config = try DirectP2PConfig.createProtected(
                networkName: name,
                plaintextNetworkSecret: secret,
                label: directP2PLabelInput,
                peerUrls: directP2PCustomPeerUrls.isEmpty ? nil : directP2PCustomPeerUrls,
                useBuiltinPublicPeers: directP2PUseBuiltinPeers,
                routeMode: directP2PRouteMode,
                enabled: true,
                autoStartWithApp: true
            )

            settings.directP2P = config
            if !keepCache {
                settings.directP2PCachedDevices = []
                directP2PDiscoveredDevices = []
            }
            settings.networkMode = .directP2P
            activeNetworkMode = .directP2P
            easyTierRouteMode = config.routeMode
            try settingsStore.save(settings)

            syncDirectP2PFieldsFromSettings()
            hydrateDirectP2PCachedDevicesForDisplay()
            rebuildUnifiedDevices()

            directP2PFeedback = "高级设置已保存并生效。"
            directP2PFeedbackIsError = false
            showBanner("已保存 P2P 高级设置。", tone: .ready)

            await startEasyTier(silent: true, forceRestart: true)
            await discoverDirectP2PPeers(silent: true)
            return nil
        } catch {
            let msg = error.localizedDescription
            directP2PFeedback = msg
            directP2PFeedbackIsError = true
            return msg
        }
    }

    public func setDirectP2PUseBuiltinPeers(_ enabled: Bool) async {
        directP2PUseBuiltinPeers = enabled
        guard var d2p = settings.directP2P else { return }
        if !enabled && (d2p.peerUrls?.isEmpty ?? true) {
            directP2PFeedback = "已关闭内置公共节点，请至少添加一个自定义引导节点以便组网。"
            directP2PFeedbackIsError = true
        }
        d2p.useBuiltinPublicPeers = enabled
        settings.directP2P = d2p
        persistSettingsQuietly()
        if activeNetworkMode == .directP2P && d2p.hasCredentials && !effectiveDirectP2PPeerUrls.isEmpty {
            await startEasyTier(silent: true, forceRestart: true)
        }
    }

    public func addDirectP2PCustomPeerUrl() async {
        let raw = directP2PNewPeerUrlInput.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !raw.isEmpty else { return }

        do {
            let validated = try EasyTierConfig.validatePeerUrl(raw)
            guard !validated.isEmpty else {
                publicRelayFeedback = "请输入有效的引导节点 URL（如 tcp://host:11010）。"
                return
            }
            if directP2PCustomPeerUrls.contains(where: { $0.caseInsensitiveCompare(validated) == .orderedSame }) {
                publicRelayFeedback = "该引导节点已存在于自定义列表中。"
                return
            }
            if directP2PCustomPeerUrls.count >= EasyTierConfig.maxEffectivePeerUrls {
                publicRelayFeedback = "最多支持配置 \(EasyTierConfig.maxEffectivePeerUrls) 个自定义引导节点。"
                return
            }

            directP2PCustomPeerUrls.append(validated)
            directP2PNewPeerUrlInput = ""
            if var d2p = settings.directP2P {
                d2p.peerUrls = directP2PCustomPeerUrls
                settings.directP2P = d2p
                persistSettingsQuietly()
            }
            publicRelayFeedback = "已添加自定义引导节点：\(validated)"
            if activeNetworkMode == .directP2P && hasDirectP2PConfig {
                await startEasyTier(silent: true, forceRestart: true)
            }
        } catch {
            publicRelayFeedback = error.localizedDescription
        }
    }

    public func removeDirectP2PCustomPeerUrl(_ url: String) async {
        directP2PCustomPeerUrls.removeAll { $0.caseInsensitiveCompare(url) == .orderedSame }
        if var d2p = settings.directP2P {
            d2p.peerUrls = directP2PCustomPeerUrls.isEmpty ? nil : directP2PCustomPeerUrls
            settings.directP2P = d2p
            persistSettingsQuietly()
        }
        publicRelayFeedback = "已移除自定义引导节点。"
        if activeNetworkMode == .directP2P && hasDirectP2PConfig && !effectiveDirectP2PPeerUrls.isEmpty {
            await startEasyTier(silent: true, forceRestart: true)
        }
    }

    public func refreshPublicRelayCatalog() async {
        guard !isRefreshingPublicRelays else { return }
        isRefreshingPublicRelays = true
        defer { isRefreshingPublicRelays = false }

        let result = await PublicRelayCatalog.fetchRemotePeers(
            updateRepository: settings.updateRepository,
            downloadMirrorPrefix: settings.downloadMirrorPrefix
        )

        if result.succeeded {
            settings.publicRelayCache = PublicRelayCache(
                peers: result.peers,
                fetchedAtUtc: result.fetchedAtUtc,
                sourceUrl: result.sourceUrl
            )
            persistSettingsQuietly()
            publicRelayFeedback = "已刷新公共引导节点清单（共 \(result.peers.count) 个节点）。"
            showBanner("已刷新公共引导节点（\(result.peers.count) 个）。", tone: .ready)
            if activeNetworkMode == .directP2P && hasDirectP2PConfig && (settings.directP2P?.useBuiltinPublicPeers ?? true) {
                await startEasyTier(silent: true, forceRestart: true)
            }
        } else {
            publicRelayFeedback = result.errorMessage ?? "刷新失败，已回退使用内置公共引导节点。"
            showBanner(publicRelayFeedback!, tone: .warning)
        }
    }

    public func copyActiveDirectP2PInviteUri() {
        guard let uri = activeDirectP2PInviteUri, !uri.isEmpty else {
            showBanner("尚未生成 P2P 组网口令。", tone: .warning)
            return
        }
        copyToPasteboard(uri)
        showBanner("已复制完整组网口令，请仅限本人设备使用。", tone: .ready)
    }

    public func refreshDirectP2PNow() async {
        guard activeNetworkMode == .directP2P else { return }
        if hasDirectP2PConfig && !easyTierRunning {
            await startEasyTier(silent: true)
        }
        await refreshEasyTierStatus()
        await discoverDirectP2PPeers(silent: false)
    }

    /// Discovers RemoteDesk hosts inside the DirectP2P EasyTier mesh.
    /// Because iOS operates in `no-tun` FFI mode without a TUN interface, this method hot-patches
    /// temporary loopback `[[port_forward]]` rules (`127.0.0.1:48200+i -> peerIp:47999`) while
    /// preserving any active tunnel target rules, then runs `DirectP2PPeerDiscovery.discover(...)`
    /// with `probeEndpointResolver`.
    public func discoverDirectP2PPeers(silent: Bool = true) async {
        guard activeNetworkMode == .directP2P else { return }
        guard let authKey = activeDirectP2PAgentAuthKey, !authKey.isEmpty else {
            hydrateDirectP2PCachedDevicesForDisplay()
            rebuildUnifiedDevices()
            return
        }

        // Never hot-patch port forwards while a remote stream, pairing flow, or Lite Console open is in-flight.
        if isInRemoteSession || isConnectingOrPairing || isOpeningLiteConsole {
            return
        }
        if isDiscoveringDirectP2P {
            return
        }

        isDiscoveringDirectP2P = true
        directP2PDiscoveryGeneration &+= 1
        let gen = directP2PDiscoveryGeneration
        lastDirectP2PDiscoveryAt = Date()
        defer { isDiscoveringDirectP2P = false }

        let allPeers = easyTierPeerRows.map(\.peer)
        let localV4 = effectiveLocalVirtualIpv4
        let localHost = UIDevice.current.name
        let usingPublicRelay = isUsingPublicRelayPeers

        let candidates = DirectP2PPeerDiscovery.filterProbeCandidates(
            easyTierPeers: allPeers,
            localVirtualIpv4: localV4,
            localHostName: localHost
        )

        guard easyTierRunning, !candidates.isEmpty else {
            let merged = DirectP2PPeerDiscovery.mergeDiscoveryResults(
                onlineProbes: [],
                existingCachedDevices: settings.directP2PCachedDevices,
                deviceAliases: settings.deviceAliases,
                localDeviceKey: localDeviceKey,
                agentPort: AgentIpcConstants.defaultAgentPort,
                usingPublicRelay: usingPublicRelay
            )
            if gen == directP2PDiscoveryGeneration && activeNetworkMode == .directP2P {
                directP2PDiscoveredDevices = merged.devices
                rebuildUnifiedDevices()
                if !silent {
                    let msg = easyTierRunning
                        ? "暂未发现同组网其他在线节点（保留 \(merged.offlineCachedCount) 台离线缓存设备）。"
                        : "EasyTier 隧道尚未就绪，保留 \(merged.offlineCachedCount) 台离线缓存设备。"
                    showBanner(msg, tone: .neutral)
                }
            }
            return
        }

        let maxProbePeers = 16
        let boundedCandidates = Array(candidates.prefix(maxProbePeers))
        let probePortBase = 48200
        var probePortByIp: [String: Int] = [:]
        var rules: [EasyTierPortForwardRule] = []

        if let activeTarget = activeTunnelTargetIp, !activeTarget.isEmpty,
           let baseRules = try? EasyTierNoTunConfigBuilder.defaultPortForwards(
               targetVirtualIp: activeTarget,
               sunshinePort: activeTunnelSunshinePort,
               agentPort: activeTunnelAgentPort
           ) {
            rules.append(contentsOf: baseRules)
        }

        for (idx, peer) in boundedCandidates.enumerated() {
            let localPort = probePortBase + idx
            let cleanIp = EasyTierPeerHelpers.stripCidrSuffix(peer.virtualIpv4)
                .trimmingCharacters(in: .whitespacesAndNewlines)
            guard !cleanIp.isEmpty else { continue }
            probePortByIp[cleanIp.lowercased()] = localPort
            rules.append(EasyTierPortForwardRule(
                localPort: localPort,
                targetVirtualIp: cleanIp,
                targetPort: AgentIpcConstants.defaultAgentPort,
                proto: .tcp
            ))
        }

        let bridge = easyTierBridge
        let rulesSnapshot = rules
        let patchedOk: Bool = await Task.detached(priority: .utility) {
            guard bridge.isRunning, bridge.supportsJsonRpcHotPatch else {
                return false
            }
            do {
                try bridge.patchPortForwards(rulesSnapshot)
                return true
            } catch {
                return false
            }
        }.value

        if patchedOk {
            try? await Task.sleep(nanoseconds: 140_000_000)
        }

        guard gen == directP2PDiscoveryGeneration, activeNetworkMode == .directP2P else {
            return
        }

        let portLookup = probePortByIp
        let result: DirectP2PDiscoveryResult
        if patchedOk {
            result = await DirectP2PPeerDiscovery.discover(
                easyTierPeers: boundedCandidates,
                agentAuthKey: authKey,
                existingCachedDevices: settings.directP2PCachedDevices,
                peerClient: peerClient,
                deviceAliases: settings.deviceAliases,
                localDeviceKey: localDeviceKey,
                localVirtualIpv4: localV4,
                localHostName: localHost,
                agentPort: AgentIpcConstants.defaultAgentPort,
                usingPublicRelay: usingPublicRelay,
                probeTimeout: DirectP2PPeerDiscovery.defaultProbeTimeout,
                maxConcurrency: DirectP2PPeerDiscovery.defaultMaxConcurrency,
                probeEndpointResolver: { peer in
                    let key = EasyTierPeerHelpers.stripCidrSuffix(peer.virtualIpv4)
                        .trimmingCharacters(in: .whitespacesAndNewlines)
                        .lowercased()
                    guard let mappedPort = portLookup[key] else { return nil }
                    return (host: "127.0.0.1", port: mappedPort)
                }
            )
        } else {
            result = DirectP2PPeerDiscovery.mergeDiscoveryResults(
                onlineProbes: [],
                existingCachedDevices: settings.directP2PCachedDevices,
                deviceAliases: settings.deviceAliases,
                localDeviceKey: localDeviceKey,
                agentPort: AgentIpcConstants.defaultAgentPort,
                usingPublicRelay: usingPublicRelay
            )
        }

        guard gen == directP2PDiscoveryGeneration, activeNetworkMode == .directP2P else {
            return
        }

        directP2PDiscoveredDevices = result.devices
        if settings.directP2PCachedDevices != result.updatedCache {
            settings.directP2PCachedDevices = result.updatedCache
            persistSettingsQuietly()
        }
        rebuildUnifiedDevices()

        if !silent {
            showBanner(
                "P2P 发现完成：\(result.onlineDeviceCount) 台在线 / \(result.offlineCachedCount) 台离线缓存。",
                tone: result.onlineDeviceCount > 0 ? .ready : .neutral
            )
        }
    }

    private func hydrateDirectP2PCachedDevicesForDisplay() {
        let merged = DirectP2PPeerDiscovery.mergeDiscoveryResults(
            onlineProbes: [],
            existingCachedDevices: settings.directP2PCachedDevices,
            deviceAliases: settings.deviceAliases,
            localDeviceKey: localDeviceKey,
            agentPort: AgentIpcConstants.defaultAgentPort,
            usingPublicRelay: isUsingPublicRelayPeers
        )
        directP2PDiscoveredDevices = merged.devices
    }

    private func syncDirectP2PFieldsFromSettings() {
        if let d2p = settings.directP2P {
            directP2PLabelInput = d2p.label ?? ""
            directP2PNetworkNameInput = d2p.networkName
            directP2PNetworkSecretInput = d2p.tryUnprotectNetworkSecret() ?? ""
            directP2PUseBuiltinPeers = d2p.useBuiltinPublicPeers
            directP2PCustomPeerUrls = d2p.peerUrls ?? []
            directP2PRouteMode = d2p.routeMode
            if activeNetworkMode == .directP2P {
                easyTierRouteMode = d2p.routeMode
            }
        } else {
            directP2PLabelInput = ""
            directP2PNetworkNameInput = ""
            directP2PNetworkSecretInput = ""
            directP2PUseBuiltinPeers = true
            directP2PCustomPeerUrls = []
            directP2PRouteMode = .autoDirect
        }
    }

    // MARK: - EasyTier No-Tun Control

    private func ensureEasyTierStartedIfConfigured() async {
        guard !easyTierRunning, !isStartingEasyTier else { return }
        if activeNetworkMode == .directP2P {
            guard let d2p = settings.directP2P,
                  d2p.enabled,
                  d2p.hasCredentials,
                  d2p.tryUnprotectNetworkSecret() != nil,
                  !effectiveDirectP2PPeerUrls.isEmpty else {
                return
            }
        } else if activeNetworkMode == .cloudSync {
            let hasMesh = settings.account?.meshConfig.map {
                !$0.networkName.isEmpty && !$0.networkSecret.isEmpty
            } ?? false
            let hasEt = settings.easyTier.map {
                $0.enabled && !$0.networkName.isEmpty && !$0.networkSecret.isEmpty
            } ?? false
            guard hasMesh || hasEt else { return }
        } else {
            guard let et = settings.easyTier, et.enabled, !et.networkName.isEmpty, !et.networkSecret.isEmpty else {
                return
            }
        }
        let bridge = easyTierBridge
        let available = await Task.detached(priority: .utility) { bridge.isAvailable }.value
        guard available else { return }
        await startEasyTier(silent: true)
    }

    public func startEasyTier(silent: Bool = false, forceRestart: Bool = false) async {
        guard !isStartingEasyTier else { return }
        if silent && (isOpeningLiteConsole || isConnectingOrPairing) { return }
        let bridge = easyTierBridge
        let available = await Task.detached(priority: .utility) { bridge.isAvailable }.value
        easyTierAvailable = available
        guard available else {
            easyTierDetailMessage = "未链接 libeasytier_ffi.a（等待原生库构建）"
            if !silent { showBanner("当前构建未包含 EasyTier FFI 原生库，请使用局域网直连或重新打包。", tone: .warning) }
            return
        }

        isStartingEasyTier = true
        defer { isStartingEasyTier = false }
        let startGen = tunnelConfigGeneration

        do {
            let defaultTargetIp: String? = {
                if let active = activeTunnelTargetIp, activeTunnelNetworkMode == activeNetworkMode {
                    return active
                }
                if activeNetworkMode == .directP2P {
                    return directP2PDiscoveredDevices.first(where: { $0.isOnline && !$0.virtualIpv4.isEmpty })?.virtualIpv4
                }
                return remoteSyncedDevices.first(where: { $0.isOnline && !$0.virtualIpv4.isEmpty })?.virtualIpv4
            }()
            let targetIp = defaultTargetIp.map {
                EasyTierPeerHelpers.stripCidrSuffix($0).trimmingCharacters(in: .whitespacesAndNewlines)
            }.flatMap { $0.isEmpty ? nil : $0 }
            let currentRouteMode = easyTierRouteMode
            guard let noTunCfg = try buildEffectiveNoTunConfig(
                targetVirtualIp: targetIp,
                sunshinePort: activeTunnelSunshinePort,
                agentPort: activeTunnelAgentPort,
                routeMode: currentRouteMode
            ) else {
                if !silent {
                    let msg = activeNetworkMode == .directP2P
                        ? "请先创建或导入 P2P 组网口令。"
                        : "请先登录同步账号或展开填写手动组网参数。"
                    showBanner(msg, tone: .warning)
                }
                return
            }

            let shouldColdRestart = forceRestart || (activeTunnelNetworkMode != nil && activeTunnelNetworkMode != activeNetworkMode)
            // Offload Rust FFI startup (Tokio runtime + UDP sockets) off @MainActor so the UI
            // remains responsive and iOS can present Local Network permission prompts cleanly.
            try await Task.detached(priority: .utility) {
                if shouldColdRestart {
                    try bridge.start(config: noTunCfg)
                } else {
                    try bridge.startOrHotPatch(config: noTunCfg)
                }
            }.value
            if startGen == tunnelConfigGeneration {
                activeTunnelTargetIp = targetIp
                activeTunnelRouteMode = currentRouteMode
                activeTunnelNetworkMode = activeNetworkMode
            }
            easyTierRunning = true
            easyTierDetailMessage = activeNetworkMode == .directP2P
                ? "P2P 直连组网运行中（自动分配虚拟 IP）"
                : "EasyTier no-tun 隧道运行中（无需 VPN 权限）"
            try? await Task.sleep(nanoseconds: 350_000_000)
            await refreshEasyTierStatus()
            if !silent {
                showBanner("EasyTier no-tun 虚拟组网已启动。", tone: .ready)
            }
        } catch {
            easyTierRunning = false
            easyTierDetailMessage = "EasyTier 启动失败：\(error.localizedDescription)"
            if !silent { showBanner(easyTierDetailMessage, tone: .danger) }
        }
    }

    public func stopEasyTier(silent: Bool = false) async {
        easyTierRouteRefreshTask?.cancel()
        easyTierRouteRefreshTask = nil
        let bridge = easyTierBridge
        await Task.detached(priority: .utility) {
            try? bridge.stop()
        }.value
        easyTierRunning = false
        activeTunnelTargetIp = nil
        activeTunnelRouteMode = nil
        activeTunnelNetworkMode = nil
        easyTierPeerRows = []
        easyTierDetailMessage = "EasyTier no-tun 隧道已停止"
        if !silent {
            showBanner("已停止 EasyTier 虚拟组网。", tone: .neutral)
        }
    }

    public func setEasyTierRouteMode(_ mode: EasyTierRouteMode) async {
        let savedMode: EasyTierRouteMode = activeNetworkMode == .directP2P
            ? (settings.directP2P?.routeMode ?? directP2PRouteMode)
            : (settings.easyTier?.routeMode ?? .autoDirect)
        if easyTierRouteMode != mode {
            easyTierRouteMode = mode
        }
        if activeNetworkMode == .directP2P {
            directP2PRouteMode = mode
        }
        guard savedMode != mode else { return }

        easyTierRouteRefreshTask?.cancel()
        easyTierRouteRefreshTask = nil

        if activeNetworkMode == .directP2P {
            if var d2p = settings.directP2P {
                d2p.routeMode = mode
                settings.directP2P = d2p
                persistSettingsQuietly()
            }
        } else {
            var updated = settings.easyTier ?? EasyTierConfig()
            updated.routeMode = mode
            settings.easyTier = updated
            persistSettingsQuietly()
        }

        guard easyTierRunning else {
            easyTierFeedback = "路由模式已切换为「\(mode.displayName)」，下次启动隧道时生效。"
            return
        }

        let bridge = easyTierBridge
        let available = await Task.detached(priority: .utility) { bridge.isAvailable }.value
        guard available else { return }

        do {
            let rawTargetIp = activeTunnelTargetIp
                ?? (activeNetworkMode == .directP2P
                    ? directP2PDiscoveredDevices.first(where: { $0.isOnline && !$0.virtualIpv4.isEmpty })?.virtualIpv4
                    : remoteSyncedDevices.first(where: { $0.isOnline && !$0.virtualIpv4.isEmpty })?.virtualIpv4)
            let targetIp = rawTargetIp.map {
                EasyTierPeerHelpers.stripCidrSuffix($0).trimmingCharacters(in: .whitespacesAndNewlines)
            }.flatMap { $0.isEmpty ? nil : $0 }
            guard let noTunCfg = try buildEffectiveNoTunConfig(
                targetVirtualIp: targetIp,
                sunshinePort: activeTunnelSunshinePort,
                agentPort: activeTunnelAgentPort,
                routeMode: mode
            ) else {
                return
            }
            try await Task.detached(priority: .utility) {
                try bridge.startOrHotPatch(config: noTunCfg)
            }.value
            activeTunnelTargetIp = targetIp
            activeTunnelRouteMode = mode
            activeTunnelNetworkMode = activeNetworkMode
            easyTierRunning = true
            easyTierDetailMessage = "EasyTier no-tun 隧道运行中（\(mode.displayName)）"
            try? await Task.sleep(nanoseconds: 350_000_000)
            await refreshEasyTierStatus()
            scheduleEasyTierPostSwitchRefresh()
            showBanner("已切换路由模式为「\(mode.displayName)」并重启隧道。", tone: .ready)
        } catch {
            easyTierDetailMessage = "切换路由模式失败：\(error.localizedDescription)"
            showBanner(easyTierDetailMessage, tone: .danger)
        }
    }

    private func scheduleEasyTierPostSwitchRefresh() {
        easyTierRouteRefreshTask?.cancel()
        easyTierRouteRefreshTask = Task { [weak self] in
            let delaysMs: [UInt64] = [600, 1800, 3500, 6000]
            var elapsedMs: UInt64 = 0
            for targetMs in delaysMs {
                let waitMs = targetMs > elapsedMs ? targetMs - elapsedMs : 0
                elapsedMs = targetMs
                if waitMs > 0 {
                    try? await Task.sleep(nanoseconds: waitMs * 1_000_000)
                }
                guard let self, !Task.isCancelled else { return }
                await self.refreshEasyTierStatus()
                guard !Task.isCancelled else { return }
                if !self.easyTierRunning { return }
                let hasRemotePeer = self.easyTierPeerRows.contains {
                    !$0.isSelf && !$0.peer.virtualIpv4.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                }
                if hasRemotePeer { return }
            }
        }
    }

    public func saveManualEasyTierConfig() async {
        let draft = EasyTierConfig(
            enabled: true,
            networkName: manualEasyTierNetworkName.trimmingCharacters(in: .whitespacesAndNewlines),
            networkSecret: manualEasyTierSecret.trimmingCharacters(in: .whitespacesAndNewlines),
            virtualIpv4: manualEasyTierAutoAssign ? nil : manualEasyTierVirtualIpv4.trimmingCharacters(in: .whitespacesAndNewlines),
            autoAssignIpv4: manualEasyTierAutoAssign,
            peerUrl: manualEasyTierPeerUrl.trimmingCharacters(in: .whitespacesAndNewlines),
            fallbackPeerUrl: settings.easyTier?.fallbackPeerUrl,
            enableRelayFallback: true,
            autoStartWithApp: true,
            routeMode: easyTierRouteMode
        )
        do {
            let validated = try EasyTierConfig.validate(draft)
            settings.easyTier = validated
            try settingsStore.save(settings)
            easyTierFeedback = "组网参数已保存。"
            showBanner("EasyTier no-tun 组网参数已保存。", tone: .ready)
        } catch {
            easyTierFeedback = error.localizedDescription
        }
    }

    public func refreshEasyTierStatus() async {
        let bridge = easyTierBridge
        let snapshot = await Task.detached(priority: .utility) { () -> (Bool, Bool, [EasyTierNetworkInstanceInfo]) in
            let available = bridge.isAvailable
            guard available else { return (false, false, []) }
            let infos = (try? bridge.collectNetworkInfos()) ?? []
            return (true, bridge.isRunning, infos)
        }.value

        let (available, bridgeRunning, infos) = snapshot
        easyTierAvailable = available
        guard available else {
            easyTierDetailMessage = "未链接 EasyTier FFI 原生库"
            return
        }
        let primary = infos.first
        let running = bridgeRunning || (primary?.running ?? false)
        easyTierRunning = running
        if let v4 = infos.compactMap(\.localVirtualIpv4).first(where: { !$0.isEmpty }) {
            easyTierVirtualIpv4 = v4
        }
        let allPeers = infos.flatMap(\.peers)
        if running {
            easyTierDetailMessage = activeNetworkMode == .directP2P
                ? "P2P no-tun 运行中 · 已发现 \(allPeers.count) 个节点"
                : "no-tun 运行中 · 已发现 \(allPeers.count) 个节点"
        } else if let err = primary?.errorMessage, !err.isEmpty {
            easyTierDetailMessage = "EasyTier 异常：\(err)"
        } else {
            easyTierDetailMessage = "EasyTier no-tun 未启动"
        }
        let previousPeerIps = Set(easyTierPeerRows.map { $0.peer.virtualIpv4.lowercased() })
        rebuildEasyTierPeerRows(from: allPeers)
        let currentPeerIps = Set(easyTierPeerRows.map { $0.peer.virtualIpv4.lowercased() })
        rebuildUnifiedDevices()

        if activeNetworkMode == .directP2P &&
            running &&
            hasDirectP2PConfig &&
            !isDiscoveringDirectP2P &&
            (currentPeerIps != previousPeerIps || Date().timeIntervalSince(lastDirectP2PDiscoveryAt) >= 12.0) {
            Task { @MainActor [weak self] in
                await self?.discoverDirectP2PPeers(silent: true)
            }
        }
    }

    private func configureAndAwaitNoTunTunnel(
        targetVirtualIp: String,
        sunshinePort: Int,
        agentPort: Int,
        forceRestart: Bool = false
    ) async -> (ready: Bool, failureReason: String?) {
        let cleanTargetIp = EasyTierPeerHelpers.stripCidrSuffix(targetVirtualIp)
            .trimmingCharacters(in: .whitespacesAndNewlines)
        guard !cleanTargetIp.isEmpty else {
            return (false, "目标设备缺少有效的 EasyTier 虚拟 IP。")
        }

        let bridge = easyTierBridge
        let available = await Task.detached(priority: .utility) { bridge.isAvailable }.value
        guard available else {
            return (false, "当前构建未包含 EasyTier FFI 原生库，无法建立 no-tun 隧道。")
        }

        let currentRouteMode = easyTierRouteMode
        let candidateNoTunCfg: EasyTierNoTunConfig?
        do {
            candidateNoTunCfg = try buildEffectiveNoTunConfig(
                targetVirtualIp: cleanTargetIp,
                sunshinePort: sunshinePort,
                agentPort: agentPort,
                routeMode: currentRouteMode
            )
        } catch {
            return (false, "EasyTier no-tun 端口转发配置失败：\(error.localizedDescription)")
        }

        guard let noTunCfg = candidateNoTunCfg else {
            let msg = activeNetworkMode == .directP2P
                ? "尚未配置 P2P 组网口令，请先在「网络与账号」页创建或导入口令。"
                : "尚未配置 EasyTier 组网参数，请先登录同步账号或手动填写组网信息。"
            return (false, msg)
        }

        tunnelConfigGeneration &+= 1
        let bridgeHasForward = await Task.detached(priority: .utility) {
            bridge.hasActiveTcpPortForward(
                localPort: agentPort,
                targetVirtualIp: cleanTargetIp
            )
        }.value
        let modeChanged = (activeTunnelNetworkMode != nil && activeTunnelNetworkMode != activeNetworkMode)
        let needsReconfigure = forceRestart ||
            modeChanged ||
            !easyTierRunning ||
            !bridgeHasForward ||
            activeTunnelTargetIp?.caseInsensitiveCompare(cleanTargetIp) != .orderedSame ||
            activeTunnelSunshinePort != sunshinePort ||
            activeTunnelAgentPort != agentPort ||
            activeTunnelRouteMode != currentRouteMode

        if needsReconfigure {
            do {
                let shouldColdRestart = forceRestart || modeChanged
                try await Task.detached(priority: .utility) {
                    if shouldColdRestart {
                        try bridge.start(config: noTunCfg)
                    } else {
                        try bridge.startOrHotPatch(config: noTunCfg)
                    }
                }.value
                activeTunnelTargetIp = cleanTargetIp
                activeTunnelSunshinePort = sunshinePort
                activeTunnelAgentPort = agentPort
                activeTunnelRouteMode = currentRouteMode
                activeTunnelNetworkMode = activeNetworkMode
                easyTierRunning = true
            } catch {
                return (false, "EasyTier no-tun 端口转发配置失败：\(error.localizedDescription)")
            }
        }

        // Verify BOTH local virtual IPv4 (required for EasyTier smoltcp DataPlaneRuntime readiness)
        // AND the target peer route are present. When hot-patched on an already-running instance,
        // this succeeds on iteration 0 (~1ms). On a cold DHCP start, wait up to 12 seconds.
        var lastLocalIp: String? = nil
        var lastPeerCount = 0
        for attempt in 0..<48 {
            let infos = await Task.detached(priority: .utility) {
                (try? bridge.collectNetworkInfos()) ?? []
            }.value
            let localIpv4 = infos.compactMap(\.localVirtualIpv4)
                .map { EasyTierPeerHelpers.stripCidrSuffix($0).trimmingCharacters(in: .whitespacesAndNewlines) }
                .first(where: { !$0.isEmpty })
            if let localIpv4 {
                lastLocalIp = localIpv4
                easyTierVirtualIpv4 = localIpv4
            }
            let peers = infos.flatMap(\.peers)
            lastPeerCount = peers.count
            let hasPeer = peers.contains {
                !$0.isSelf && EasyTierPeerHelpers.stripCidrSuffix($0.virtualIpv4).caseInsensitiveCompare(cleanTargetIp) == .orderedSame
            }
            if localIpv4 != nil && hasPeer {
                if needsReconfigure {
                    // Allow EasyTier's Tokio task a brief moment to bind 127.0.0.1:<agentPort>.
                    try? await Task.sleep(nanoseconds: 150_000_000)
                }
                easyTierDetailMessage = "no-tun 运行中 · 已发现 \(peers.count) 个节点"
                rebuildEasyTierPeerRows(from: peers)
                return (true, nil)
            }
            if attempt >= 2 {
                if localIpv4 == nil {
                    connectingStatusMessage = "正在等待 EasyTier 分配本机虚拟 IP…"
                } else {
                    connectingStatusMessage = "虚拟 IP \(localIpv4!) 已就绪，正在等待发现节点 \(cleanTargetIp)…"
                }
            }
            try? await Task.sleep(nanoseconds: 250_000_000)
        }

        if let lastLocalIp {
            return (
                false,
                "EasyTier 隧道尚未发现目标节点 \(cleanTargetIp) 的路由（本机虚拟 IP：\(lastLocalIp)，已发现 \(lastPeerCount) 个节点），请确认目标主机在线并重试。"
            )
        }
        return (
            false,
            "EasyTier 尚未分配本机虚拟 IP（DHCP 初始化中，已发现 \(lastPeerCount) 个节点），请等待数秒后重试连接。"
        )
    }

    private func buildEffectiveNoTunConfig(
        targetVirtualIp: String?,
        sunshinePort: Int,
        agentPort: Int,
        routeMode: EasyTierRouteMode? = nil
    ) throws -> EasyTierNoTunConfig? {
        let effectiveRouteMode = routeMode ?? easyTierRouteMode

        if activeNetworkMode == .directP2P {
            guard var d2p = settings.directP2P,
                  d2p.hasCredentials,
                  let secret = d2p.tryUnprotectNetworkSecret() else {
                return nil
            }
            d2p.routeMode = effectiveRouteMode
            return try EasyTierNoTunConfigBuilder.build(
                directP2PConfig: d2p,
                plaintextNetworkSecret: secret,
                cachedRemotePublicPeerUrls: cachedRemotePublicPeerUrls,
                targetVirtualIp: targetVirtualIp,
                sunshinePort: sunshinePort,
                agentPort: agentPort,
                hostname: localDisplayName
            )
        }

        if activeNetworkMode == .cloudSync, let mesh = settings.account?.meshConfig,
           !mesh.networkName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
           !mesh.networkSecret.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return try EasyTierNoTunConfigBuilder.build(
                meshConfig: mesh,
                assignedVirtualIp: settings.account?.assignedVirtualIpv4,
                targetVirtualIp: targetVirtualIp,
                sunshinePort: sunshinePort,
                agentPort: agentPort,
                hostname: localDisplayName,
                routeMode: effectiveRouteMode
            )
        }

        if let config = settings.easyTier,
           !config.networkName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
           !config.networkSecret.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return try buildNoTunConfig(
                from: config,
                targetVirtualIp: targetVirtualIp,
                sunshinePort: sunshinePort,
                agentPort: agentPort,
                routeMode: effectiveRouteMode
            )
        }

        return nil
    }

    private func buildNoTunConfig(
        from config: EasyTierConfig,
        targetVirtualIp: String?,
        sunshinePort: Int,
        agentPort: Int,
        routeMode: EasyTierRouteMode? = nil
    ) throws -> EasyTierNoTunConfig {
        let assignedOrStatic = config.autoAssignIpv4
            ? (activeNetworkMode == .cloudSync ? settings.account?.assignedVirtualIpv4 : nil)
            : (config.virtualIpv4 ?? (activeNetworkMode == .cloudSync ? settings.account?.assignedVirtualIpv4 : nil))
        let effectiveRouteMode = routeMode ?? easyTierRouteMode

        return try EasyTierNoTunConfigBuilder.build(
            networkName: config.networkName,
            networkSecret: config.networkSecret,
            peerUrls: config.getEffectivePeerUrls(),
            assignedVirtualIp: assignedOrStatic,
            targetVirtualIp: targetVirtualIp,
            sunshinePort: sunshinePort,
            agentPort: agentPort,
            hostname: localDisplayName,
            latencyFirst: effectiveRouteMode.usesLatencyFirst,
            disableP2p: effectiveRouteMode.disablesP2p
        )
    }

    public func addPeerAsDevice(_ row: EasyTierPeerRow) {
        let host = row.peer.virtualIpv4.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !host.isEmpty else { return }
        let name = row.peer.hostname.isEmpty ? "节点 \(host)" : String(row.peer.hostname.prefix(40))
        do {
            let profile = try DeviceProfile.create(name: name, hostAddress: host, stream: activeStreamOptions)
            settings.devices.append(profile)
            try settingsStore.save(settings)
            rebuildUnifiedDevices()
            rebuildEasyTierPeerRows(from: easyTierPeerRows.map(\.peer))
            showBanner("已将节点「\(name)」(\(host)) 添加至我的设备。", tone: .ready)
        } catch {
            showBanner("添加节点失败：\(error.localizedDescription)", tone: .danger)
        }
    }

    private func rebuildEasyTierPeerRows(from peers: [EasyTierPeerInfo]) {
        let localV4 = effectiveLocalVirtualIpv4
        let assignedV4 = activeNetworkMode == .cloudSync ? settings.account?.assignedVirtualIpv4 : nil
        let localHost = UIDevice.current.name
        let knownSyncedForClassification: [SyncedDeviceInfo] = activeNetworkMode == .directP2P
            ? directP2PDiscoveredDevices.map { $0.toSyncedDeviceInfo() }
            : syncedDevices

        easyTierPeerRows = peers.enumerated().map { idx, peer in
            let isSelf = DeviceIdentityHelper.isLocalPeer(
                peer,
                localVirtualIpv4: localV4,
                assignedVirtualIpv4: assignedV4,
                localHostName: localHost
            )
            let cls = DeviceIdentityHelper.classifyPeer(
                peer,
                isSelf: isSelf,
                syncedDevices: knownSyncedForClassification,
                localDevices: settings.devices
            )
            let (badgeText, tone): (String, RDStatusBadge.Tone) = {
                if isSelf { return (EasyTierPeerHelpers.connectionTypeSelf, .accent) }
                if peer.connectionType == EasyTierPeerHelpers.connectionTypeP2P { return (EasyTierPeerHelpers.connectionTypeP2P, .ready) }
                if peer.connectionType == EasyTierPeerHelpers.connectionTypeRelay { return (EasyTierPeerHelpers.connectionTypeRelay, .warning) }
                return (peer.connectionType.isEmpty ? EasyTierPeerHelpers.connectionTypeUnknown : peer.connectionType, .neutral)
            }()
            let latText = peer.latencyMs.map { String(format: "%.1f ms", $0) } ?? "--"
            let protoText = peer.protocolName.isEmpty ? (isSelf ? "local" : "--") : peer.protocolName
            let displayHost = peer.hostname.isEmpty ? (isSelf ? localDisplayName : "未命名节点") : peer.hostname
            let displayIp = peer.virtualIpv4.isEmpty ? "等待分配 IP" : peer.virtualIpv4

            return EasyTierPeerRow(
                id: "\(idx)-\(peer.hostname)-\(peer.virtualIpv4)",
                peer: peer,
                isSelf: isSelf,
                classification: cls,
                displayHostname: displayHost,
                displayVirtualIpv4: displayIp,
                connectionBadgeText: badgeText,
                connectionBadgeTone: tone,
                latencyText: latText,
                protocolText: protoText
            )
        }
    }

    private func syncManualEasyTierFieldsFromSettings() {
        let et = settings.easyTier ?? EasyTierConfig()
        manualEasyTierPeerUrl = et.peerUrl
        manualEasyTierNetworkName = et.networkName
        manualEasyTierSecret = et.networkSecret
        manualEasyTierVirtualIpv4 = et.virtualIpv4 ?? ""
        manualEasyTierAutoAssign = et.autoAssignIpv4
        easyTierRouteMode = et.routeMode
    }

    // MARK: - App Updates

    public func updateAutoCheckUpdates(_ enabled: Bool) {
        settings.autoCheckUpdates = enabled
        persistSettingsQuietly()
        if !enabled {
            pendingDeferredUpdateRelease = nil
            hasPendingDeferredUpdate = false
            startupUpdateCheckTask?.cancel()
            startupUpdateCheckTask = nil
            deferredUpdateResumeTask?.cancel()
            deferredUpdateResumeTask = nil
        } else if hasCompletedInitialSceneBoot && !hasTriggeredStartupUpdateCheck {
            scheduleStartupUpdateCheckIfNeeded()
        }
    }

    public func clearIgnoredUpdateVersion() {
        settings.ignoredUpdateVersion = nil
        persistSettingsQuietly()
        if let rel = latestReleaseResult, rel.isUpdateAvailable {
            updateStatusText = "已恢复版本提醒：发现新版本 v\(rel.latestVersion)。"
        }
    }

    public func saveUpdateRepository() {
        do {
            let normalized = try AppUpdateService.normalizeRepository(updateRepoInput)
            updateRepoInput = normalized
            settings.updateRepository = normalized
            persistSettingsQuietly()
            updateStatusText = "已保存更新仓库：\(normalized)"
        } catch {
            updateStatusText = error.localizedDescription
        }
    }

    public func resetUpdateRepository() {
        updateRepoInput = AppUpdateService.defaultRepository
        settings.updateRepository = AppUpdateService.defaultRepository
        persistSettingsQuietly()
        updateStatusText = "已恢复默认仓库：\(AppUpdateService.defaultRepository)"
    }

    private func scheduleStartupUpdateCheckIfNeeded() {
        guard !hasTriggeredStartupUpdateCheck,
              settings.autoCheckUpdates,
              startupUpdateCheckTask == nil else { return }

        startupUpdateCheckTask = Task { @MainActor [weak self] in
            defer { self?.startupUpdateCheckTask = nil }
            do {
                try await Task.sleep(nanoseconds: UpdatePromptPolicy.startupCheckDelayNanoseconds)
            } catch {
                return
            }
            guard let self,
                  !Task.isCancelled,
                  self.settings.autoCheckUpdates,
                  UIApplication.shared.applicationState == .active else { return }
            self.hasTriggeredStartupUpdateCheck = true
            await self.performAutomaticUpdateCheck()
        }
    }

    private func performAutomaticUpdateCheck() async {
        guard settings.autoCheckUpdates, !isCheckingUpdate else { return }
        isCheckingUpdate = true
        defer { isCheckingUpdate = false }

        do {
            let res = try await updateService.checkLatestRelease(
                currentVersion: Self.appVersion,
                repository: settings.updateRepository
            )
            latestReleaseResult = res
            updateStatusText = formatUpdateStatusText(for: res)
            let decision = UpdatePromptPolicy.evaluate(
                release: res,
                trigger: .startupAuto,
                autoCheckUpdates: settings.autoCheckUpdates,
                ignoredUpdateVersion: settings.ignoredUpdateVersion,
                dismissedSessionVersion: dismissedUpdateSessionVersion,
                isInRemoteSession: isInRemoteSession,
                isAppInBackgroundOrMinimized: UIApplication.shared.applicationState != .active
            )
            switch decision {
            case .showDialog:
                pendingDeferredUpdateRelease = nil
                hasPendingDeferredUpdate = false
                if !isPresentingUpdatePrompt {
                    presentUpdatePrompt(with: res)
                }
            case .deferWithBadge:
                pendingDeferredUpdateRelease = res
                hasPendingDeferredUpdate = true
            case .none, .suppressedIgnored, .suppressedSessionDismissed, .suppressedAutoCheckDisabled:
                pendingDeferredUpdateRelease = nil
                hasPendingDeferredUpdate = false
            }
        } catch {
            // Silent on transient startup network errors so launch experience stays clean.
            if latestReleaseResult == nil {
                updateStatusText = "自动检查更新未完成：\(error.localizedDescription)"
            }
        }
    }

    public func checkForUpdates(manual: Bool = true) async {
        guard !isCheckingUpdate else { return }
        isCheckingUpdate = true
        defer { isCheckingUpdate = false }
        updateStatusText = "正在检查 GitHub 最新 iOS 发行版…"

        do {
            let res = try await updateService.checkLatestRelease(
                currentVersion: Self.appVersion,
                repository: settings.updateRepository
            )
            latestReleaseResult = res
            updateStatusText = formatUpdateStatusText(for: res)
            let decision = UpdatePromptPolicy.evaluate(
                release: res,
                trigger: manual ? .manual : .startupAuto,
                autoCheckUpdates: settings.autoCheckUpdates,
                ignoredUpdateVersion: settings.ignoredUpdateVersion,
                dismissedSessionVersion: dismissedUpdateSessionVersion,
                isInRemoteSession: isInRemoteSession,
                isAppInBackgroundOrMinimized: UIApplication.shared.applicationState != .active
            )

            switch decision {
            case .showDialog:
                pendingDeferredUpdateRelease = nil
                hasPendingDeferredUpdate = false
                presentUpdatePrompt(with: res)
            case .deferWithBadge:
                pendingDeferredUpdateRelease = res
                hasPendingDeferredUpdate = true
            case .none:
                pendingDeferredUpdateRelease = nil
                hasPendingDeferredUpdate = false
                if manual {
                    showBanner("当前已是最新版本（v\(res.currentVersion)）。", tone: .ready)
                }
            case .suppressedIgnored, .suppressedSessionDismissed, .suppressedAutoCheckDisabled:
                pendingDeferredUpdateRelease = nil
                hasPendingDeferredUpdate = false
            }
        } catch {
            updateStatusText = "检查更新失败：\(error.localizedDescription)"
            if manual {
                showBanner("检查更新失败：\(error.localizedDescription)", tone: .warning)
            }
        }
    }

    private func handleRemoteSessionEnded() {
        guard pendingDeferredUpdateRelease != nil else { return }
        deferredUpdateResumeTask?.cancel()
        deferredUpdateResumeTask = Task { @MainActor [weak self] in
            defer { self?.deferredUpdateResumeTask = nil }
            do {
                try await Task.sleep(nanoseconds: 350_000_000)
            } catch {
                return
            }
            guard let self, !Task.isCancelled else { return }
            self.tryPresentPendingDeferredUpdateIfReady()
        }
    }

    public func tryPresentPendingDeferredUpdateIfReady() {
        guard let pending = pendingDeferredUpdateRelease, !isPresentingUpdatePrompt else { return }
        let decision = UpdatePromptPolicy.evaluate(
            release: pending,
            trigger: .pendingResume,
            autoCheckUpdates: settings.autoCheckUpdates,
            ignoredUpdateVersion: settings.ignoredUpdateVersion,
            dismissedSessionVersion: dismissedUpdateSessionVersion,
            isInRemoteSession: isInRemoteSession,
            isAppInBackgroundOrMinimized: UIApplication.shared.applicationState != .active
        )
        switch decision {
        case .showDialog:
            pendingDeferredUpdateRelease = nil
            hasPendingDeferredUpdate = false
            presentUpdatePrompt(with: pending)
        case .deferWithBadge:
            break
        case .none, .suppressedIgnored, .suppressedSessionDismissed, .suppressedAutoCheckDisabled:
            pendingDeferredUpdateRelease = nil
            hasPendingDeferredUpdate = false
        }
    }

    public func presentUpdatePrompt(with release: ReleaseCheckResult) {
        updatePromptRelease = release
        isPresentingUpdatePrompt = true
    }

    public func presentUpdatePromptForLatestRelease() {
        guard let rel = latestReleaseResult, rel.isUpdateAvailable else { return }
        presentUpdatePrompt(with: rel)
    }

    public func remindLaterForUpdate() {
        if let rel = updatePromptRelease ?? latestReleaseResult {
            dismissedUpdateSessionVersion = UpdatePromptPolicy.normalizeVersion(rel.latestVersion)
        }
        pendingDeferredUpdateRelease = nil
        hasPendingDeferredUpdate = false
        isPresentingUpdatePrompt = false
    }

    public func handleUpdatePromptDismissed() {
        if let rel = updatePromptRelease ?? latestReleaseResult,
           !UpdatePromptPolicy.isVersionIgnored(latestVersion: rel.latestVersion, ignoredVersion: settings.ignoredUpdateVersion) {
            dismissedUpdateSessionVersion = UpdatePromptPolicy.normalizeVersion(rel.latestVersion)
        }
        pendingDeferredUpdateRelease = nil
        hasPendingDeferredUpdate = false
        isPresentingUpdatePrompt = false
    }

    public func ignoreCurrentUpdateVersion() {
        if let rel = updatePromptRelease ?? latestReleaseResult,
           let normalized = UpdatePromptPolicy.normalizeVersion(rel.latestVersion) {
            settings.ignoredUpdateVersion = normalized
            persistSettingsQuietly()
            updateStatusText = "已忽略 v\(normalized)，后续更高版本发布时将自动恢复提醒。"
        }
        pendingDeferredUpdateRelease = nil
        hasPendingDeferredUpdate = false
        isPresentingUpdatePrompt = false
    }

    public func openUpdateReleasePage(url overrideUrl: String? = nil) {
        let urlStr = overrideUrl
            ?? updatePromptRelease?.releasePageUrl
            ?? latestReleaseResult?.releasePageUrl
            ?? (try? AppUpdateService.buildReleasesPageUrl(settings.updateRepository))
            ?? "https://github.com/\(AppUpdateService.defaultRepository)/releases/latest"
        guard let url = URL(string: urlStr) else { return }
        UIApplication.shared.open(url, options: [:], completionHandler: nil)
    }

    @discardableResult
    public func copyIpaDownloadUrl(for release: ReleaseCheckResult) -> Bool {
        let urlString = release.iosAsset?.downloadUrl ?? release.releasePageUrl
        guard !urlString.isEmpty else { return false }
        copyToPasteboard(urlString)
        if release.iosAsset != nil {
            showBanner("已复制 .ipa 下载链接，可在 AltStore / SideStore / TrollStore 中导入升级。", tone: .ready)
        } else {
            showBanner("当前版本暂未附带 .ipa 资产，已复制发布页链接。", tone: .accent)
        }
        return true
    }

    private func formatUpdateStatusText(for res: ReleaseCheckResult) -> String {
        if res.isUpdateAvailable {
            if let ipa = res.iosAsset {
                return "发现新版本 v\(res.latestVersion)（\(ipa.name)，\(ipa.formattedSize)）"
            }
            return "发现新版本 v\(res.latestVersion)，请前往发布页查看下载。"
        }
        return "当前已是最新版本（v\(res.currentVersion)）。"
    }

    // MARK: - Helpers

    public func copyToPasteboard(_ text: String) {
        UIPasteboard.general.string = text
    }

    private func persistSettingsQuietly() {
        try? settingsStore.save(settings)
    }

    private func makeGameStreamClient() -> GameStreamClient {
        if cachedIdentity == nil {
            cachedIdentity = try? GameStreamIdentity.loadOrCreate()
        }
        let identity = cachedIdentity ?? (try! GameStreamIdentity.loadOrCreate())
        return GameStreamClient(identity: identity)
    }

    private func isPrivateMeshIp(_ host: String) -> Bool {
        let parts = host.split(separator: ".").compactMap { Int($0) }
        guard parts.count == 4 else { return false }
        return parts[0] == 10 || (parts[0] == 100 && parts[1] >= 64 && parts[1] <= 127)
    }

    private static func parseOsBadge(_ osVersion: String?) -> String? {
        DeviceIdentityHelper.parseOsBadge(osVersion)
    }

    private static func resolveAliasName(
        deviceKey: String,
        fallback: String,
        aliases: [String: String]?
    ) -> String {
        if let aliases {
            if let exact = aliases[deviceKey]?.trimmingCharacters(in: .whitespacesAndNewlines), !exact.isEmpty {
                return exact
            }
            for (key, value) in aliases {
                let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
                if !trimmed.isEmpty && key.caseInsensitiveCompare(deviceKey) == .orderedSame {
                    return trimmed
                }
            }
        }
        return fallback
    }

    private static func resolveDirectP2PDeviceBadge(
        device: DirectP2PDiscoveredDevice
    ) -> (String, RDStatusBadge.Tone, Bool, String?) {
        if device.isBeingControlled {
            let byName = device.controlledByName ?? "其他设备"
            return ("被远控中", .warning, true, "正被「\(byName)」远控")
        }
        if device.isControllingOther {
            return ("正在远控", .purple, true, "正在远控其他设备")
        }
        if !device.isOnline {
            return ("离线", .neutral, false, nil)
        }
        if device.isPublicRelay {
            return ("公共中继 · 带宽受限", .warning, false, nil)
        }
        if device.connectionType == EasyTierPeerHelpers.connectionTypeP2P {
            return ("直连 P2P", .ready, false, nil)
        }
        if DirectP2PPeerDiscovery.isRelayConnection(device.connectionType) {
            return ("中继 Relay", .warning, false, nil)
        }
        return (device.sunshineReady ? "在线就绪" : "在线", device.sunshineReady ? .ready : .accent, false, nil)
    }

    private static func resolveCloudDeviceBadge(
        synced: SyncedDeviceInfo,
        peers: [EasyTierPeerInfo],
        lockStatus: DeviceRemoteControlStatus,
        isControlledByMe: Bool
    ) -> (String, RDStatusBadge.Tone, Bool, String?) {
        if lockStatus == .beingControlled && !isControlledByMe {
            let byName = synced.controlledByDeviceName ?? "其他设备"
            return ("被远控中", .warning, true, "正被「\(byName)」远控")
        }
        if lockStatus == .controlling {
            let target = synced.controllingTargetDeviceName ?? "其他设备"
            return ("正在远控", .purple, true, "正在远控「\(target)」")
        }
        if !synced.isOnline {
            return ("离线", .neutral, false, nil)
        }
        if let peer = peers.first(where: { !$0.isSelf && $0.virtualIpv4.caseInsensitiveCompare(synced.virtualIpv4) == .orderedSame }) {
            if peer.connectionType == EasyTierPeerHelpers.connectionTypeP2P {
                return ("直连 P2P", .ready, false, nil)
            }
            if peer.connectionType == EasyTierPeerHelpers.connectionTypeRelay {
                return ("中继 Relay", .warning, false, nil)
            }
        }
        return (synced.sunshineReady ? "在线就绪" : "在线", synced.sunshineReady ? .ready : .accent, false, nil)
    }

    // MARK: - Phase 2 Lite Console & Zero-.appex Open-In Quick Send

    public func openLiteConsole(for dev: UnifiedDeviceItem) async {
        guard !isOpeningLiteConsole else { return }
        let authKey = (dev.isDirectP2P ? activeDirectP2PAgentAuthKey : activeAgentAuthKey)?
            .trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        guard !authKey.isEmpty else {
            showBanner("使用轻控制台需要先启用 P2P 直连组网或登录账号同步。", tone: .warning)
            return
        }

        isOpeningLiteConsole = true
        lastRouteFailureReason = nil
        lastAgentProbeError = nil
        defer {
            isOpeningLiteConsole = false
            connectingStatusMessage = nil
        }

        guard let route = await resolveRouteForDevice(dev) else {
            showBanner(lastRouteFailureReason ?? "无法直连「\(dev.displayName)」的轻控制台服务。", tone: .danger)
            return
        }

        var peerInfo = route.peerInfo
        if peerInfo == nil {
            let infoRes = await peerClient.getInfo(
                targetHost: route.targetHost,
                agentPort: route.agentPort,
                agentAuthKey: authKey,
                timeoutOverride: 5.0
            )
            if infoRes.ok {
                peerInfo = infoRes.info
            } else {
                let routeDesc = route.usingEasyTierTunnel
                    ? "\(route.linkHint) (\(route.targetHost):\(route.agentPort) → \(route.targetVirtualIp ?? dev.primaryHost):\(route.agentPort))"
                    : "\(route.targetHost):\(route.agentPort)"
                let detail = infoRes.error ?? lastAgentProbeError ?? "无法连接「\(dev.displayName)」的守护端口。"
                showBanner("\(detail) [\(routeDesc)]", tone: .warning)
                return
            }
        }

        if peerInfo?.supportsLiteConsole == false {
            showBanner("目标设备版本较旧，尚未支持 v2.4 轻控制台。", tone: .warning)
            return
        }

        activeLiteConsoleTarget = IOSLiteConsoleTarget(
            deviceName: dev.displayName,
            deviceKey: dev.deviceKey,
            targetHost: route.targetHost,
            linkHint: route.linkHint,
            agentPort: route.agentPort,
            agentAuthKey: authKey,
            controllerDeviceKey: localDeviceKey,
            controllerDeviceName: localDisplayName,
            peerInfo: peerInfo,
            initialMetrics: dev.syncedDevice?.hardwareMetrics
        )
    }

    public func handleIncomingOpenURL(_ url: URL) {
        if url.scheme?.lowercased() == "remotedesk" {
            let raw = url.absoluteString
            if raw.lowercased().hasPrefix(DirectP2PInviteUri.uriPrefix) {
                if let err = importDirectP2PInviteUri(raw) {
                    showBanner("导入组网口令失败：\(err)", tone: .danger)
                }
                return
            }
        }
        guard url.isFileURL else { return }
        let accessed = url.startAccessingSecurityScopedResource()
        defer {
            if accessed {
                url.stopAccessingSecurityScopedResource()
            }
        }

        let fm = FileManager.default
        let stagingDir = fm.temporaryDirectory
            .appendingPathComponent("RemoteDesk-QuickSend", isDirectory: true)
            .appendingPathComponent(UUID().uuidString, isDirectory: true)

        do {
            try fm.createDirectory(at: stagingDir, withIntermediateDirectories: true)
            let rawName = url.lastPathComponent.isEmpty ? "shared-file.bin" : url.lastPathComponent
            let cleanName = (try? FileTransferPathHelper.sanitizeFileName(rawName)) ?? "shared-file.bin"
            let stagedURL = stagingDir.appendingPathComponent(cleanName)
            try fm.copyItem(at: url, to: stagedURL)
            let attrs = try fm.attributesOfItem(atPath: stagedURL.path)
            let size = (attrs[.size] as? NSNumber)?.int64Value ?? 0

            clearPendingQuickSend()
            pendingQuickSendFile = IOSPendingQuickSendFile(
                localFileURL: stagedURL,
                fileName: cleanName,
                sizeBytes: size,
                isTemporaryCopy: true
            )
        } catch {
            showBanner("读取传入文件失败：\(error.localizedDescription)", tone: .danger)
        }
    }

    public func clearPendingQuickSend() {
        if let existing = pendingQuickSendFile, existing.isTemporaryCopy {
            try? FileManager.default.removeItem(at: existing.localFileURL.deletingLastPathComponent())
        }
        pendingQuickSendFile = nil
    }

    public func quickSendFile(
        _ pending: IOSPendingQuickSendFile,
        to dev: UnifiedDeviceItem,
        securityPin: String?,
        progress: @escaping @Sendable (LiteConsoleTransferProgress) -> Void
    ) async -> (ok: Bool, needsPin: Bool, message: String) {
        let resolvedAuthKey = (dev.isDirectP2P ? activeDirectP2PAgentAuthKey : activeAgentAuthKey)?
            .trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        guard !resolvedAuthKey.isEmpty else {
            return (false, false, "请先启用 P2P 直连组网或登录账号同步。")
        }
        let authKey = resolvedAuthKey

        guard let route = await resolveRouteForDevice(dev) else {
            return (false, false, lastRouteFailureReason ?? "无法连接到目标电脑「\(dev.displayName)」。")
        }

        var peerInfo = route.peerInfo
        if peerInfo == nil {
            let infoRes = await peerClient.getInfo(
                targetHost: route.targetHost,
                agentPort: route.agentPort,
                agentAuthKey: authKey,
                timeoutOverride: 5.0
            )
            peerInfo = infoRes.info
        }

        // Legacy v2.3 host fallback: single-request upload
        if peerInfo?.supportsLiteConsole == nil || peerInfo?.supportsLiteConsole == false {
            let legacyRes = await peerClient.uploadFile(
                targetHost: route.targetHost,
                agentPort: route.agentPort,
                agentAuthKey: authKey,
                localFileURL: pending.localFileURL
            ) { pct in
                let bytes = Int64(Double(pending.sizeBytes) * (pct / 100.0))
                progress(LiteConsoleTransferProgress(bytesTransferred: bytes, totalBytes: pending.sizeBytes))
            }
            if legacyRes.ok {
                return (true, false, "已发送至「\(dev.displayName)」：\(legacyRes.savedPath ?? pending.fileName)")
            }
            return (false, false, legacyRes.message ?? "发送文件失败。")
        }

        let pinRequired = peerInfo?.consolePinRequired ?? peerInfo?.securityPinRequired ?? false
        var consoleToken: String? = nil

        if pinRequired {
            guard let pin = securityPin, !pin.isEmpty else {
                return (false, true, "目标电脑启用了独立安全密码，请输入密码后继续快传。")
            }
            let authRes = await peerClient.authenticateConsole(
                targetHost: route.targetHost,
                agentPort: route.agentPort,
                agentAuthKey: authKey,
                securityPin: pin,
                controllerDeviceKey: localDeviceKey,
                controllerDeviceName: localDisplayName
            )
            guard authRes.ok else {
                return (false, true, authRes.message ?? "独立安全密码验证失败。")
            }
            consoleToken = authRes.token
        }

        let creds = AgentConsoleCredentials(
            consoleToken: consoleToken,
            controllerDeviceKey: localDeviceKey
        )
        let commitRes = await peerClient.uploadFileChunked(
            targetHost: route.targetHost,
            agentPort: route.agentPort,
            agentAuthKey: authKey,
            localFileURL: pending.localFileURL,
            destinationDir: nil,
            fileNameOverride: pending.fileName,
            credentials: creds,
            progress: progress
        )
        if commitRes.ok {
            return (true, false, "已快传至「\(dev.displayName)」：\(commitRes.savedPath ?? pending.fileName)")
        }
        let errCode = commitRes.errorCode ?? commitRes.error
        if errCode == LiteConsoleErrorCodes.consolePinRequired || errCode == LiteConsoleErrorCodes.consoleTokenInvalid {
            return (false, true, commitRes.message ?? "需要独立安全密码。")
        }
        return (false, false, commitRes.message ?? "分片快传失败。")
    }
}
