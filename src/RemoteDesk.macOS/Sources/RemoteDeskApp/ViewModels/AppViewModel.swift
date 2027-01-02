import Foundation
import SwiftUI
import AppKit
import CoreGraphics
import CoreImage
import ApplicationServices
import Darwin
import Metal
import CoreMedia
import UniformTypeIdentifiers
import VideoToolbox
import RemoteDeskCore

public enum SidebarTab: String, CaseIterable, Identifiable {
    case remote
    case network
    case host
    case engines

    public var id: String { rawValue }

    public var title: String {
        switch self {
        case .remote: return "远程控制"
        case .network: return "网络节点"
        case .host: return "本机被控"
        case .engines: return "引擎与设置"
        }
    }

    public var symbolName: String {
        switch self {
        case .remote: return "desktopcomputer"
        case .network: return "network"
        case .host: return "antenna.radiowaves.left.and.right"
        case .engines: return "gearshape.2"
        }
    }
}

public enum HostScrollSection: String, Equatable, Sendable {
    case securityPin
    case liteConsole
}

public struct UnifiedDeviceItem: Identifiable, Equatable {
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
    public let latencyMs: Double?
    public let protocolName: String?
    public let linkBadgeText: String
    public let linkBadgeTone: RDStatusBadge.Tone
    public let isBusy: Bool
    public let busyDetail: String?
    public let streamOptions: StreamOptions
    public let streamAppName: String
    public let securityPinRequired: Bool
    public let deviceKey: String?

    public var id: String { uniqueKey }
    public var isMeshManaged: Bool { isCloudSynced || isDirectP2P }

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

public struct EasyTierPeerRow: Identifiable, Equatable {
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

public struct EngineCardProgressState: Equatable {
    public var isInstalling: Bool = false
    public var stage: String = ""
    public var percentage: Double? = nil
}

@MainActor
public final class AppViewModel: ObservableObject {
    public static let appVersion = AgentIpcConstants.agentVersion
    private static let themeModeDefaultsKey = "com.remotedesk.macos.themeMode"

    // MARK: - Core Services
    private let settingsStore = SettingsStore()
    private let syncApi = SyncApiClient()
    private let agentIpc = AgentIpcClient()
    private let peerClient = AgentPeerClient()
    private let autoPairOrchestrator: AutoPairOrchestrator
    private let engineManager = EngineManager()
    private let updateService = AppUpdateService()
    private let hardwareMetricsSampler = MacHardwareMetricsSampler()
    private var cachedIdentity: GameStreamIdentity?

    // MARK: - Navigation & Chrome
    @Published public var selectedTab: SidebarTab = .remote
    @Published public var themeMode: AppThemeMode = .light {
        didSet {
            UserDefaults.standard.set(themeMode.rawValue, forKey: Self.themeModeDefaultsKey)
            settings.useDarkTheme = (themeMode == .dark)
            ThemeAppearanceApplier.apply(themeMode)
            persistSettingsQuietly()
        }
    }
    @Published public var bannerMessage: String?
    @Published public var bannerTone: RDStatusBadge.Tone = .accent

    // MARK: - Settings & Capabilities
    @Published public var settings: AppSettings = AppSettings()
    @Published public var streamCoreAvailable: Bool = false
    @Published public var supportedCodecMask: UInt32 = StreamViewportMapper.codecMaskH264
    @Published public var codecCapabilityHint: String = "本机解码支持：检测中…"

    // MARK: - Devices & Remote Control
    @Published public var syncedDevices: [SyncedDeviceInfo] = []
    @Published public var unifiedDevices: [UnifiedDeviceItem] = []
    @Published public var selectedDeviceKey: String?
    @Published public var deviceSearchText: String = ""
    @Published public var activeStreamOptions: StreamOptions = StreamOptions.fromPreset(.high2K)

    @Published public var isPresentingDeviceSheet: Bool = false
    @Published public var editingManualDevice: DeviceProfile?
    @Published public var pendingDeleteDevice: UnifiedDeviceItem?
    @Published public var isDeletingDevice: Bool = false

    @Published public var isRenamingSelectedDevice: Bool = false
    @Published public var renameDeviceInput: String = ""
    @Published public var renameDeviceFeedback: String?

    @Published public var securityPinPromptDeviceKey: String?
    @Published public var securityPinPromptHint: String = "目标设备已启用独立安全密码，请输入安全密码后继续连接："
    @Published public var connectSecurityPinInput: String = ""

    @Published public var manualPairPin: String?
    @Published public var manualPairDeviceName: String?
    @Published public var isConnectingOrPairing: Bool = false

    // MARK: - Network & Account Sync & Direct P2P
    @Published public var networkMode: NetworkMode = .cloudSync
    @Published public var directP2PDevices: [DirectP2PDiscoveredDevice] = []
    @Published public var isDiscoveringDirectP2P: Bool = false
    @Published public var directP2PLabelInput: String = ""
    @Published public var directP2PNetworkNameInput: String = ""
    @Published public var directP2PNetworkSecretInput: String = ""
    @Published public var directP2PInviteUriRevealed: Bool = false
    @Published public var directP2PImportUriInput: String = ""
    @Published public var directP2PCustomPeerInput: String = ""
    @Published public var directP2PUseBuiltinPublicPeers: Bool = true
    @Published public var directP2PAutoStart: Bool = true
    @Published public var directP2PFeedback: String?
    @Published public var directP2PFeedbackIsError: Bool = false
    @Published public var isRefreshingPublicRelays: Bool = false
    @Published public var publicRelayFeedback: String?
    @Published public var isPresentingDirectP2PQRSheet: Bool = false
    @Published public var isConfirmingDirectP2PReset: Bool = false
    @Published public var hostHighlightSection: HostScrollSection?
    @Published public var pendingAutoConnectTarget: DirectP2PInviteTargetHost?
    @Published public var pendingAutoConnectStatusText: String?
    @Published public var highlightedTargetDeviceKey: String?

    @Published public var isRegisterMode: Bool = false
    @Published public var syncServerUrlInput: String = ""
    @Published public var syncUsernameInput: String = ""
    @Published public var syncPasswordInput: String = ""
    @Published public var syncInviteCodeInput: String = ""
    @Published public var isAuthBusy: Bool = false
    @Published public var syncAccountFeedback: String?
    @Published public var syncAccountFeedbackIsError: Bool = false
    @Published public var showResetTlsTrustButton: Bool = false

    @Published public var easyTierStatus: EasyTierStatus = EasyTierStatus(installed: false, running: false)
    @Published public var easyTierPeerRows: [EasyTierPeerRow] = []
    @Published public var manualEasyTierPeerUrl: String = ""
    @Published public var manualEasyTierNetworkName: String = ""
    @Published public var manualEasyTierSecret: String = ""
    @Published public var manualEasyTierVirtualIpv4: String = ""
    @Published public var manualEasyTierAutoAssign: Bool = true
    @Published public var manualEasyTierAutoStart: Bool = true
    @Published public var easyTierRouteMode: EasyTierRouteMode = .autoDirect
    @Published public var easyTierFeedback: String?
    private var easyTierRouteRefreshTask: Task<Void, Never>?

    // MARK: - Host Control
    @Published public var permissions: MacPermissionStatus = MacPermissionStatus(screenRecordingGranted: false, accessibilityGranted: false, localNetworkLikelyAllowed: true)
    @Published public var daemonStatus: AgentRuntimeStatus?
    @Published public var localNetworkInfo: LocalNetworkInfo = LocalNetworkInfo(hostName: ProcessInfo.processInfo.hostName, ipv4Addresses: [], ipv6Addresses: [])
    @Published public var gpuEncoders: [GpuEncoderInfo] = []
    @Published public var sunshineRunning: Bool = false
    @Published public var sunshineExecutablePath: String?
    @Published public var hostModeEnabled: Bool = false
    @Published public var securityPinRequired: Bool = false
    @Published public var liteConsoleFilesEnabled: Bool = LiteConsolePolicy.defaultFilesEnabled
    @Published public var liteConsoleProcessesEnabled: Bool = LiteConsolePolicy.defaultProcessesEnabled
    @Published public var liteConsoleTerminalEnabled: Bool = LiteConsolePolicy.defaultTerminalEnabled
    @Published public var liveThumbnailEnabled: Bool = LiteConsolePolicy.defaultLiveThumbnailEnabled
    @Published public var activeLiteConsoleTarget: MacLiteConsoleTarget?
    @Published public var isOpeningLiteConsole: Bool = false
    @Published public var hostSecurityPinInput: String = ""
    @Published public var hostQuickPinInput: String = ""
    @Published public var isRenamingLocalHost: Bool = false
    @Published public var localHostRenameInput: String = ""
    @Published public var isDaemonActionBusy: Bool = false
    @Published public var isHostModeBusy: Bool = false
    @Published public var isSunshineActionBusy: Bool = false
    @Published public var isSyncingDevices: Bool = false
    @Published public var privacyBackgroundInfo: AgentPrivacyBackgroundInfoDto = AgentPrivacyBackgroundInfoDto(
        supported: true,
        hasBackground: false,
        fitMode: PrivacyBackgroundFitMode.cover.rawValue
    )
    @Published public var privacyBackgroundPreviewImage: NSImage?
    @Published public var privacyBackgroundFitMode: String = PrivacyBackgroundFitMode.cover.rawValue
    @Published public var isPrivacyBackgroundBusy: Bool = false
    @Published public var privacyThemeConfig: PrivacyThemeConfigDto = PrivacyThemeConfigDto(supported: true)
    @Published public var privacySecuritySettings: PrivacySecuritySettingsDto = PrivacySecuritySettingsDto(supported: true)
    @Published public var privacyThemeModeDraft: PrivacyBackdropMode = .solidBlack
    @Published public var privacyThemeIdDraft: String = PrivacyThemeIds.clockBadge
    @Published public var privacyThemeSubModeDraft: String = PrivacyThemeIds.clockSubMode24H
    @Published public var privacyThemeTitleDraft: String = ""
    @Published public var privacyThemeSubtitleDraft: String = ""
    @Published public var privacyThemeCountdownMinutesDraft: Int = PrivacyBackgroundConstants.defaultCountdownMinutes
    @Published public var isPrivacyThemeBusy: Bool = false
    @Published public var isPrivacySecurityBusy: Bool = false

    // MARK: - Engines & Settings & Updates
    @Published public var sunshineEngineStatus: EngineStatus
    @Published public var easyTierEngineStatus: EngineStatus
    @Published public var engineProgress: [EngineKind: EngineCardProgressState] = [:]

    @Published public var mirrorPrefixInput: String = ""
    @Published public var mirrorFeedback: String?
    @Published public var updateRepoInput: String = AppUpdateService.defaultRepository
    @Published public var updateStatusText: String = "点击「检查更新」检测 GitHub 最新 macOS (.dmg/.zip) 发行版。"
    @Published public var latestReleaseResult: ReleaseCheckResult?
    @Published public var isCheckingUpdate: Bool = false
    @Published public var isDownloadingUpdate: Bool = false
    @Published public var updateDownloadProgress: UpdateDownloadProgress?
    @Published public var downloadedInstallerURL: URL?
    @Published public var downloadedInstallerVersion: String?
    @Published public var downloadedInstallerVerifiedSha256: Bool = false
    @Published public var isPresentingUpdatePrompt: Bool = false
    @Published public var updatePromptRelease: ReleaseCheckResult?
    @Published public var hasPendingDeferredUpdate: Bool = false
    @Published public var updateDownloadError: String?
    @Published public var updateInstallGuideMessage: String?

    // MARK: - Active Remote Session Windows
    private var activeSessionControllers: [String: RemoteSessionWindowController] = [:]
    private var controllingIpcInFlight: Bool = false
    private var pendingControllingDesiredState: (isControlling: Bool, sessionId: String?)?
    private var heartbeatTimer: Timer?
    private var directP2PDiscoveryTimer: Timer?
    private var updateCheckTimer: Timer?
    private var startupUpdateCheckTask: Task<Void, Never>?
    private var updateDownloadTask: Task<Void, Never>?
    private var dismissedUpdateSessionVersion: String?
    private var pendingDeferredUpdateRelease: ReleaseCheckResult?
    private var refreshTask: Task<Void, Never>?
    private var syncMutationVersion: UInt64 = 0
    private var pendingAutoConnectGeneration: UInt64 = 0
    private var pendingAutoConnectTask: Task<Void, Never>?
    private var pendingAutoConnectTriggered: Bool = false

    public init() {
        self.autoPairOrchestrator = AutoPairOrchestrator(peerClient: peerClient)
        self.sunshineEngineStatus = engineManager.inspect(.sunshine)
        self.easyTierEngineStatus = engineManager.inspect(.easyTier)
        loadInitialState()
    }

    deinit {
        heartbeatTimer?.invalidate()
        directP2PDiscoveryTimer?.invalidate()
        updateCheckTimer?.invalidate()
        startupUpdateCheckTask?.cancel()
        updateDownloadTask?.cancel()
        refreshTask?.cancel()
        pendingAutoConnectTask?.cancel()
    }

    // MARK: - Computed Summaries

    /// True when settings contain a saved account whose token can no longer be decrypted
    /// (for example a legacy `keychain-u:` blob from before Keychain prompts were removed).
    public var hasUnreadableLegacySession: Bool {
        guard let acct = settings.account,
              !acct.serverUrl.isEmpty,
              !acct.username.isEmpty,
              !acct.protectedSessionToken.isEmpty else {
            return false
        }
        guard let token = SecretProtector.tryUnprotect(acct.protectedSessionToken), !token.isEmpty else {
            return true
        }
        return false
    }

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

    public var isDirectP2PMode: Bool {
        networkMode == .directP2P
    }

    public var activeDirectP2PPlainSecret: String? {
        settings.directP2P?.tryUnprotectNetworkSecret()
    }

    public var isDirectP2PConfigured: Bool {
        guard let d2p = settings.directP2P, d2p.hasCredentials else { return false }
        return activeDirectP2PPlainSecret != nil
    }

    public var activeDirectP2PAuthKey: String? {
        guard let d2p = settings.directP2P,
              d2p.hasCredentials,
              let plainSecret = d2p.tryUnprotectNetworkSecret() else {
            return nil
        }
        return try? DirectP2PKeyDeriver.deriveAgentAuthKey(
            networkName: d2p.networkName,
            networkSecret: plainSecret
        )
    }

    public var localDirectP2PTargetHost: DirectP2PInviteTargetHost? {
        let existingKey = settings.localDeviceKey?.trimmingCharacters(in: .whitespacesAndNewlines)
        let resolvedKey = (existingKey?.isEmpty == false) ? existingKey : localDeviceKey
        return DirectP2PInviteTargetHost(
            deviceKey: resolvedKey,
            hostName: localDisplayName,
            virtualIpv4: effectiveLocalVirtualIpv4,
            lanIpv4: localNetworkInfo.ipv4Addresses.first
        ).normalizedOrNil
    }

    public var directP2PInviteUriPlain: String? {
        guard let d2p = settings.directP2P,
              d2p.hasCredentials,
              let plainSecret = d2p.tryUnprotectNetworkSecret() else {
            return nil
        }
        return try? DirectP2PInviteUri.format(
            config: d2p,
            plaintextNetworkSecret: plainSecret,
            includeCustomPeers: true,
            targetHost: localDirectP2PTargetHost
        )
    }

    public var directP2PInviteUriMasked: String {
        DirectP2PInviteUri.maskForDisplay(directP2PInviteUriPlain)
    }

    public var activePublicRelayEntries: [PublicRelayPeerEntry] {
        PublicRelayCatalog.getActivePublicPeers(cache: settings.publicRelayCache)
    }

    public var directP2PCustomPeers: [String] {
        settings.directP2P?.peerUrls ?? []
    }

    public var directP2PEffectivePeerUrls: [String] {
        guard let d2p = settings.directP2P else {
            return PublicRelayCatalog.mergeEffectivePeerUrls(
                useBuiltinPublicPeers: directP2PUseBuiltinPublicPeers,
                customPeerUrls: nil,
                cachedRemotePublicPeerUrls: settings.publicRelayCache?.peers.filter(\.enabledByDefault).map(\.url)
            )
        }
        return PublicRelayCatalog.mergeEffectivePeerUrls(config: d2p, cache: settings.publicRelayCache)
    }

    public var directP2PUsesPublicRelays: Bool {
        PublicRelayCatalog.usesPublicRelayPeers(config: settings.directP2P, cache: settings.publicRelayCache)
    }

    public var onlineDirectP2PDeviceCount: Int {
        directP2PDevices.filter(\.isOnline).count
    }

    public var publicRelayDirectP2PDeviceCount: Int {
        directP2PDevices.filter { $0.isOnline && $0.isPublicRelay }.count
    }

    public func effectiveEasyTierConfigForCurrentMode() -> EasyTierConfig? {
        if isDirectP2PMode {
            guard let d2p = settings.directP2P,
                  d2p.hasCredentials,
                  let plainSecret = d2p.tryUnprotectNetworkSecret() else {
                return nil
            }
            let cachedPublicUrls = settings.publicRelayCache?.peers
                .filter(\.enabledByDefault)
                .map(\.url)
            return try? d2p.toEasyTierConfig(
                plaintextNetworkSecret: plainSecret,
                cachedRemotePublicPeerUrls: cachedPublicUrls
            )
        }
        return settings.easyTier
    }

    public func activeAgentAuthKey(for device: UnifiedDeviceItem) -> String? {
        if device.isDirectP2P || isDirectP2PMode {
            return activeDirectP2PAuthKey
        }
        if let key = settings.account?.meshConfig?.agentAuthKey, !key.isEmpty {
            return key
        }
        return nil
    }

    public var localDisplayName: String {
        DeviceIdentityHelper.getEffectiveLocalDeviceName(
            configuredLocalName: settings.localDeviceName,
            osHostName: localNetworkInfo.hostName
        )
    }

    public var localPrimaryIpDisplay: String {
        if let v4 = effectiveLocalVirtualIpv4, !v4.isEmpty {
            return "虚拟 IP \(v4)"
        }
        if let lan = localNetworkInfo.ipv4Addresses.first, !lan.isEmpty {
            return "局域网 \(lan)"
        }
        return "等待网络…"
    }

    public var effectiveLocalVirtualIpv4: String? {
        if let daemonIp = daemonStatus?.easyTierVirtualIpv4, !daemonIp.isEmpty {
            return daemonIp
        }
        if let localIp = easyTierStatus.virtualIpv4, !localIp.isEmpty {
            return localIp
        }
        if !isDirectP2PMode, let assigned = settings.account?.assignedVirtualIpv4, !assigned.isEmpty {
            return assigned
        }
        return nil
    }

    public var isSunshineReady: Bool {
        sunshineEngineStatus.state == .managedInstalled || sunshineEngineStatus.state == .systemInstalled
    }

    public var isEasyTierReady: Bool {
        easyTierEngineStatus.state == .managedInstalled || easyTierEngineStatus.state == .systemInstalled
    }

    public var readyEngineCount: Int {
        (streamCoreAvailable ? 1 : 0) + (isSunshineReady ? 1 : 0) + (isEasyTierReady ? 1 : 0)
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

    public var localDeviceKey: String {
        let resolved = StableDeviceKeyStore.resolveOrCreateKey(
            settingsKey: settings.localDeviceKey,
            useKeychain: false
        )
        if settings.localDeviceKey != resolved {
            settings.localDeviceKey = resolved
            persistSettingsQuietly()
        }
        return resolved
    }

    public var activeSessionCount: Int {
        activeSessionControllers.count
    }

    /// True when a newer release is known and has not been explicitly ignored by the user.
    public var hasAvailableUpdateBadge: Bool {
        UpdatePromptPolicy.shouldShowUpdateBadge(
            release: latestReleaseResult,
            ignoredUpdateVersion: settings.ignoredUpdateVersion
        )
    }

    /// True when the already-downloaded installer matches the currently presented update release.
    public var hasDownloadedInstallerForPrompt: Bool {
        guard let url = downloadedInstallerURL,
              FileManager.default.fileExists(atPath: url.path),
              let promptRel = updatePromptRelease ?? latestReleaseResult,
              let downloadedVer = UpdatePromptPolicy.normalizeVersion(downloadedInstallerVersion),
              let targetVer = UpdatePromptPolicy.normalizeVersion(promptRel.latestVersion) else {
            return false
        }
        return downloadedVer.caseInsensitiveCompare(targetVer) == .orderedSame
    }

    private var isMainWindowMinimizedOrBackground: Bool {
        if !NSApp.isActive {
            return true
        }
        let sessionWindows = Set(activeSessionControllers.values.compactMap { $0.window })
        let mainWindows = NSApp.windows.filter { win in
            !(win is NSPanel) && !sessionWindows.contains(win)
        }
        if mainWindows.isEmpty {
            return true
        }
        return !mainWindows.contains { $0.isVisible && !$0.isMiniaturized }
    }

    // MARK: - Startup & Lifecycle

    private func loadInitialState() {
        do {
            settings = try settingsStore.load()
        } catch {
            settings = AppSettings()
            showBanner("读取本地配置失败，已使用默认配置：\(error.localizedDescription)", tone: .warning)
        }

        if settings.localDeviceKey == nil || settings.localDeviceKey?.isEmpty == true {
            settings.localDeviceKey = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(16))
            persistSettingsQuietly()
        }

        if let savedRaw = UserDefaults.standard.string(forKey: Self.themeModeDefaultsKey),
           let savedMode = AppThemeMode(rawValue: savedRaw) {
            themeMode = savedMode
        } else {
            themeMode = settings.useDarkTheme ? .dark : .light
        }
        ThemeAppearanceApplier.apply(themeMode)

        hostModeEnabled = settings.hostModeEnabled
        securityPinRequired = settings.securityPinRequired
        liteConsoleFilesEnabled = settings.liteConsoleFilesEnabled
        liteConsoleProcessesEnabled = settings.liteConsoleProcessesEnabled
        liteConsoleTerminalEnabled = settings.liteConsoleTerminalEnabled
        liveThumbnailEnabled = settings.liveThumbnailEnabled
        activeStreamOptions = StreamOptions.normalize(settings.defaultStream)
        mirrorPrefixInput = settings.downloadMirrorPrefix ?? ""
        updateRepoInput = (settings.updateRepository?.isEmpty == false)
            ? settings.updateRepository!
            : AppUpdateService.defaultRepository

        if let acct = settings.account {
            syncServerUrlInput = acct.serverUrl
            syncUsernameInput = acct.username
            showResetTlsTrustButton = (acct.serverCertThumbprint?.isEmpty == false)
            if hasUnreadableLegacySession {
                syncAccountFeedback = "登录凭据已升级为本地无钥匙串加密存储，请重新输入密码登录以同步在线设备。"
                syncAccountFeedbackIsError = true
                showBanner("本地登录凭据已升级，请前往「网络节点」重新输入密码登录以同步在线设备。", tone: .warning)
            }
        }
        let resolvedMode = NetworkMode.resolveEffective(settings: settings)
        networkMode = (resolvedMode == .directP2P) ? .directP2P : .cloudSync
        syncDirectP2PFieldsFromSettings()
        syncManualEasyTierFieldsFromSettings()
        if isDirectP2PMode {
            // Seed offline cached P2P devices immediately for cold UI display before first probe.
            let seeded = DirectP2PPeerDiscovery.mergeDiscoveryResults(
                onlineProbes: [],
                existingCachedDevices: settings.directP2PCachedDevices,
                deviceAliases: settings.deviceAliases,
                localDeviceKey: settings.localDeviceKey,
                usingPublicRelay: directP2PUsesPublicRelays
            )
            directP2PDevices = seeded.devices
        }

        refreshLocalSystemInfo()
        refreshStreamCoreCapabilities()
        rescanAllEngines()
        rebuildUnifiedDevices()
        startBackgroundLoop()
        startUpdateCheckSchedule()
        Task { @MainActor [weak self] in
            guard let self else { return }
            if self.activeSessionControllers.isEmpty {
                await self.updateLocalControllingStateSerialized(isControlling: false, sessionId: nil)
            }
            await self.refreshPrivacyBackground()
        }
    }

    public func prepareForApplicationTermination() {
        heartbeatTimer?.invalidate()
        directP2PDiscoveryTimer?.invalidate()
        updateCheckTimer?.invalidate()
        startupUpdateCheckTask?.cancel()
        updateDownloadTask?.cancel()
        refreshTask?.cancel()

        let controllers = Array(activeSessionControllers.values)
        activeSessionControllers.removeAll()
        for controller in controllers {
            controller.window?.close()
        }
        let tasks = controllers.compactMap(\.teardownTask)
        let ipc = agentIpc
        let semaphore = DispatchSemaphore(value: 0)
        Task.detached {
            for t in tasks {
                await t.value
            }
            _ = await ipc.trySetControllingState(isControlling: false)
            semaphore.signal()
        }
        _ = semaphore.wait(timeout: .now() + 1.8)
    }

    private func updateLocalControllingStateSerialized(isControlling: Bool, sessionId: String?) async {
        pendingControllingDesiredState = (isControlling, sessionId)
        guard !controllingIpcInFlight else { return }
        controllingIpcInFlight = true
        defer { controllingIpcInFlight = false }

        while let next = pendingControllingDesiredState {
            pendingControllingDesiredState = nil
            let effectiveControlling = next.isControlling && !activeSessionControllers.isEmpty
            _ = await agentIpc.trySetControllingState(
                isControlling: effectiveControlling,
                ownerPid: effectiveControlling ? Int32(getpid()) : nil,
                leaseTtlSeconds: effectiveControlling ? PeerSessionLeaseTracker.defaultLeaseTtlSeconds : nil,
                sessionId: effectiveControlling ? (next.sessionId ?? activeSessionControllers.values.first?.sessionId) : nil
            )
        }
    }

    public func startBackgroundLoop() {
        heartbeatTimer?.invalidate()
        directP2PDiscoveryTimer?.invalidate()
        Task { [weak self] in
            await self?.refreshAllRuntimeState(includeCloudSync: true)
        }
        heartbeatTimer = Timer.scheduledTimer(withTimeInterval: 25.0, repeats: true) { [weak self] _ in
            Task { @MainActor [weak self] in
                await self?.refreshAllRuntimeState(includeCloudSync: true)
            }
        }
        directP2PDiscoveryTimer = Timer.scheduledTimer(withTimeInterval: 12.0, repeats: true) { [weak self] _ in
            Task { @MainActor [weak self] in
                guard let self, self.isDirectP2PMode, self.isDirectP2PConfigured else { return }
                await self.refreshEasyTierStatus()
                await self.refreshDirectP2PDiscovery(silent: true)
            }
        }
    }

    public func refreshAllRuntimeState(includeCloudSync: Bool) async {
        refreshLocalSystemInfo()
        refreshStreamCoreCapabilities()
        rescanAllEngines()
        await refreshDaemonAndHostStatus()
        await refreshEasyTierStatus()
        if isDirectP2PMode {
            await refreshDirectP2PDiscovery(silent: true)
        } else if includeCloudSync && isLoggedIn {
            await performCloudCheckin(silent: true)
        }
        rebuildUnifiedDevices()
    }

    public func refreshLocalSystemInfo() {
        localNetworkInfo = HostNetworkInfoProvider.getLocalNetworkInfo()
        permissions = MacPermissionStatus(
            screenRecordingGranted: CGPreflightScreenCaptureAccess(),
            accessibilityGranted: AXIsProcessTrusted(),
            localNetworkLikelyAllowed: true
        )
        gpuEncoders = Self.detectMacGpuEncoders()
    }

    public func refreshStreamCoreCapabilities() {
        let available = StreamCoreBridge.shared.isAvailable()
        streamCoreAvailable = available
        let mask = StreamCoreBridge.shared.querySupportedCodecs()
        supportedCodecMask = mask
        let summary = StreamViewportMapper.formatCapabilitySummary(mask)
        codecCapabilityHint = available
            ? "\(summary) · VideoToolbox"
            : "\(summary)（未加载 StreamCore dylib，回退基础解码配置）"
    }

    public func rescanAllEngines() {
        let detectedSunshine = SunshineManager.findSunshineExecutable(
            selectedPath: settings.sunshinePath,
            managedPath: engineManager.findManagedExecutable(.sunshine)
        )
        let detectedEasyTier = EasyTierManager.findCoreExecutable(
            selectedPath: settings.easyTierPath,
            managedPath: engineManager.findManagedExecutable(.easyTier)
        )
        sunshineEngineStatus = engineManager.inspect(.sunshine, fallbackSystemPath: detectedSunshine)
        easyTierEngineStatus = engineManager.inspect(.easyTier, fallbackSystemPath: detectedEasyTier)
        sunshineExecutablePath = sunshineEngineStatus.executablePath ?? detectedSunshine
    }

    public func refreshDaemonAndHostStatus() async {
        let status = await agentIpc.tryGetStatus()
        daemonStatus = status
        if let status {
            sunshineRunning = status.sunshineRunning
            hostModeEnabled = status.hostModeEnabled
            securityPinRequired = status.securityPinRequired
        } else {
            sunshineRunning = await Task.detached { SunshineManager.isSunshineRunning() }.value
        }
    }

    public func refreshEasyTierStatus() async {
        let cfg = effectiveEasyTierConfigForCurrentMode() ?? settings.easyTier ?? EasyTierConfig()
        if let daemon = daemonStatus, daemon.serviceRunning {
            let detail = daemon.easyTierDetail ?? (daemon.easyTierRunning
                ? "由后台守护服务托管运行（\(daemon.easyTierPeers.count) 个节点）"
                : "EasyTier 组网未启动")
            easyTierStatus = EasyTierStatus(
                installed: isEasyTierReady,
                running: daemon.easyTierRunning,
                coreExecutablePath: easyTierEngineStatus.executablePath,
                virtualIpv4: daemon.easyTierVirtualIpv4,
                networkName: cfg.networkName.isEmpty ? nil : cfg.networkName,
                peerUrl: cfg.getEffectivePeerUrls().first,
                peers: daemon.easyTierPeers,
                detailMessage: detail,
                needsElevationWarning: false,
                managedByService: true
            )
        } else {
            let corePath = easyTierEngineStatus.executablePath
            let queried = await EasyTierManager.queryStatus(coreExecutable: corePath, config: cfg)
            easyTierStatus = queried
        }
        rebuildEasyTierPeerRows()
        rebuildUnifiedDevices()
    }

    // MARK: - Banner Helpers

    public func showBanner(_ message: String, tone: RDStatusBadge.Tone = .accent) {
        bannerMessage = message
        bannerTone = tone
    }

    public func dismissBanner() {
        bannerMessage = nil
    }

    public func toggleLightDarkTheme() {
        themeMode = (themeMode == .dark) ? .light : .dark
    }

    // MARK: - Unified Devices & Selection

    public func rebuildUnifiedDevices() {
        let myKey = localDeviceKey
        let aliases = settings.deviceAliases
        let peers = easyTierStatus.peers
        var list: [UnifiedDeviceItem] = []
        var meshVirtualIps = Set<String>()

        if isDirectP2PMode {
            for p2p in directP2PDevices {
                if !p2p.virtualIpv4.isEmpty {
                    meshVirtualIps.insert(p2p.virtualIpv4.lowercased())
                }
                var subtitleParts: [String] = []
                if !p2p.virtualIpv4.isEmpty {
                    subtitleParts.append(p2p.virtualIpv4)
                }
                if p2p.isOnline {
                    if let lat = p2p.latencyMs {
                        subtitleParts.append(String(format: "%.0f ms", lat))
                    }
                    if !p2p.protocolName.isEmpty {
                        subtitleParts.append(p2p.protocolName.uppercased())
                    }
                    subtitleParts.append("P2P 直连")
                } else {
                    subtitleParts.append("离线缓存")
                }
                let subtitle = subtitleParts.isEmpty ? p2p.hostname : subtitleParts.joined(separator: " · ")

                let (badgeText, badgeTone, isBusy, busyDetail) = Self.resolveDirectP2PDeviceBadge(p2p)

                list.append(UnifiedDeviceItem(
                    uniqueKey: "p2p:\(p2p.deviceKey)",
                    isCloudSynced: false,
                    isDirectP2P: true,
                    syncedDevice: p2p.toSyncedDeviceInfo(),
                    directP2PDevice: p2p,
                    manualProfile: nil,
                    displayName: p2p.displayName,
                    primaryHost: p2p.virtualIpv4.isEmpty ? p2p.hostname : p2p.virtualIpv4,
                    targetSubtitle: subtitle,
                    osBadge: p2p.agentVersion.map { "Agent \($0)" },
                    isOnline: p2p.isOnline,
                    isPublicRelay: p2p.isOnline && p2p.isPublicRelay,
                    latencyMs: p2p.latencyMs,
                    protocolName: p2p.protocolName.isEmpty ? nil : p2p.protocolName,
                    linkBadgeText: badgeText,
                    linkBadgeTone: badgeTone,
                    isBusy: isBusy,
                    busyDetail: busyDetail,
                    streamOptions: StreamOptions.normalize(settings.defaultStream),
                    streamAppName: DeviceProfile.defaultStreamAppName,
                    securityPinRequired: p2p.securityPinRequired,
                    deviceKey: p2p.deviceKey
                ))
            }
        } else {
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
                    latencyMs: nil,
                    protocolName: nil,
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
            if let peerMatch {
                if peerMatch.connectionType == EasyTierManager.connectionTypeP2P {
                    badgeText = "P2P"
                    badgeTone = .ready
                } else if peerMatch.connectionType == EasyTierManager.connectionTypeRelay {
                    badgeText = "中继"
                    badgeTone = .warning
                } else {
                    badgeText = "虚拟网"
                    badgeTone = .accent
                }
            } else {
                badgeText = "手动"
                badgeTone = .neutral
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
                isOnline: peerMatch != nil,
                isPublicRelay: false,
                latencyMs: peerMatch?.latencyMs,
                protocolName: peerMatch?.protocolName,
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

        if let key = selectedDeviceKey, list.contains(where: { $0.uniqueKey == key }) {
            if let current = list.first(where: { $0.uniqueKey == key }) {
                activeStreamOptions = current.streamOptions
            }
        } else {
            selectedDeviceKey = list.first?.uniqueKey
            if let first = list.first {
                activeStreamOptions = first.streamOptions
            }
        }
    }

    public func selectDevice(_ key: String?) {
        if pendingAutoConnectTarget != nil && key != highlightedTargetDeviceKey {
            cancelPendingAutoConnect()
        }
        selectedDeviceKey = key
        isRenamingSelectedDevice = false
        renameDeviceFeedback = nil
        if securityPinPromptDeviceKey != key {
            securityPinPromptDeviceKey = nil
            connectSecurityPinInput = ""
        }
        if let dev = selectedDevice {
            activeStreamOptions = dev.streamOptions
        }
    }

    // MARK: - Device CRUD & Inline Rename

    public func presentAddDeviceSheet() {
        editingManualDevice = nil
        isPresentingDeviceSheet = true
    }

    public func presentEditSelectedDeviceSheet() {
        guard let dev = selectedDevice, !dev.isMeshManaged, let profile = dev.manualProfile else {
            showBanner("自动组网设备请使用「重命名」，地址由组网自动维护。", tone: .neutral)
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
                settings.devices.removeAll { $0.hostAddress.caseInsensitiveCompare(profile.hostAddress) == .orderedSame && $0.name == profile.name }
                settings.devices.append(profile)
            }

            try settingsStore.save(settings)
            isPresentingDeviceSheet = false
            editingManualDevice = nil
            rebuildUnifiedDevices()
            selectDevice("local:\(profile.name):\(profile.hostAddress)")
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

        if item.isDirectP2P, let deviceKey = item.deviceKey {
            settings.directP2PCachedDevices = DirectP2PPeerDiscovery.removeCachedDevice(
                settings.directP2PCachedDevices,
                deviceKey: deviceKey
            )
            directP2PDevices.removeAll {
                $0.deviceKey.caseInsensitiveCompare(deviceKey) == .orderedSame
            }
            settings.deviceAliases?.removeValue(forKey: deviceKey)
            persistSettingsQuietly()
            rebuildUnifiedDevices()
            rebuildEasyTierPeerRows()
            showBanner("已从本地 P2P 设备缓存中移除「\(item.displayName)」。", tone: .ready)
            return
        }

        if item.isCloudSynced, let synced = item.syncedDevice {
            guard let acct = settings.account,
                  let token = SecretProtector.tryUnprotect(acct.protectedSessionToken), !token.isEmpty else {
                showBanner("当前未登录同步账号，无法删除云端设备。", tone: .warning)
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
                rebuildEasyTierPeerRows()
                showBanner("已从云端设备列表中移除「\(item.displayName)」。", tone: .ready)
            } catch let SyncApiError.apiError(statusCode, _, _) where statusCode == 404 {
                syncMutationVersion &+= 1
                syncedDevices.removeAll {
                    $0.id == synced.id ||
                    $0.deviceKey.caseInsensitiveCompare(synced.deviceKey) == .orderedSame
                }
                settings.deviceAliases?.removeValue(forKey: synced.deviceKey)
                persistSettingsQuietly()
                rebuildUnifiedDevices()
                rebuildEasyTierPeerRows()
                showBanner("「\(item.displayName)」已从云端移除。", tone: .ready)
            } catch {
                showBanner("移除云端设备失败：\(error.localizedDescription)", tone: .danger)
            }
        } else if let profile = item.manualProfile {
            settings.devices.removeAll { $0 == profile }
            persistSettingsQuietly()
            rebuildUnifiedDevices()
            rebuildEasyTierPeerRows()
            showBanner("已移除手动设备「\(item.displayName)」。", tone: .ready)
        }
    }

    public func beginRenameSelectedDevice() {
        guard let dev = selectedDevice else { return }
        renameDeviceInput = dev.displayName
        renameDeviceFeedback = nil
        isRenamingSelectedDevice = true
    }

    public func confirmRenameSelectedDevice() async {
        guard let dev = selectedDevice else { return }
        do {
            let normalized = try DeviceIdentityHelper.normalizeDeviceName(renameDeviceInput)
            if dev.isDirectP2P, let deviceKey = dev.deviceKey {
                var aliases = settings.deviceAliases ?? [:]
                aliases[deviceKey] = normalized
                settings.deviceAliases = aliases
                if var cached = settings.directP2PCachedDevices {
                    for idx in cached.indices where cached[idx].deviceKey.caseInsensitiveCompare(deviceKey) == .orderedSame {
                        cached[idx].deviceName = normalized
                    }
                    settings.directP2PCachedDevices = cached
                }
                directP2PDevices = directP2PDevices.map { d in
                    guard d.deviceKey.caseInsensitiveCompare(deviceKey) == .orderedSame else { return d }
                    return DirectP2PDiscoveredDevice(
                        deviceKey: d.deviceKey,
                        displayName: normalized,
                        hostname: d.hostname,
                        virtualIpv4: d.virtualIpv4,
                        isOnline: d.isOnline,
                        isPublicRelay: d.isPublicRelay,
                        connectionType: d.connectionType,
                        latencyMs: d.latencyMs,
                        protocolName: d.protocolName,
                        sunshineReady: d.sunshineReady,
                        sunshinePort: d.sunshinePort,
                        agentPort: d.agentPort,
                        securityPinRequired: d.securityPinRequired,
                        isBeingControlled: d.isBeingControlled,
                        isControllingOther: d.isControllingOther,
                        controlledByName: d.controlledByName,
                        supportsLiteConsole: d.supportsLiteConsole,
                        liteConsoleFilesEnabled: d.liteConsoleFilesEnabled,
                        liteConsoleProcessesEnabled: d.liteConsoleProcessesEnabled,
                        liteConsoleTerminalEnabled: d.liteConsoleTerminalEnabled,
                        liveThumbnailEnabled: d.liveThumbnailEnabled,
                        consolePinRequired: d.consolePinRequired,
                        agentVersion: d.agentVersion,
                        hardwareSummary: d.hardwareSummary,
                        lastSeenUtc: d.lastSeenUtc
                    )
                }
                persistSettingsQuietly()
                isRenamingSelectedDevice = false
                rebuildUnifiedDevices()
                showBanner("P2P 设备本地备注名已更新为「\(normalized)」。", tone: .ready)
            } else if dev.isCloudSynced, let synced = dev.syncedDevice {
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
                isRenamingSelectedDevice = false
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
                isRenamingSelectedDevice = false
                rebuildUnifiedDevices()
                selectDevice("local:\(updated.name):\(updated.hostAddress)")
                showBanner("设备名称已更新为「\(normalized)」。", tone: .ready)
            }
        } catch {
            renameDeviceFeedback = error.localizedDescription
        }
    }

    // MARK: - Stream Options Persistence

    public func applyStreamPreset(_ preset: StreamQualityPreset) {
        if preset == .custom {
            var copy = activeStreamOptions
            copy.preset = .custom
            updateActiveStreamOptions(copy)
        } else {
            updateActiveStreamOptions(StreamOptions.fromPreset(preset))
        }
    }

    public func updateActiveStreamOptions(_ newOptions: StreamOptions) {
        let normalized = StreamOptions.normalize(newOptions)
        activeStreamOptions = normalized
        settings.defaultStream = normalized
        if let dev = selectedDevice, !dev.isCloudSynced, let profile = dev.manualProfile,
           let idx = settings.devices.firstIndex(of: profile),
           let updated = try? DeviceProfile.create(
               name: profile.name,
               hostAddress: profile.hostAddress,
               stream: normalized,
               streamAppName: profile.streamAppName
           ) {
            settings.devices[idx] = updated
        }
        persistSettingsQuietly()
        rebuildUnifiedDevices()
    }

    // MARK: - Connect & Pair Workflows

    public func connectSelectedDevice(securityPin: String? = nil) async {
        guard let dev = selectedDevice else { return }
        if isConnectingOrPairing { return }

        if dev.isCloudSynced, let synced = dev.syncedDevice {
            let lockStatus = RemoteControlLockPolicy.parseStatus(synced.remoteControlState)
            let isMine = synced.controlledByDeviceKey?.caseInsensitiveCompare(localDeviceKey) == .orderedSame
            let check = RemoteControlLockPolicy.canInitiateConnection(targetStatus: lockStatus, isControlledByLocal: isMine)
            if !check.allowed {
                showBanner(check.blockReason ?? "目标设备当前不可连接。", tone: .warning)
                return
            }
        }

        isConnectingOrPairing = true
        defer { isConnectingOrPairing = false }

        var targetHost = dev.primaryHost
        var linkHint = dev.linkBadgeText
        var isPublicRelaySession = dev.isPublicRelay
        var peerContext: AgentPeerSessionContext? = nil
        var lockContext: RemoteSessionLockContext? = nil

        if dev.isDirectP2P, let p2p = dev.directP2PDevice {
            let agentPort = p2p.agentPort > 0 ? p2p.agentPort : AgentIpcConstants.defaultAgentPort
            await ensureEasyTierPeersFreshForConnect(targetVirtualIp: p2p.virtualIpv4)
            // Refresh P2P peer mapping in case target rebooted and DHCP reassigned its IP.
            if let authKey = activeDirectP2PAuthKey, !authKey.isEmpty {
                let targetIp = EasyTierPeerHelpers.stripCidrSuffix(p2p.virtualIpv4)
                    .trimmingCharacters(in: .whitespacesAndNewlines)
                if !targetIp.isEmpty {
                    targetHost = targetIp
                }

                var liveProbe = await peerClient.getInfo(
                    targetHost: targetHost,
                    agentPort: agentPort,
                    agentAuthKey: authKey,
                    timeoutOverride: 2.2
                )
                if !liveProbe.ok {
                    // Target may have rebooted and received a new DHCP virtual IP; re-probe peers by DeviceKey.
                    await refreshEasyTierStatus()
                    await refreshDirectP2PDiscovery(silent: true)
                    if let rebound = directP2PDevices.first(where: {
                        $0.deviceKey.caseInsensitiveCompare(p2p.deviceKey) == .orderedSame &&
                        !$0.virtualIpv4.isEmpty
                    }) {
                        let reboundIp = EasyTierPeerHelpers.stripCidrSuffix(rebound.virtualIpv4)
                        if !reboundIp.isEmpty && reboundIp.caseInsensitiveCompare(targetHost) != .orderedSame {
                            targetHost = reboundIp
                            liveProbe = await peerClient.getInfo(
                                targetHost: targetHost,
                                agentPort: agentPort,
                                agentAuthKey: authKey,
                                timeoutOverride: 2.2
                            )
                        }
                    }
                }
                if liveProbe.ok, let peerInfo = liveProbe.info {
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

                peerContext = AgentPeerSessionContext(agentPort: agentPort, agentAuthKey: authKey)
                lockContext = RemoteSessionLockContext(
                    localDeviceKey: localDeviceKey,
                    localDeviceName: localDisplayName,
                    targetDeviceKey: p2p.deviceKey,
                    syncServerUrl: nil,
                    syncSessionToken: nil,
                    syncServerCertThumbprint: nil,
                    onSyncedDevicesUpdated: nil
                )

                if let matchedPeer = easyTierStatus.peers.first(where: {
                    !$0.isSelf && EasyTierPeerHelpers.stripCidrSuffix($0.virtualIpv4)
                        .caseInsensitiveCompare(targetHost) == .orderedSame
                }) {
                    isPublicRelaySession = directP2PUsesPublicRelays && DirectP2PPeerDiscovery.isRelayConnection(matchedPeer.connectionType)
                    if isPublicRelaySession {
                        linkHint = "公共中继 · 带宽受限"
                    } else if matchedPeer.connectionType == EasyTierManager.connectionTypeP2P {
                        linkHint = "直连 P2P"
                    } else if DirectP2PPeerDiscovery.isRelayConnection(matchedPeer.connectionType) {
                        linkHint = "中继 Relay"
                    }
                }

                // Pre-flight Security PIN / silent auto-pair when Agent channel is reachable
                if liveProbe.ok {
                    let gsClient = makeGameStreamClient()
                    let info = try? await gsClient.getServerInfo(host: targetHost)
                    if info?.pairStatus != 1 {
                        let pairResult = await autoPairOrchestrator.nativeAutoPair(
                            gsClient: gsClient,
                            targetHost: targetHost,
                            agentPort: agentPort,
                            agentAuthKey: authKey,
                            clientName: localDisplayName,
                            securityPin: securityPin
                        )
                        switch pairResult.status {
                        case .needSecurityPin, .invalidSecurityPin:
                            securityPinPromptDeviceKey = dev.uniqueKey
                            securityPinPromptHint = pairResult.message
                            showBanner(pairResult.message, tone: .warning)
                            return
                        case .failed:
                            showBanner("自动配对提示：\(pairResult.message)", tone: .warning)
                        case .succeeded:
                            securityPinPromptDeviceKey = nil
                            connectSecurityPinInput = ""
                            showBanner("已完成「\(dev.displayName)」自动配对。", tone: .ready)
                        }
                    }
                } else {
                    showBanner("正在尝试连接 P2P 节点 \(targetHost)…", tone: .warning)
                }
            } else {
                showBanner("当前 P2P 直连组网凭据不可用，请在「网络节点」重新创建或导入口令。", tone: .warning)
                return
            }
        } else if dev.isCloudSynced, let synced = dev.syncedDevice, let acct = settings.account, let mesh = acct.meshConfig {
            let agentPort = synced.agentPort > 0 ? synced.agentPort : AgentIpcConstants.defaultAgentPort
            await ensureEasyTierPeersFreshForConnect(targetVirtualIp: synced.virtualIpv4)
            let resolution = await TargetHostResolver.resolve(
                synced: synced,
                easyTierPeers: easyTierStatus.peers,
                agentPort: agentPort,
                agentAuthKey: mesh.agentAuthKey,
                peerClient: peerClient,
                routeMode: easyTierRouteMode
            )

            if resolution.succeeded, let resolved = resolution.resolvedHost {
                if let peerInfo = resolution.peerInfo {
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
                targetHost = resolved
                if resolution.usedLanFallback {
                    linkHint = "局域网直连"
                } else if easyTierRouteMode == .forceRelay &&
                    EasyTierPeerHelpers.stripCidrSuffix(resolved).caseInsensitiveCompare(
                        EasyTierPeerHelpers.stripCidrSuffix(synced.virtualIpv4)
                    ) == .orderedSame {
                    linkHint = "中继转发"
                } else {
                    linkHint = dev.linkBadgeText
                }
            } else if easyTierRouteMode == .forceRelay && !synced.virtualIpv4.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                showBanner(resolution.failureMessage ?? "无法通过强制中转连接目标节点「\(dev.displayName)」。", tone: .warning)
                return
            } else {
                showBanner(resolution.failureMessage ?? "无法探测到目标设备「\(dev.displayName)」的控制通道，尝试直接连接 \(targetHost)…", tone: .warning)
            }

            if !mesh.agentAuthKey.isEmpty {
                peerContext = AgentPeerSessionContext(agentPort: agentPort, agentAuthKey: mesh.agentAuthKey)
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

            // Pre-flight check for Security PIN / auto-pair if peer channel is reachable
            if let peerCtx = peerContext, resolution.succeeded {
                let gsClient = makeGameStreamClient()
                let info = try? await gsClient.getServerInfo(host: targetHost)
                if info?.pairStatus != 1 {
                    let pairResult = await autoPairOrchestrator.nativeAutoPair(
                        gsClient: gsClient,
                        targetHost: targetHost,
                        agentPort: peerCtx.agentPort,
                        agentAuthKey: peerCtx.agentAuthKey,
                        clientName: localDisplayName,
                        securityPin: securityPin
                    )
                    switch pairResult.status {
                    case .needSecurityPin, .invalidSecurityPin:
                        securityPinPromptDeviceKey = dev.uniqueKey
                        securityPinPromptHint = pairResult.message
                        showBanner(pairResult.message, tone: .warning)
                        return
                    case .failed:
                        showBanner("自动配对提示：\(pairResult.message)", tone: .warning)
                    case .succeeded:
                        securityPinPromptDeviceKey = nil
                        connectSecurityPinInput = ""
                        showBanner("已完成「\(dev.displayName)」自动配对。", tone: .ready)
                    }
                }
            }
        }

        securityPinPromptDeviceKey = nil
        connectSecurityPinInput = ""

        let deviceProfile = dev.toDeviceProfile(overrideHost: targetHost)
        let sessionKey = "\(dev.uniqueKey)::\(targetHost)"
        if let existing = activeSessionControllers[sessionKey] {
            existing.window?.makeKeyAndOrderFront(nil)
            return
        }

        let controller = RemoteSessionWindowController(
            device: deviceProfile,
            targetHost: targetHost,
            linkHint: linkHint,
            isPublicRelay: isPublicRelaySession,
            peerContext: peerContext,
            lockContext: lockContext,
            autoMatchResolution: settings.autoMatchResolution,
            autoSyncClipboard: settings.autoSyncClipboard,
            replayBufferEnabled: settings.replayBufferEnabled,
            replayDurationSeconds: settings.replayDurationSeconds,
            replayMaxMemoryMb: settings.replayMaxMemoryMb,
            screenshotCopyToClipboard: settings.screenshotCopyToClipboard,
            onStreamOptionsChanged: { [weak self] updatedOptions in
                Task { @MainActor [weak self] in
                    self?.updateActiveStreamOptions(updatedOptions)
                }
            },
            onSessionPrefsChanged: { [weak self] autoMatch, autoClip in
                Task { @MainActor [weak self] in
                    self?.settings.autoMatchResolution = autoMatch
                    self?.settings.autoSyncClipboard = autoClip
                    self?.persistSettingsQuietly()
                }
            },
            onReplayPrefsChanged: { [weak self] enabled, durationSec, maxMemMb, copyClip in
                Task { @MainActor [weak self] in
                    self?.updateReplayPreferences(
                        enabled: enabled,
                        durationSeconds: durationSec,
                        maxMemoryMb: maxMemMb,
                        screenshotCopyToClipboard: copyClip
                    )
                }
            },
            onClosed: { [weak self] in
                Task { @MainActor [weak self] in
                    self?.activeSessionControllers.removeValue(forKey: sessionKey)
                    let stillControlling = !(self?.activeSessionControllers.isEmpty ?? true)
                    await self?.updateLocalControllingStateSerialized(
                        isControlling: stillControlling,
                        sessionId: self?.activeSessionControllers.values.first?.sessionId
                    )
                    if !stillControlling {
                        self?.tryPresentPendingDeferredUpdateIfReady()
                    }
                }
            }
        )

        activeSessionControllers[sessionKey] = controller
        await updateLocalControllingStateSerialized(isControlling: true, sessionId: controller.sessionId)
        controller.showWindow(nil)
        controller.window?.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    public func pairSelectedDevice() async {
        guard let dev = selectedDevice else { return }
        if isConnectingOrPairing { return }
        isConnectingOrPairing = true
        defer { isConnectingOrPairing = false }

        let gsClient = makeGameStreamClient()
        let host = dev.primaryHost

        // Try silent auto-pair first for DirectP2P devices
        if dev.isDirectP2P, let p2p = dev.directP2PDevice, let authKey = activeDirectP2PAuthKey, !authKey.isEmpty {
            let port = p2p.agentPort > 0 ? p2p.agentPort : AgentIpcConstants.defaultAgentPort
            await ensureEasyTierPeersFreshForConnect(targetVirtualIp: p2p.virtualIpv4)
            let resolvedHost = EasyTierPeerHelpers.stripCidrSuffix(p2p.virtualIpv4).isEmpty
                ? host
                : EasyTierPeerHelpers.stripCidrSuffix(p2p.virtualIpv4)
            let result = await autoPairOrchestrator.nativeAutoPair(
                gsClient: gsClient,
                targetHost: resolvedHost,
                agentPort: port,
                agentAuthKey: authKey,
                clientName: localDisplayName,
                securityPin: connectSecurityPinInput.isEmpty ? nil : connectSecurityPinInput
            )
            switch result.status {
            case .succeeded:
                showBanner("「\(dev.displayName)」自动配对成功！", tone: .ready)
                return
            case .needSecurityPin, .invalidSecurityPin:
                securityPinPromptDeviceKey = dev.uniqueKey
                securityPinPromptHint = result.message
                showBanner(result.message, tone: .warning)
                return
            case .failed:
                break // Fall through to manual 4-digit PIN pairing
            }
        }

        // Try silent auto-pair first for cloud devices
        if dev.isCloudSynced, let synced = dev.syncedDevice, let mesh = settings.account?.meshConfig, !mesh.agentAuthKey.isEmpty {
            let port = synced.agentPort > 0 ? synced.agentPort : AgentIpcConstants.defaultAgentPort
            await ensureEasyTierPeersFreshForConnect(targetVirtualIp: synced.virtualIpv4)
            let resolution = await TargetHostResolver.resolve(
                synced: synced,
                easyTierPeers: easyTierStatus.peers,
                agentPort: port,
                agentAuthKey: mesh.agentAuthKey,
                peerClient: peerClient,
                routeMode: easyTierRouteMode
            )
            let resolvedHost = resolution.resolvedHost ?? host
            let result = await autoPairOrchestrator.nativeAutoPair(
                gsClient: gsClient,
                targetHost: resolvedHost,
                agentPort: port,
                agentAuthKey: mesh.agentAuthKey,
                clientName: localDisplayName,
                securityPin: connectSecurityPinInput.isEmpty ? nil : connectSecurityPinInput
            )
            switch result.status {
            case .succeeded:
                showBanner("「\(dev.displayName)」自动安全配对成功！", tone: .ready)
                return
            case .needSecurityPin, .invalidSecurityPin:
                securityPinPromptDeviceKey = dev.uniqueKey
                securityPinPromptHint = result.message
                showBanner(result.message, tone: .warning)
                return
            case .failed:
                break // Fall through to manual 4-digit PIN pairing
            }
        }

        // Manual 4-digit PIN pairing
        let pin = String(format: "%04d", Int.random(in: 0..<10_000))
        manualPairPin = pin
        manualPairDeviceName = dev.displayName
        showBanner("请在目标主机「\(dev.displayName)」输入 4 位配对 PIN：\(pin)", tone: .accent)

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

    // MARK: - Account Sync & EasyTier

    public func submitSyncAuth() async {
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
            let existingThumbprint = (settings.account?.serverUrl.caseInsensitiveCompare(normalizedUrl) == .orderedSame)
                ? settings.account?.serverCertThumbprint
                : nil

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

            // Apply synced EasyTier mesh config automatically
            settings.networkMode = .cloudSync
            networkMode = .cloudSync
            let existingAutoStart = settings.easyTier?.autoStartWithApp ?? true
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
                autoStartWithApp: existingAutoStart,
                routeMode: existingRouteMode
            )
            syncPasswordInput = ""
            syncInviteCodeInput = ""
            showResetTlsTrustButton = (thumbprint?.isEmpty == false)
            syncManualEasyTierFieldsFromSettings()
            try settingsStore.save(settings)

            await performCloudCheckin(silent: false)
            await pushConfigToDaemonIfRunning()
            await startEasyTier(silent: true)

            syncAccountFeedback = "已登录账号「\(authResult.user.username)」，自动同步与虚拟组网已配置完成。"
            syncAccountFeedbackIsError = false
            showBanner("账号「\(authResult.user.username)」登录并同步成功。", tone: .ready)
        } catch let err as SyncApiError {
            if case .certificateMismatch = err {
                showResetTlsTrustButton = true
            }
            syncAccountFeedback = err.localizedDescription
            syncAccountFeedbackIsError = true
        } catch {
            syncAccountFeedback = error.localizedDescription
            syncAccountFeedbackIsError = true
        }
    }

    public func resetTlsTrust() {
        settings.account?.serverCertThumbprint = nil
        showResetTlsTrustButton = false
        persistSettingsQuietly()
        syncAccountFeedback = "已清空本地保存的服务器 TLS 指纹信任，下次登录将重新信任新证书。"
        syncAccountFeedbackIsError = false
    }

    public func syncNow() async {
        if hasUnreadableLegacySession {
            syncAccountFeedback = "登录凭据已升级为本地无钥匙串加密存储，请重新输入密码登录以同步在线设备。"
            syncAccountFeedbackIsError = true
            showBanner("本地登录凭据已升级，请重新输入密码登录。", tone: .warning)
            return
        }
        await performCloudCheckin(silent: false)
        await refreshEasyTierStatus()
    }

    public func performCloudCheckin(silent: Bool) async {
        guard let acct = settings.account else {
            return
        }
        guard let token = SecretProtector.tryUnprotect(acct.protectedSessionToken), !token.isEmpty else {
            if hasUnreadableLegacySession {
                syncAccountFeedback = "登录凭据已升级为本地无钥匙串加密存储，请重新输入密码登录以同步在线设备。"
                syncAccountFeedbackIsError = true
                if !silent {
                    showBanner("本地登录凭据已升级，请前往「网络节点」重新输入密码登录。", tone: .warning)
                }
            }
            return
        }

        if isSyncingDevices { return }
        isSyncingDevices = true
        let startMutationVersion = syncMutationVersion
        defer { isSyncingDevices = false }

        let localMetrics = await hardwareMetricsSampler.sampleCachedAsync(maxAgeSeconds: 2.0)

        let req = SyncCheckinRequest(
            deviceKey: localDeviceKey,
            name: localDisplayName,
            hostname: localNetworkInfo.hostName,
            lanIpv4: localNetworkInfo.ipv4Addresses.first,
            lanIpv6: localNetworkInfo.ipv6Addresses.first,
            sunshineReady: sunshineRunning || (daemonStatus?.sunshineManagedReady ?? false),
            sunshinePort: SunshineManager.defaultStreamPort,
            agentPort: AgentIpcConstants.defaultAgentPort,
            securityPinRequired: securityPinRequired,
            gpuEncoder: gpuEncoders.first?.encoderName,
            osVersion: AgentIpcConstants.getOsVersionDisplay(),
            controllable: true,
            deviceRole: "host",
            hardwareMetrics: localMetrics
        )

        do {
            let result = try await syncApi.checkinDevice(
                serverUrl: acct.serverUrl,
                sessionToken: token,
                requestBody: req,
                expectedThumbprint: acct.serverCertThumbprint,
                allowTrustOnFirstUse: acct.serverCertThumbprint == nil
            )
            if syncMutationVersion == startMutationVersion {
                syncedDevices = result.devices
            }
            if !result.device.virtualIpv4.isEmpty {
                settings.account?.assignedVirtualIpv4 = result.device.virtualIpv4
                if var et = settings.easyTier {
                    et.virtualIpv4 = "\(result.device.virtualIpv4)/24"
                    et.autoAssignIpv4 = false
                    settings.easyTier = et
                    syncManualEasyTierFieldsFromSettings()
                }
            }
            if let obs = result.observedCertThumbprint, settings.account?.serverCertThumbprint == nil {
                settings.account?.serverCertThumbprint = obs
            }
            persistSettingsQuietly()
            rebuildUnifiedDevices()
            rebuildEasyTierPeerRows()

            let remoteCount = remoteSyncedDevices.count
            let onlineCount = onlineRemoteDeviceCount
            if !silent {
                syncAccountFeedback = "同步成功：本机虚拟 IP \(result.device.virtualIpv4)，共发现 \(remoteCount) 台远程设备（\(onlineCount) 台在线）。"
                syncAccountFeedbackIsError = false
                showBanner("设备列表同步完成：\(onlineCount) 台在线 / 共 \(remoteCount) 台远程设备。", tone: .ready)
            }
        } catch let err as SyncApiError {
            switch err {
            case .certificateMismatch:
                showResetTlsTrustButton = true
            case .apiError(let statusCode, _, _) where statusCode == 401:
                settings.account?.protectedSessionToken = ""
                syncedDevices = []
                persistSettingsQuietly()
                rebuildUnifiedDevices()
                syncAccountFeedback = "账号登录状态已过期，请重新输入密码登录。"
                syncAccountFeedbackIsError = true
                showBanner("账号会话已过期，请前往「网络节点」重新登录。", tone: .warning)
                return
            default:
                break
            }
            if !silent {
                syncAccountFeedback = "同步失败：\(err.localizedDescription)"
                syncAccountFeedbackIsError = true
                showBanner("同步失败：\(err.localizedDescription)", tone: .danger)
            }
        } catch {
            if !silent {
                syncAccountFeedback = "同步失败：\(error.localizedDescription)"
                syncAccountFeedbackIsError = true
                showBanner("同步失败：\(error.localizedDescription)", tone: .danger)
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
        await pushConfigToDaemonIfRunning()
        rebuildUnifiedDevices()
        rebuildEasyTierPeerRows()
        showBanner("已退出同步账号。", tone: .neutral)
    }

    public func startEasyTier(silent: Bool = false) async {
        if isDirectP2PMode, var d2p = settings.directP2P, d2p.hasCredentials, !d2p.enabled {
            d2p.enabled = true
            settings.directP2P = d2p
            persistSettingsQuietly()
        }

        if let daemon = daemonStatus, daemon.serviceRunning {
            await pushConfigToDaemonIfRunning()
            let res = await agentIpc.startEasyTier()
            if let s = res.status { daemonStatus = s }
            await refreshEasyTierStatus()
            if isDirectP2PMode {
                await refreshDirectP2PDiscovery(silent: true)
            }
            if !silent {
                showBanner(res.ok ? "已通过守护服务启动 EasyTier 虚拟组网。" : (res.error ?? "启动 EasyTier 失败。"), tone: res.ok ? .ready : .warning)
            }
            return
        }

        guard let corePath = easyTierEngineStatus.executablePath else {
            if !silent { showBanner("尚未安装 EasyTier 引擎，请前往「引擎与设置」一键安装。", tone: .warning) }
            return
        }
        guard let config = effectiveEasyTierConfigForCurrentMode(), !config.networkName.isEmpty, !config.networkSecret.isEmpty else {
            if !silent {
                let msg = isDirectP2PMode
                    ? "请先创建或导入 P2P 组网口令。"
                    : "请先登录账号同步或在下方展开填写手动组网参数。"
                showBanner(msg, tone: .warning)
            }
            return
        }

        do {
            _ = try EasyTierManager.startMesh(coreExecutable: corePath, config: config)
            try? await Task.sleep(nanoseconds: 600_000_000)
            await refreshEasyTierStatus()
            if isDirectP2PMode {
                await refreshDirectP2PDiscovery(silent: true)
            }
            if !silent {
                let msg = easyTierStatus.needsElevationWarning
                    ? "EasyTier 已启动，但 macOS 创建 utun 虚拟网卡需管理员权限，建议在「本机被控」启用系统守护服务。"
                    : "EasyTier 虚拟组网已启动。"
                showBanner(msg, tone: easyTierStatus.needsElevationWarning ? .warning : .ready)
            }
        } catch {
            if !silent { showBanner("启动 EasyTier 失败：\(error.localizedDescription)", tone: .danger) }
        }
    }

    public func stopEasyTier() async {
        easyTierRouteRefreshTask?.cancel()
        easyTierRouteRefreshTask = nil
        if let daemon = daemonStatus, daemon.serviceRunning {
            let res = await agentIpc.stopEasyTier()
            if let s = res.status { daemonStatus = s }
            await refreshEasyTierStatus()
            showBanner(res.ok ? "已停止 EasyTier 虚拟组网。" : (res.error ?? "停止失败。"), tone: res.ok ? .neutral : .warning)
            return
        }
        _ = await Task.detached { EasyTierManager.stopMesh() }.value
        await refreshEasyTierStatus()
        showBanner("已停止本地 EasyTier 进程。", tone: .neutral)
    }

    public func setEasyTierRouteMode(_ mode: EasyTierRouteMode) async {
        let savedMode = isDirectP2PMode
            ? (settings.directP2P?.routeMode ?? .autoDirect)
            : (settings.easyTier?.routeMode ?? .autoDirect)
        if easyTierRouteMode != mode {
            easyTierRouteMode = mode
        }
        guard savedMode != mode else { return }

        easyTierRouteRefreshTask?.cancel()
        easyTierRouteRefreshTask = nil

        if isDirectP2PMode {
            var d2p = settings.directP2P ?? DirectP2PConfig()
            d2p.routeMode = mode
            settings.directP2P = d2p
        } else {
            var updated = settings.easyTier ?? EasyTierConfig()
            updated.routeMode = mode
            settings.easyTier = updated
        }
        persistSettingsQuietly()

        if daemonStatus?.serviceRunning == true {
            await pushConfigToDaemonIfRunning()
            await refreshEasyTierStatus()
            scheduleEasyTierPostSwitchRefresh()
            showBanner("已切换 EasyTier 路由模式为「\(mode.displayName)」，正在由守护服务应用。", tone: .ready)
            return
        }

        if easyTierStatus.running,
           let corePath = easyTierEngineStatus.executablePath,
           let updated = effectiveEasyTierConfigForCurrentMode(),
           !updated.networkName.isEmpty,
           !updated.networkSecret.isEmpty {
            _ = await Task.detached { EasyTierManager.stopMesh() }.value
            try? await Task.sleep(nanoseconds: 250_000_000)
            do {
                _ = try EasyTierManager.startMesh(coreExecutable: corePath, config: updated)
                try? await Task.sleep(nanoseconds: 500_000_000)
                await refreshEasyTierStatus()
                scheduleEasyTierPostSwitchRefresh()
                showBanner("已切换 EasyTier 路由模式为「\(mode.displayName)」并重启组网。", tone: .ready)
            } catch {
                await refreshEasyTierStatus()
                showBanner("重启 EasyTier 应用路由模式失败：\(error.localizedDescription)", tone: .danger)
            }
            return
        }

        easyTierFeedback = "路由模式已切换为「\(mode.displayName)」，下次启动组网时生效。"
        await refreshEasyTierStatus()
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
                if self.isDirectP2PMode && self.easyTierStatus.running {
                    await self.refreshDirectP2PDiscovery(silent: true)
                }
                if !self.easyTierStatus.running { return }
                let hasRemotePeer = self.easyTierStatus.peers.contains {
                    !$0.isSelf && !$0.virtualIpv4.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                }
                if hasRemotePeer { return }
            }
        }
    }

    private func ensureEasyTierPeersFreshForConnect(targetVirtualIp: String?) async {
        let cleanTarget = EasyTierPeerHelpers.stripCidrSuffix(targetVirtualIp ?? "")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        let meshEnabled = isDirectP2PMode
            ? (settings.directP2P?.enabled == true)
            : (settings.easyTier?.enabled == true)
        guard !cleanTarget.isEmpty,
              meshEnabled,
              easyTierStatus.running else {
            return
        }
        let hasTarget = easyTierStatus.peers.contains {
            !$0.isSelf && EasyTierPeerHelpers.stripCidrSuffix($0.virtualIpv4)
                .caseInsensitiveCompare(cleanTarget) == .orderedSame
        }
        if hasTarget { return }

        await refreshEasyTierStatus()
        guard easyTierStatus.running else { return }
        let hasAnyRemote = easyTierStatus.peers.contains {
            !$0.isSelf && !$0.virtualIpv4.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        }
        if !hasAnyRemote {
            try? await Task.sleep(nanoseconds: 1_200_000_000)
            await refreshEasyTierStatus()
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
            autoStartWithApp: manualEasyTierAutoStart,
            routeMode: easyTierRouteMode
        )
        do {
            let validated = try EasyTierConfig.validate(draft)
            settings.easyTier = validated
            try settingsStore.save(settings)
            await pushConfigToDaemonIfRunning()
            easyTierFeedback = "组网参数已保存。"
            showBanner("EasyTier 组网配置已保存。", tone: .ready)
        } catch {
            easyTierFeedback = error.localizedDescription
        }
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
            rebuildEasyTierPeerRows()
            showBanner("已将节点「\(name)」(\(host)) 添加至我的设备。", tone: .ready)
        } catch {
            showBanner("添加节点失败：\(error.localizedDescription)", tone: .danger)
        }
    }

    public func locateExistingPeerDevice(_ row: EasyTierPeerRow) {
        if let key = row.classification.existingDeviceUniqueKey {
            selectedTab = .remote
            selectDevice(key)
        }
    }

    private func rebuildEasyTierPeerRows() {
        let localV4 = effectiveLocalVirtualIpv4
        let assignedV4 = isDirectP2PMode ? nil : settings.account?.assignedVirtualIpv4
        let localHost = localNetworkInfo.hostName
        let effectiveSyncedForClassification: [SyncedDeviceInfo] = isDirectP2PMode
            ? directP2PDevices.map { $0.toSyncedDeviceInfo() }
            : syncedDevices

        easyTierPeerRows = easyTierStatus.peers.enumerated().map { idx, peer in
            let isSelf = DeviceIdentityHelper.isLocalPeer(
                peer,
                localVirtualIpv4: localV4,
                assignedVirtualIpv4: assignedV4,
                localHostName: localHost
            )
            var cls = DeviceIdentityHelper.classifyPeer(
                peer,
                isSelf: isSelf,
                syncedDevices: effectiveSyncedForClassification,
                localDevices: settings.devices
            )
            if isDirectP2PMode, cls.state == .alreadySynced,
               let p2pMatch = directP2PDevices.first(where: {
                   !$0.virtualIpv4.isEmpty &&
                   $0.virtualIpv4.caseInsensitiveCompare(peer.virtualIpv4) == .orderedSame
               }) {
                cls = PeerClassification(
                    state: .alreadySynced,
                    existingDeviceUniqueKey: "p2p:\(p2pMatch.deviceKey)",
                    existingDeviceName: p2pMatch.displayName
                )
            }
            let (badgeText, tone): (String, RDStatusBadge.Tone) = {
                if isSelf { return (EasyTierManager.connectionTypeSelf, .accent) }
                if peer.connectionType == EasyTierManager.connectionTypeP2P { return (EasyTierManager.connectionTypeP2P, .ready) }
                if peer.connectionType == EasyTierManager.connectionTypeRelay {
                    return (isDirectP2PMode && directP2PUsesPublicRelays ? "公共中继 · 带宽受限" : EasyTierManager.connectionTypeRelay, .warning)
                }
                return (peer.connectionType.isEmpty ? EasyTierManager.connectionTypeUnknown : peer.connectionType, .neutral)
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
        manualEasyTierAutoStart = et.autoStartWithApp
        easyTierRouteMode = isDirectP2PMode ? (settings.directP2P?.routeMode ?? .autoDirect) : et.routeMode
    }

    // MARK: - Serverless DirectP2P Mesh Management

    private func syncDirectP2PFieldsFromSettings() {
        let d2p = settings.directP2P ?? DirectP2PConfig()
        directP2PLabelInput = d2p.label ?? ""
        directP2PNetworkNameInput = d2p.networkName
        directP2PNetworkSecretInput = d2p.tryUnprotectNetworkSecret() ?? ""
        directP2PUseBuiltinPublicPeers = d2p.useBuiltinPublicPeers
        directP2PAutoStart = d2p.autoStartWithApp
        if isDirectP2PMode {
            easyTierRouteMode = d2p.routeMode
        }
    }

    public func switchNetworkMode(_ targetMode: NetworkMode) async {
        let normalizedTarget: NetworkMode = (targetMode == .directP2P) ? .directP2P : .cloudSync
        guard networkMode != normalizedTarget || settings.networkMode != normalizedTarget else { return }

        cancelPendingAutoConnect()
        networkMode = normalizedTarget
        settings.networkMode = normalizedTarget
        if var d2p = settings.directP2P, d2p.hasCredentials {
            d2p.enabled = (normalizedTarget == .directP2P)
            settings.directP2P = d2p
        }
        easyTierRouteMode = isDirectP2PMode
            ? (settings.directP2P?.routeMode ?? .autoDirect)
            : (settings.easyTier?.routeMode ?? .autoDirect)

        persistSettingsQuietly()

        if isDirectP2PMode {
            let seeded = DirectP2PPeerDiscovery.mergeDiscoveryResults(
                onlineProbes: [],
                existingCachedDevices: settings.directP2PCachedDevices,
                deviceAliases: settings.deviceAliases,
                localDeviceKey: localDeviceKey,
                usingPublicRelay: directP2PUsesPublicRelays
            )
            directP2PDevices = seeded.devices
        }

        await pushConfigToDaemonIfRunning()

        // Restart or stop local EasyTier when daemon is not running so mode switch takes effect cleanly.
        if daemonStatus?.serviceRunning != true {
            _ = await Task.detached { EasyTierManager.stopMesh() }.value
            if let cfg = effectiveEasyTierConfigForCurrentMode(), cfg.enabled,
               let corePath = easyTierEngineStatus.executablePath {
                _ = try? EasyTierManager.startMesh(coreExecutable: corePath, config: cfg)
            }
        }

        await refreshEasyTierStatus()
        if isDirectP2PMode {
            if isDirectP2PConfigured {
                scheduleEasyTierPostSwitchRefresh()
                await refreshDirectP2PDiscovery(silent: true)
            }
            showBanner("已切换至「P2P 直连组网」模式，原有账号同步与手动设备配置已保留。", tone: .ready)
        } else {
            if isLoggedIn {
                await performCloudCheckin(silent: true)
            }
            showBanner("已切换至「账号同步」模式，原有 P2P 组网与手动设备配置已保留。", tone: .ready)
        }
        rebuildUnifiedDevices()
        rebuildEasyTierPeerRows()
    }

    public func createDirectP2PMesh() async {
        directP2PFeedback = nil
        directP2PFeedbackIsError = false
        cancelPendingAutoConnect()
        do {
            let existingPeers = settings.directP2P?.peerUrls
            let labelDraft = directP2PLabelInput.trimmingCharacters(in: .whitespacesAndNewlines)
            let payload = try DirectP2PInviteUri.generate(
                label: labelDraft.isEmpty ? nil : labelDraft,
                peerUrls: existingPeers
            )
            let protectedCfg = try DirectP2PConfig.createProtected(
                networkName: payload.networkName,
                plaintextNetworkSecret: payload.networkSecret,
                label: payload.label,
                peerUrls: payload.peerUrls.isEmpty ? nil : payload.peerUrls,
                useBuiltinPublicPeers: directP2PUseBuiltinPublicPeers,
                routeMode: easyTierRouteMode,
                enabled: true,
                autoStartWithApp: directP2PAutoStart
            )
            settings.directP2P = protectedCfg
            settings.networkMode = .directP2P
            networkMode = .directP2P
            directP2PInviteUriRevealed = false
            try settingsStore.save(settings)
            syncDirectP2PFieldsFromSettings()

            await pushConfigToDaemonIfRunning()
            await startEasyTier(silent: true)
            scheduleEasyTierPostSwitchRefresh()

            directP2PFeedback = "已创建 P2P 网络（\(payload.networkName)），请复制口令或扫码让其他设备加入。"
            directP2PFeedbackIsError = false
            showBanner("已创建 P2P 直连组网并启动 EasyTier。", tone: .ready)
        } catch {
            directP2PFeedback = "创建 P2P 网络失败：\(error.localizedDescription)"
            directP2PFeedbackIsError = true
        }
    }

    public func importDirectP2PInviteUri() async {
        directP2PFeedback = nil
        directP2PFeedbackIsError = false
        let (parsed, parseErr) = DirectP2PInviteUri.tryParse(directP2PImportUriInput)
        guard let payload = parsed else {
            directP2PFeedback = parseErr ?? "组网口令格式无效。"
            directP2PFeedbackIsError = true
            return
        }

        do {
            let useBuiltin = payload.peerUrls.isEmpty ? true : directP2PUseBuiltinPublicPeers
            let protectedCfg = try DirectP2PConfig.createProtected(
                networkName: payload.networkName,
                plaintextNetworkSecret: payload.networkSecret,
                label: payload.label,
                peerUrls: payload.peerUrls.isEmpty ? nil : payload.peerUrls,
                useBuiltinPublicPeers: useBuiltin,
                routeMode: easyTierRouteMode,
                enabled: true,
                autoStartWithApp: directP2PAutoStart
            )
            settings.directP2P = protectedCfg
            settings.networkMode = .directP2P
            networkMode = .directP2P
            directP2PImportUriInput = ""
            directP2PInviteUriRevealed = false
            try settingsStore.save(settings)
            syncDirectP2PFieldsFromSettings()

            await pushConfigToDaemonIfRunning()
            await startEasyTier(silent: true)
            scheduleEasyTierPostSwitchRefresh()

            if let targetHost = payload.targetHost, !targetHost.isEmpty {
                let isSelfTarget = targetHost.deviceKey?.caseInsensitiveCompare(localDeviceKey) == .orderedSame
                if isSelfTarget {
                    directP2PFeedback = "已导入本机所属的组网口令（\(payload.networkName)）。"
                    directP2PFeedbackIsError = false
                    showBanner("已导入 P2P 组网口令。", tone: .ready)
                } else {
                    directP2PFeedback = "已加入网络（\(payload.networkName)），正在查找目标主机「\(targetHost.displayName)」…"
                    directP2PFeedbackIsError = false
                    beginPendingAutoConnect(to: targetHost)
                }
            } else {
                directP2PFeedback = "已导入组网口令（\(payload.networkName)），正在探测同网设备。"
                directP2PFeedbackIsError = false
                showBanner("已导入 P2P 组网口令并启动组网。", tone: .ready)
            }
        } catch {
            directP2PFeedback = "导入组网口令失败：\(error.localizedDescription)"
            directP2PFeedbackIsError = true
        }
    }

    public func pasteAndImportDirectP2PInviteUriFromClipboard() async {
        guard let clip = NSPasteboard.general.string(forType: .string)?.trimmingCharacters(in: .whitespacesAndNewlines),
              !clip.isEmpty else {
            directP2PFeedback = "剪贴板为空，请先复制 remotedesk://p2p/v1/... 组网口令。"
            directP2PFeedbackIsError = true
            return
        }
        directP2PImportUriInput = clip
        await importDirectP2PInviteUri()
    }

    public func importDirectP2PFromQRCodeImageFile() async {
        directP2PFeedback = nil
        directP2PFeedbackIsError = false

        let panel = NSOpenPanel()
        panel.title = "选择组网二维码图片"
        panel.prompt = "识别并导入"
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.canChooseFiles = true
        panel.allowedContentTypes = [.image]

        guard panel.runModal() == .OK, let url = panel.url else {
            return
        }

        guard let decoded = MacDirectP2PQRCodeHelper.decodeQRCode(from: url) else {
            directP2PFeedback = "未在该图片中识别到有效的二维码，请换一张更清晰的二维码图片。"
            directP2PFeedbackIsError = true
            return
        }

        directP2PImportUriInput = decoded
        await importDirectP2PInviteUri()
    }

    public func importDirectP2PFromClipboardImage() async {
        directP2PFeedback = nil
        directP2PFeedbackIsError = false

        guard let image = MacDirectP2PQRCodeHelper.readImageFromPasteboard() else {
            directP2PFeedback = "剪贴板中没有图片，请先截图或复制二维码图片。"
            directP2PFeedbackIsError = true
            return
        }

        guard let decoded = MacDirectP2PQRCodeHelper.decodeQRCode(from: image) else {
            directP2PFeedback = "未在剪贴板图片中识别到二维码，请确认截图包含完整二维码。"
            directP2PFeedbackIsError = true
            return
        }

        directP2PImportUriInput = decoded
        await importDirectP2PInviteUri()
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
        pendingAutoConnectStatusText = "正在等待「\(targetHost.displayName)」上线，探测到后将自动连接…"
        deviceSearchText = ""
        selectedTab = .remote
        rebuildUnifiedDevices()
        showBanner("已加入 P2P 网络，正在查找目标主机「\(targetHost.displayName)」…", tone: .accent)

        pendingAutoConnectTask = Task { @MainActor [weak self] in
            guard let self else { return }
            let maxAttempts = 18
            for attempt in 0..<maxAttempts {
                guard !Task.isCancelled,
                      gen == self.pendingAutoConnectGeneration,
                      self.pendingAutoConnectTarget != nil,
                      self.isDirectP2PMode,
                      !self.pendingAutoConnectTriggered else {
                    return
                }

                await self.refreshEasyTierStatus()
                await self.refreshDirectP2PDiscovery(silent: true)

                guard !Task.isCancelled,
                      gen == self.pendingAutoConnectGeneration,
                      self.pendingAutoConnectTarget != nil,
                      !self.pendingAutoConnectTriggered else {
                    return
                }

                if let matched = self.findBestMatch(for: targetHost, in: self.unifiedDevices),
                   matched.isOnline && !matched.isBusy {
                    self.highlightedTargetDeviceKey = matched.uniqueKey
                    self.selectedDeviceKey = matched.uniqueKey
                    self.pendingAutoConnectTriggered = true
                    self.pendingAutoConnectStatusText = "已探测到「\(matched.displayName)」，正在发起连接…"
                    self.pendingAutoConnectTarget = nil
                    self.pendingAutoConnectTask = nil
                    await self.connectSelectedDevice()
                    self.pendingAutoConnectStatusText = nil
                    return
                }

                // Fast path: try LAN direct reachability if targetHost carries a LAN IPv4.
                if attempt < 3,
                   let lanIp = targetHost.lanIpv4, !lanIp.isEmpty,
                   let authKey = self.activeDirectP2PAuthKey, !authKey.isEmpty {
                    let (ok, info, _) = await self.peerClient.getInfo(
                        targetHost: lanIp,
                        agentPort: AgentIpcConstants.defaultAgentPort,
                        agentAuthKey: authKey,
                        timeoutOverride: 1.5
                    )
                    guard !Task.isCancelled,
                          gen == self.pendingAutoConnectGeneration,
                          self.pendingAutoConnectTarget != nil,
                          !self.pendingAutoConnectTriggered else {
                        return
                    }
                    if ok, let info {
                        let keyMatches = targetHost.deviceKey == nil ||
                            info.deviceKey.isEmpty ||
                            info.deviceKey.caseInsensitiveCompare(targetHost.deviceKey!) == .orderedSame
                        if keyMatches && !info.isBeingControlled && !info.isControllingOther {
                            let resolvedKey = info.deviceKey.isEmpty ? (targetHost.deviceKey ?? lanIp) : info.deviceKey
                            let resolvedHost = info.hostname.isEmpty ? targetHost.displayName : info.hostname
                            let lanDevice = DirectP2PDiscoveredDevice(
                                deviceKey: resolvedKey,
                                displayName: resolvedHost,
                                hostname: resolvedHost,
                                virtualIpv4: lanIp,
                                isOnline: true,
                                isPublicRelay: false,
                                connectionType: EasyTierManager.connectionTypeP2P,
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
                            self.directP2PDevices.removeAll { $0.deviceKey.caseInsensitiveCompare(resolvedKey) == .orderedSame }
                            self.directP2PDevices.insert(lanDevice, at: 0)
                            self.rebuildUnifiedDevices()
                            if let matched = self.findBestMatch(for: targetHost, in: self.unifiedDevices) {
                                self.highlightedTargetDeviceKey = matched.uniqueKey
                                self.selectedDeviceKey = matched.uniqueKey
                                self.pendingAutoConnectTriggered = true
                                self.pendingAutoConnectStatusText = "局域网已探测到「\(matched.displayName)」，正在自动连接…"
                                self.pendingAutoConnectTarget = nil
                                self.pendingAutoConnectTask = nil
                                await self.connectSelectedDevice()
                                self.pendingAutoConnectStatusText = nil
                                return
                            }
                        }
                    }
                }

                try? await Task.sleep(nanoseconds: 2_000_000_000)
            }

            if gen == self.pendingAutoConnectGeneration && self.pendingAutoConnectTarget != nil {
                self.pendingAutoConnectTarget = nil
                self.pendingAutoConnectStatusText = nil
                self.pendingAutoConnectTask = nil
                self.showBanner("暂未探测到「\(targetHost.displayName)」在线，请确认对方已启动 RemoteDesk 后在列表点击连接。", tone: .warning)
            }
        }
    }

    public func resetDirectP2PKeys() async {
        directP2PFeedback = nil
        directP2PFeedbackIsError = false
        cancelPendingAutoConnect()
        do {
            let current = settings.directP2P
            let payload = try DirectP2PInviteUri.generate(
                label: current?.label,
                peerUrls: current?.peerUrls
            )
            let protectedCfg = try DirectP2PConfig.createProtected(
                networkName: payload.networkName,
                plaintextNetworkSecret: payload.networkSecret,
                label: payload.label,
                peerUrls: payload.peerUrls.isEmpty ? nil : payload.peerUrls,
                useBuiltinPublicPeers: current?.useBuiltinPublicPeers ?? true,
                routeMode: current?.routeMode ?? easyTierRouteMode,
                enabled: true,
                autoStartWithApp: current?.autoStartWithApp ?? true
            )
            settings.directP2P = protectedCfg
            settings.networkMode = .directP2P
            networkMode = .directP2P
            directP2PInviteUriRevealed = false
            try settingsStore.save(settings)
            syncDirectP2PFieldsFromSettings()

            await pushConfigToDaemonIfRunning()
            await startEasyTier(silent: true)
            scheduleEasyTierPostSwitchRefresh()

            directP2PFeedback = "已重置组网口令（新网络：\(payload.networkName)），旧口令已失效，请重新同步到其他设备。"
            directP2PFeedbackIsError = false
            showBanner("已重置 P2P 组网口令，旧设备需重新加入。", tone: .warning)
        } catch {
            directP2PFeedback = "重置 P2P 口令失败：\(error.localizedDescription)"
            directP2PFeedbackIsError = true
        }
    }

    public func saveDirectP2PAdvancedParams() async {
        directP2PFeedback = nil
        directP2PFeedbackIsError = false
        let trimmedName = directP2PNetworkNameInput.trimmingCharacters(in: .whitespacesAndNewlines)
        let trimmedSecret = directP2PNetworkSecretInput.trimmingCharacters(in: .whitespacesAndNewlines)
        let trimmedLabel = directP2PLabelInput.trimmingCharacters(in: .whitespacesAndNewlines)

        let (valid, validationErr) = DirectP2PInviteUri.tryValidateStrength(
            networkName: trimmedName,
            networkSecret: trimmedSecret
        )
        guard valid else {
            directP2PFeedback = validationErr ?? "组网名称或密钥强度不足。"
            directP2PFeedbackIsError = true
            return
        }

        do {
            let protectedCfg = try DirectP2PConfig.createProtected(
                networkName: trimmedName,
                plaintextNetworkSecret: trimmedSecret,
                label: trimmedLabel.isEmpty ? nil : trimmedLabel,
                peerUrls: settings.directP2P?.peerUrls,
                useBuiltinPublicPeers: directP2PUseBuiltinPublicPeers,
                routeMode: easyTierRouteMode,
                enabled: true,
                autoStartWithApp: directP2PAutoStart
            )
            settings.directP2P = protectedCfg
            settings.networkMode = .directP2P
            networkMode = .directP2P
            try settingsStore.save(settings)
            syncDirectP2PFieldsFromSettings()

            await pushConfigToDaemonIfRunning()
            if easyTierStatus.running || daemonStatus?.serviceRunning == true {
                await startEasyTier(silent: true)
                scheduleEasyTierPostSwitchRefresh()
            }

            directP2PFeedback = "已保存高级设置并更新组网配置。"
            directP2PFeedbackIsError = false
            showBanner("已保存 P2P 高级设置。", tone: .ready)
        } catch {
            directP2PFeedback = "保存失败：\(error.localizedDescription)"
            directP2PFeedbackIsError = true
        }
    }

    public func copyDirectP2PInviteUri() {
        guard let plainUri = directP2PInviteUriPlain, !plainUri.isEmpty else {
            showBanner("请先创建或导入 P2P 组网口令。", tone: .warning)
            return
        }
        copyToPasteboard(plainUri)
        showBanner("已复制完整组网口令，请仅在本人设备间使用。", tone: .ready)
    }

    public func addDirectP2PCustomPeer() async {
        publicRelayFeedback = nil
        let raw = directP2PCustomPeerInput.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !raw.isEmpty else { return }
        do {
            let validated = try EasyTierConfig.validatePeerUrl(raw)
            var d2p = settings.directP2P ?? DirectP2PConfig()
            var peers = d2p.peerUrls ?? []
            if !peers.contains(where: { $0.caseInsensitiveCompare(validated) == .orderedSame }) {
                peers.append(validated)
            }
            d2p.peerUrls = peers
            settings.directP2P = d2p
            directP2PCustomPeerInput = ""
            try settingsStore.save(settings)
            if isDirectP2PMode {
                await pushConfigToDaemonIfRunning()
                scheduleEasyTierPostSwitchRefresh()
            }
            publicRelayFeedback = "已添加自定义引导节点：\(validated)"
        } catch {
            publicRelayFeedback = "节点地址无效：\(error.localizedDescription)"
        }
    }

    public func removeDirectP2PCustomPeer(_ url: String) async {
        guard var d2p = settings.directP2P else { return }
        var peers = d2p.peerUrls ?? []
        peers.removeAll { $0.caseInsensitiveCompare(url) == .orderedSame }
        d2p.peerUrls = peers.isEmpty ? nil : peers
        settings.directP2P = d2p
        persistSettingsQuietly()
        if isDirectP2PMode {
            await pushConfigToDaemonIfRunning()
            scheduleEasyTierPostSwitchRefresh()
        }
        publicRelayFeedback = "已移除自定义引导节点：\(url)"
    }

    public func toggleDirectP2PBuiltinPublicPeers(_ enabled: Bool) async {
        directP2PUseBuiltinPublicPeers = enabled
        var d2p = settings.directP2P ?? DirectP2PConfig()
        d2p.useBuiltinPublicPeers = enabled
        settings.directP2P = d2p
        persistSettingsQuietly()
        if isDirectP2PMode && isDirectP2PConfigured {
            await pushConfigToDaemonIfRunning()
            scheduleEasyTierPostSwitchRefresh()
        }
    }

    public func toggleDirectP2PAutoStart(_ enabled: Bool) async {
        directP2PAutoStart = enabled
        var d2p = settings.directP2P ?? DirectP2PConfig()
        d2p.autoStartWithApp = enabled
        settings.directP2P = d2p
        persistSettingsQuietly()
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
            publicRelayFeedback = "已更新公共节点清单（共 \(result.peers.count) 个节点）。"
            if isDirectP2PMode && isDirectP2PConfigured {
                await pushConfigToDaemonIfRunning()
                scheduleEasyTierPostSwitchRefresh()
            }
        } else {
            publicRelayFeedback = result.errorMessage ?? "刷新失败，已继续使用内置公共节点。"
        }
    }

    public func refreshDirectP2PNow() async {
        await refreshEasyTierStatus()
        await refreshDirectP2PDiscovery(silent: false)
    }

    public func refreshDirectP2PDiscovery(silent: Bool = true) async {
        guard isDirectP2PMode else { return }
        guard !isDiscoveringDirectP2P else { return }
        guard let authKey = activeDirectP2PAuthKey, !authKey.isEmpty else {
            let seeded = DirectP2PPeerDiscovery.mergeDiscoveryResults(
                onlineProbes: [],
                existingCachedDevices: settings.directP2PCachedDevices,
                deviceAliases: settings.deviceAliases,
                localDeviceKey: localDeviceKey,
                usingPublicRelay: directP2PUsesPublicRelays
            )
            directP2PDevices = seeded.devices
            rebuildUnifiedDevices()
            return
        }

        isDiscoveringDirectP2P = true
        defer { isDiscoveringDirectP2P = false }

        let result = await DirectP2PPeerDiscovery.discover(
            easyTierPeers: easyTierStatus.peers,
            agentAuthKey: authKey,
            existingCachedDevices: settings.directP2PCachedDevices,
            peerClient: peerClient,
            deviceAliases: settings.deviceAliases,
            localDeviceKey: localDeviceKey,
            localVirtualIpv4: effectiveLocalVirtualIpv4,
            localHostName: localNetworkInfo.hostName,
            usingPublicRelay: directP2PUsesPublicRelays
        )

        directP2PDevices = result.devices
        if settings.directP2PCachedDevices != result.updatedCache {
            settings.directP2PCachedDevices = result.updatedCache
            persistSettingsQuietly()
        }
        rebuildUnifiedDevices()
        rebuildEasyTierPeerRows()

        if !silent {
            showBanner(
                "P2P 节点探测完成：\(result.onlineDeviceCount) 台在线，\(result.offlineCachedCount) 台离线缓存。",
                tone: result.onlineDeviceCount > 0 ? .ready : .neutral
            )
        }
    }

    public func jumpToHostSecuritySettings(section: HostScrollSection) {
        selectedTab = .host
        hostHighlightSection = section
    }

    // MARK: - Host Control Actions

    public func openPrivacySettings(_ pane: String) {
        if pane == "Privacy_ScreenCapture" {
            _ = CGRequestScreenCaptureAccess()
        }
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?\(pane)") {
            NSWorkspace.shared.open(url)
        }
    }

    public func toggleHostMode(_ enabled: Bool) async {
        guard !isHostModeBusy else { return }
        guard enabled != settings.hostModeEnabled || enabled != hostModeEnabled else { return }
        isHostModeBusy = true
        defer { isHostModeBusy = false }

        hostModeEnabled = enabled
        settings.hostModeEnabled = enabled
        persistSettingsQuietly()
        await pushConfigToDaemonIfRunning()
        if daemonStatus?.serviceRunning == true {
            let res = enabled ? await agentIpc.startSunshine() : await agentIpc.stopSunshine()
            if let s = res.status { daemonStatus = s }
            await refreshDaemonAndHostStatus()
            showBanner(enabled ? "已开启允许本机被控。" : "已关闭本机被控模式。", tone: enabled ? .ready : .neutral)
        } else {
            if enabled {
                await startSunshine()
            } else {
                await stopSunshine()
            }
        }
    }

    public func startSunshine() async {
        guard !isSunshineActionBusy else { return }
        isSunshineActionBusy = true
        defer { isSunshineActionBusy = false }

        if daemonStatus?.serviceRunning == true {
            let res = await agentIpc.startSunshine()
            if let s = res.status { daemonStatus = s }
            await refreshDaemonAndHostStatus()
            showBanner(res.ok ? "Sunshine 宿主服务已启动。" : (res.error ?? "启动 Sunshine 失败。"), tone: res.ok ? .ready : .warning)
            return
        }
        let alreadyRunning = await Task.detached { SunshineManager.isSunshineRunning() }.value
        if alreadyRunning {
            sunshineRunning = true
            showBanner("Sunshine 宿主已在运行中，已复用当前实例。", tone: .ready)
            return
        }
        guard let exe = sunshineExecutablePath else {
            showBanner("尚未安装 Sunshine，请前往「引擎与设置」安装或指定路径。", tone: .warning)
            return
        }
        do {
            _ = try SunshineManager.startSunshineHost(sunshineExecutable: exe)
            try? await Task.sleep(nanoseconds: 400_000_000)
            await refreshDaemonAndHostStatus()
            showBanner("已启动本地 Sunshine 宿主。", tone: .ready)
        } catch {
            showBanner("启动 Sunshine 失败：\(error.localizedDescription)", tone: .danger)
        }
    }

    public func stopSunshine() async {
        guard !isSunshineActionBusy else { return }
        isSunshineActionBusy = true
        defer { isSunshineActionBusy = false }

        if daemonStatus?.serviceRunning == true {
            let res = await agentIpc.stopSunshine()
            if let s = res.status { daemonStatus = s }
            await refreshDaemonAndHostStatus()
            showBanner(res.ok ? "已停止 Sunshine 宿主服务。" : (res.error ?? "停止 Sunshine 失败。"), tone: res.ok ? .neutral : .warning)
            return
        }
        _ = await Task.detached { SunshineManager.stopSunshineHost() }.value
        await refreshDaemonAndHostStatus()
        showBanner("已停止本地 Sunshine 进程。", tone: .neutral)
    }

    public func openSunshineWebUI() {
        if let url = URL(string: SunshineManager.webUiUrl) {
            NSWorkspace.shared.open(url)
        }
    }

    public func copySunshineCredentials() async {
        if let creds = await agentIpc.tryGetSunshineCredentials() {
            copyToPasteboard(creds.password)
            showBanner("已复制 Sunshine 托管面板密码（用户名：\(creds.username)）。", tone: .ready)
        } else {
            showBanner("后台守护服务未运行或尚未托管 Sunshine 凭据，请在启用守护服务后重试。", tone: .warning)
        }
    }

    public func resetHostSessionLocks() async {
        if daemonStatus?.serviceRunning == true {
            let ok = await agentIpc.tryResetSessionLocks()
            await refreshDaemonAndHostStatus()
            if isLoggedIn {
                await performCloudCheckin(silent: true)
            }
            showBanner(
                ok ? "已强制重置本机远控状态，并恢复显示器原分辨率与防窥屏。" : "重置本机远控状态失败，请检查后台守护服务。",
                tone: ok ? .ready : .warning
            )
        } else {
            await updateLocalControllingStateSerialized(isControlling: false, sessionId: nil)
            showBanner("后台守护服务未运行；如同步列表仍显示占用，将在 45 秒租约到期后自动恢复空闲。", tone: .neutral)
        }
    }

    public func toggleHostSecurityPin(_ required: Bool) async {
        securityPinRequired = required
        settings.securityPinRequired = required
        persistSettingsQuietly()
        if !required {
            if daemonStatus?.serviceRunning == true {
                _ = await agentIpc.setSecurityPin(required: false, newPin: nil)
            }
            showBanner("已关闭本机独立安全密码验证。", tone: .neutral)
        } else if settings.securityPinHash == nil {
            showBanner("请在下方设置 4 位及以上独立安全密码并点击保存。", tone: .accent)
        } else if daemonStatus?.serviceRunning == true {
            _ = await agentIpc.setSecurityPin(required: true, newPin: nil)
        }
    }

    public func saveHostSecurityPin() async {
        let pin = hostSecurityPinInput
        do {
            let (salt, hash) = try SecurityPinHasher.hashPin(pin)
            settings.securityPinRequired = true
            settings.securityPinSalt = salt
            settings.securityPinHash = hash
            securityPinRequired = true
            try settingsStore.save(settings)
            if daemonStatus?.serviceRunning == true {
                let res = await agentIpc.setSecurityPin(required: true, newPin: pin)
                if let s = res.status { daemonStatus = s }
            }
            hostSecurityPinInput = ""
            showBanner("本机独立安全密码已加密保存。", tone: .ready)
        } catch {
            showBanner("保存安全密码失败：\(error.localizedDescription)", tone: .danger)
        }
    }

    public func submitHostQuickPin() async {
        let pin = hostQuickPinInput.trimmingCharacters(in: .whitespacesAndNewlines)
        guard pin.count == 4, pin.allSatisfy({ $0.isNumber }) else {
            showBanner("请输入 4 位数字配对 PIN 码。", tone: .warning)
            return
        }
        if daemonStatus?.serviceRunning == true {
            let (ok, message) = await agentIpc.submitLocalPin(pin: pin, clientName: "LAN-Client")
            if ok { hostQuickPinInput = "" }
            showBanner(message, tone: ok ? .ready : .warning)
        } else {
            showBanner("后台守护服务未运行，请启动守护服务或在 Sunshine WebUI 中输入 PIN 码。", tone: .warning)
        }
    }

    public func beginLocalHostRename() {
        localHostRenameInput = localDisplayName
        isRenamingLocalHost = true
    }

    public func confirmLocalHostRename() async {
        do {
            let name = try DeviceIdentityHelper.normalizeDeviceName(localHostRenameInput)
            settings.localDeviceName = name
            try settingsStore.save(settings)
            isRenamingLocalHost = false
            await pushConfigToDaemonIfRunning()
            if isLoggedIn {
                await performCloudCheckin(silent: true)
            }
            showBanner("本机显示名称已更新为「\(name)」。", tone: .ready)
        } catch {
            showBanner(error.localizedDescription, tone: .warning)
        }
    }

    public func startOrStopDaemonService(installIfNeeded: Bool = false) async {
        if isDaemonActionBusy { return }
        isDaemonActionBusy = true
        defer { isDaemonActionBusy = false }

        if daemonStatus?.serviceRunning == true && !installIfNeeded {
            let stopped = await agentIpc.tryRequestServiceStop()
            try? await Task.sleep(nanoseconds: 500_000_000)
            await refreshDaemonAndHostStatus()
            showBanner(stopped ? "已向后台守护服务发送停止指令。" : "停止守护服务失败，请检查系统服务权限。", tone: stopped ? .neutral : .warning)
            return
        }

        guard let agentBinary = Self.locateAgentExecutable() else {
            showBanner("未找到 remotedesk-agent 可执行文件，请先编译或安装完整 macOS 应用包。", tone: .warning)
            return
        }

        if installIfNeeded {
            // Invoke `remotedesk-agent service install` to install LaunchDaemon + Aqua LaunchAgent
            let result = await Task.detached { () -> (Int32, String) in
                let proc = Process()
                proc.executableURL = URL(fileURLWithPath: agentBinary)
                proc.arguments = ["service", "install"]
                let pipe = Pipe()
                proc.standardOutput = pipe
                proc.standardError = pipe
                do {
                    try proc.run()
                    proc.waitUntilExit()
                    let out = String(data: pipe.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8) ?? ""
                    return (proc.terminationStatus, out.trimmingCharacters(in: .whitespacesAndNewlines))
                } catch {
                    return (-1, error.localizedDescription)
                }
            }.value
            try? await Task.sleep(nanoseconds: 600_000_000)
            await refreshDaemonAndHostStatus()
            if result.0 == 0 {
                await pushConfigToDaemonIfRunning()
                showBanner(result.1.isEmpty ? "已安装并启动 remotedesk-agent 后台守护服务。" : result.1, tone: .ready)
            } else {
                showBanner("安装后台服务返回提示：\(result.1.isEmpty ? "退出码 \(result.0)" : result.1)", tone: .warning)
            }
        } else {
            // Launch user-level background daemon process directly
            do {
                let proc = Process()
                proc.executableURL = URL(fileURLWithPath: agentBinary)
                proc.arguments = ["--daemon"]
                proc.standardOutput = FileHandle.nullDevice
                proc.standardError = FileHandle.nullDevice
                try proc.run()
                try? await Task.sleep(nanoseconds: 700_000_000)
                await refreshDaemonAndHostStatus()
                await pushConfigToDaemonIfRunning()
                showBanner(daemonStatus?.serviceRunning == true ? "后台守护服务已启动。" : "已拉起守护服务，正在等待 IPC 就绪…", tone: .ready)
            } catch {
                showBanner("启动 remotedesk-agent 失败：\(error.localizedDescription)", tone: .danger)
            }
        }
    }

    // MARK: - Local Privacy Background Actions

    public func refreshPrivacyBackground() async {
        let userStore = PrivacyBackgroundStore(directory: AgentIpcConstants.getUserApplicationSupportDirectory())
        let systemStore = PrivacyBackgroundStore(directory: AgentIpcConstants.getSystemApplicationSupportDirectory())

        var info: AgentPrivacyBackgroundInfoDto?
        if daemonStatus?.serviceRunning == true {
            info = await agentIpc.getPrivacyBackground()
        }

        if info == nil {
            let userInfo = userStore.getInfo()
            if userInfo.hasBackground {
                info = userInfo
            } else {
                let sysInfo = systemStore.getInfo()
                info = sysInfo.hasBackground ? sysInfo : userInfo
            }
        }

        let resolved = info ?? AgentPrivacyBackgroundInfoDto(supported: true, hasBackground: false)
        privacyBackgroundInfo = resolved
        privacyBackgroundFitMode = PrivacyBackgroundStore.normalizeFitMode(resolved.fitMode)

        if resolved.hasBackground {
            let previewURL: URL?
            if let userURL = userStore.storedImageURL(),
               resolved.sha256 == nil || userStore.getInfo().sha256 == resolved.sha256 {
                previewURL = userURL
            } else if let sysURL = systemStore.storedImageURL() {
                previewURL = sysURL
            } else {
                previewURL = userStore.storedImageURL()
            }

            if let previewURL, let img = NSImage(contentsOf: previewURL) {
                privacyBackgroundPreviewImage = img
            } else {
                privacyBackgroundPreviewImage = nil
            }
        } else {
            privacyBackgroundPreviewImage = nil
        }

        await refreshPrivacyThemeAndSecurity()
    }

    public func refreshPrivacyThemeAndSecurity() async {
        let userStore = PrivacyBackgroundStore(directory: AgentIpcConstants.getUserApplicationSupportDirectory())
        let systemStore = PrivacyBackgroundStore(directory: AgentIpcConstants.getSystemApplicationSupportDirectory())

        var theme: PrivacyThemeConfigDto?
        var security: PrivacySecuritySettingsDto?
        if daemonStatus?.serviceRunning == true {
            theme = await agentIpc.getPrivacyTheme()
            security = await agentIpc.getPrivacySecurity()
        }

        if theme == nil {
            if userStore.tryLoadExplicitBackdropConfig() != nil {
                theme = userStore.getThemeConfigDto(supported: true)
            } else if systemStore.tryLoadExplicitBackdropConfig() != nil {
                theme = systemStore.getThemeConfigDto(supported: true)
            } else {
                theme = userStore.getThemeConfigDto(supported: true)
            }
        }
        if security == nil {
            if userStore.tryLoadExplicitBackdropConfig() != nil {
                security = userStore.getSecuritySettingsDto(supported: true)
            } else if systemStore.tryLoadExplicitBackdropConfig() != nil {
                security = systemStore.getSecuritySettingsDto(supported: true)
            } else {
                security = userStore.getSecuritySettingsDto(supported: true)
            }
        }

        let resolvedTheme = theme ?? PrivacyThemeConfigDto(supported: true)
        privacyThemeConfig = resolvedTheme
        privacyThemeModeDraft = resolvedTheme.mode
        privacyThemeIdDraft = PrivacyThemeIds.normalizeThemeIdOrDefault(resolvedTheme.themeId)
        privacyThemeSubModeDraft = resolvedTheme.subMode ?? PrivacyThemeIds.defaultSubMode(for: privacyThemeIdDraft)
        privacyThemeTitleDraft = resolvedTheme.title ?? ""
        privacyThemeSubtitleDraft = resolvedTheme.subtitle ?? ""
        privacyThemeCountdownMinutesDraft = resolvedTheme.countdownMinutes

        privacySecuritySettings = security ?? PrivacySecuritySettingsDto(supported: true)
    }

    public func selectLocalPrivacyThemeId(_ themeId: String) {
        let normalized = PrivacyThemeIds.normalizeThemeIdOrDefault(themeId)
        privacyThemeIdDraft = normalized
        privacyThemeSubModeDraft = PrivacyThemeIds.defaultSubMode(for: normalized)
        privacyThemeModeDraft = .builtInTheme
    }

    public func selectLocalPrivacyBackdropMode(_ mode: PrivacyBackdropMode) async {
        privacyThemeModeDraft = mode
        await saveLocalPrivacyTheme(resetCountdown: false)
    }

    public func saveLocalPrivacyTheme(resetCountdown: Bool = false) async {
        guard !isPrivacyThemeBusy else { return }
        isPrivacyThemeBusy = true
        defer { isPrivacyThemeBusy = false }

        let req = PrivacyThemeUpdateRequestDto(
            mode: privacyThemeModeDraft,
            themeId: privacyThemeIdDraft,
            title: privacyThemeTitleDraft,
            subtitle: privacyThemeSubtitleDraft,
            countdownMinutes: privacyThemeCountdownMinutesDraft,
            subMode: privacyThemeSubModeDraft,
            resetCountdown: resetCountdown
        )

        let res: PrivacyThemeResultDto
        if daemonStatus?.serviceRunning == true {
            res = await agentIpc.setPrivacyTheme(req)
        } else {
            let userStore = PrivacyBackgroundStore(directory: AgentIpcConstants.getUserApplicationSupportDirectory())
            res = userStore.updateThemeConfig(req)
        }

        if res.ok, let theme = res.theme {
            privacyThemeConfig = theme
            privacyThemeModeDraft = theme.mode
            privacyThemeIdDraft = PrivacyThemeIds.normalizeThemeIdOrDefault(theme.themeId)
            privacyThemeSubModeDraft = theme.subMode ?? PrivacyThemeIds.defaultSubMode(for: privacyThemeIdDraft)
            privacyThemeTitleDraft = theme.title ?? ""
            privacyThemeSubtitleDraft = theme.subtitle ?? ""
            privacyThemeCountdownMinutesDraft = theme.countdownMinutes
            showBanner(res.message ?? "已保存防窥伪装配置。", tone: .ready)
        } else if res.ok {
            await refreshPrivacyThemeAndSecurity()
            showBanner(res.message ?? "已保存防窥伪装配置。", tone: .ready)
        } else {
            showBanner(res.message ?? "保存防窥伪装配置失败。", tone: .danger)
        }
    }

    public func updateLocalPrivacySecurity(
        autoLockOnForceDismiss: Bool? = nil,
        intrusionAlertEnabled: Bool? = nil
    ) async {
        guard !isPrivacySecurityBusy else { return }
        isPrivacySecurityBusy = true
        defer { isPrivacySecurityBusy = false }

        let req = PrivacySecurityUpdateRequestDto(
            autoLockOnForceDismiss: autoLockOnForceDismiss,
            intrusionAlertEnabled: intrusionAlertEnabled
        )

        let res: PrivacySecurityResultDto
        if daemonStatus?.serviceRunning == true {
            res = await agentIpc.setPrivacySecurity(req)
        } else {
            let userStore = PrivacyBackgroundStore(directory: AgentIpcConstants.getUserApplicationSupportDirectory())
            res = userStore.updateSecuritySettings(req)
        }

        if res.ok, let updated = res.settings {
            privacySecuritySettings = updated
            showBanner(res.message ?? "已保存防窥入侵防护设置。", tone: .ready)
        } else if res.ok {
            await refreshPrivacyThemeAndSecurity()
            showBanner(res.message ?? "已保存防窥入侵防护设置。", tone: .ready)
        } else {
            showBanner(res.message ?? "保存防窥入侵防护设置失败。", tone: .danger)
        }
    }

    public func chooseAndUploadLocalPrivacyBackground() {
        guard !isPrivacyBackgroundBusy else { return }
        let panel = NSOpenPanel()
        panel.title = "选择防窥背景图片或 GIF 动图（≤ 20 MB）"
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        var types: [UTType] = [.png, .jpeg, .bmp, .gif]
        if let webpType = UTType(filenameExtension: "webp") {
            types.append(webpType)
        }
        panel.allowedContentTypes = types

        guard panel.runModal() == .OK, let fileURL = panel.url else { return }
        Task { await uploadLocalPrivacyBackground(fileURL: fileURL) }
    }

    public func uploadLocalPrivacyBackground(fileURL: URL) async {
        guard !isPrivacyBackgroundBusy else { return }
        isPrivacyBackgroundBusy = true
        defer { isPrivacyBackgroundBusy = false }

        let fitMode = PrivacyBackgroundStore.normalizeFitMode(privacyBackgroundFitMode)
        let fm = FileManager.default
        guard fm.fileExists(atPath: fileURL.path) else {
            showBanner("找不到选中的图片文件。", tone: .warning)
            return
        }

        do {
            let attrs = try fm.attributesOfItem(atPath: fileURL.path)
            let size = (attrs[.size] as? NSNumber)?.int64Value ?? 0
            if size <= 0 {
                showBanner("选中的图片文件为空。", tone: .warning)
                return
            }
            if size > PrivacyBackgroundStore.maxFileSizeBytes {
                showBanner("防窥背景文件不能超过 20 MB。", tone: .warning)
                return
            }
            let data = try Data(contentsOf: fileURL)
            guard PrivacyBackgroundStore.detectFormat(data: data) != nil else {
                showBanner("仅支持 PNG、JPEG、BMP、WebP 或 GIF 格式的图片/动图。", tone: .warning)
                return
            }

            let sha = CryptoHexHelpers.sha256Hex(data)
            let fileName = fileURL.lastPathComponent

            let res: AgentPrivacyBackgroundResultDto
            if daemonStatus?.serviceRunning == true {
                res = await agentIpc.setPrivacyBackground(
                    filePath: fileURL.path,
                    fileName: fileName,
                    fitMode: fitMode,
                    sha256: sha
                )
            } else {
                let userStore = PrivacyBackgroundStore(directory: AgentIpcConstants.getUserApplicationSupportDirectory())
                res = userStore.save(fileName: fileName, data: data, declaredSha256: sha, fitMode: fitMode).result
            }

            if res.ok {
                privacyBackgroundPreviewImage = NSImage(data: data)
                privacyBackgroundFitMode = PrivacyBackgroundStore.normalizeFitMode(res.fitMode)
                privacyBackgroundInfo = AgentPrivacyBackgroundInfoDto(
                    supported: true,
                    hasBackground: res.hasBackground,
                    fileName: res.fileName,
                    mimeType: res.mimeType,
                    fitMode: res.fitMode,
                    sizeBytes: res.sizeBytes,
                    sha256: res.sha256,
                    isAnimated: res.isAnimated
                )
                await refreshPrivacyThemeAndSecurity()
                showBanner(res.message ?? "已保存防窥背景图片。", tone: .ready)
            } else {
                showBanner(res.message ?? "保存防窥背景失败。", tone: .danger)
            }
        } catch {
            showBanner("读取防窥背景失败：\(error.localizedDescription)", tone: .danger)
        }
    }

    public func updateLocalPrivacyBackgroundFitMode(_ newFitMode: String) async {
        let normalized = PrivacyBackgroundStore.normalizeFitMode(newFitMode)
        privacyBackgroundFitMode = normalized
        guard privacyBackgroundInfo.hasBackground, !isPrivacyBackgroundBusy else { return }

        isPrivacyBackgroundBusy = true
        defer { isPrivacyBackgroundBusy = false }

        let res: AgentPrivacyBackgroundResultDto
        if daemonStatus?.serviceRunning == true {
            res = await agentIpc.setPrivacyBackground(
                filePath: "",
                fileName: "",
                fitMode: normalized,
                sha256: nil
            )
        } else {
            let userStore = PrivacyBackgroundStore(directory: AgentIpcConstants.getUserApplicationSupportDirectory())
            res = userStore.updateFitMode(normalized)
        }

        if res.ok {
            privacyBackgroundFitMode = PrivacyBackgroundStore.normalizeFitMode(res.fitMode)
            privacyBackgroundInfo.fitMode = privacyBackgroundFitMode
            showBanner("防窥背景填充模式已切换为「\(normalized == "contain" ? "完整居中" : "铺满裁剪")」。", tone: .ready)
        } else {
            showBanner(res.message ?? "切换填充模式失败。", tone: .warning)
        }
    }

    public func clearLocalPrivacyBackground() async {
        guard !isPrivacyBackgroundBusy else { return }
        isPrivacyBackgroundBusy = true
        defer { isPrivacyBackgroundBusy = false }

        let userStore = PrivacyBackgroundStore(directory: AgentIpcConstants.getUserApplicationSupportDirectory())
        let res: AgentPrivacyBackgroundResultDto
        if daemonStatus?.serviceRunning == true {
            res = await agentIpc.clearPrivacyBackground()
            _ = userStore.clear()
        } else {
            res = userStore.clear()
        }

        if res.ok {
            privacyBackgroundPreviewImage = nil
            privacyBackgroundInfo = AgentPrivacyBackgroundInfoDto(
                supported: true,
                hasBackground: false,
                fitMode: privacyBackgroundFitMode
            )
            await refreshPrivacyThemeAndSecurity()
            showBanner(res.message ?? "已恢复默认纯黑防窥背景。", tone: .neutral)
        } else {
            showBanner(res.message ?? "清除防窥背景失败。", tone: .warning)
        }
    }

    // MARK: - Engines & Settings Actions

    public func installEngineFromGitHub(_ kind: EngineKind) async {
        engineProgress[kind] = EngineCardProgressState(isInstalling: true, stage: "正在准备下载…", percentage: nil)
        let mirror = settings.downloadMirrorPrefix
        do {
            let status = try await engineManager.installFromGitHub(kind, mirrorPrefix: mirror) { [weak self] prog in
                Task { @MainActor [weak self] in
                    self?.engineProgress[kind] = EngineCardProgressState(
                        isInstalling: true,
                        stage: prog.stage,
                        percentage: prog.percentage
                    )
                }
            }
            engineProgress[kind] = EngineCardProgressState(isInstalling: false, stage: "", percentage: nil)
            applyEngineStatus(status)
            await pushConfigToDaemonIfRunning()
            showBanner("\(status.descriptor.displayName) 安装完成！", tone: .ready)
        } catch {
            engineProgress[kind] = EngineCardProgressState(isInstalling: false, stage: "", percentage: nil)
            showBanner("安装失败：\(error.localizedDescription)", tone: .danger)
        }
    }

    public func importEngineFromLocalFile(_ kind: EngineKind) {
        let panel = NSOpenPanel()
        panel.title = "选择本地 \(kind.rawValue) 安装包或可执行文件"
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let url = panel.url else { return }

        Task {
            engineProgress[kind] = EngineCardProgressState(isInstalling: true, stage: "正在导入本地包…", percentage: 10)
            do {
                let status = try await engineManager.installFromLocalFile(kind, localURL: url) { [weak self] prog in
                    Task { @MainActor [weak self] in
                        self?.engineProgress[kind] = EngineCardProgressState(
                            isInstalling: true,
                            stage: prog.stage,
                            percentage: prog.percentage
                        )
                    }
                }
                engineProgress[kind] = EngineCardProgressState(isInstalling: false, stage: "", percentage: nil)
                applyEngineStatus(status)
                await pushConfigToDaemonIfRunning()
                showBanner("\(status.descriptor.displayName) 本地导入成功！", tone: .ready)
            } catch {
                engineProgress[kind] = EngineCardProgressState(isInstalling: false, stage: "", percentage: nil)
                showBanner("导入失败：\(error.localizedDescription)", tone: .danger)
            }
        }
    }

    public func selectCustomEngineExecutable(_ kind: EngineKind) {
        let panel = NSOpenPanel()
        panel.title = "指定 \(kind.rawValue) 可执行文件路径"
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let url = panel.url else { return }

        switch kind {
        case .sunshine:
            settings.sunshinePath = url.path
        case .easyTier:
            settings.easyTierPath = url.path
        }
        persistSettingsQuietly()
        rescanAllEngines()
        Task { await pushConfigToDaemonIfRunning() }
        showBanner("已指定 \(kind.rawValue) 路径：\(url.path)", tone: .ready)
    }

    public func uninstallManagedEngine(_ kind: EngineKind) {
        do {
            try engineManager.uninstallManaged(kind)
            rescanAllEngines()
            showBanner("已卸载托管版 \(kind.rawValue)。", tone: .neutral)
        } catch {
            showBanner("卸载失败：\(error.localizedDescription)", tone: .danger)
        }
    }

    public func openEngineReleases(_ kind: EngineKind) {
        let desc = EngineCatalog.get(kind)
        if let url = URL(string: desc.releasesPageUrl) {
            NSWorkspace.shared.open(url)
        }
    }

    public func updateSessionPreferences(autoMatch: Bool, autoClipboard: Bool) {
        settings.autoMatchResolution = autoMatch
        settings.autoSyncClipboard = autoClipboard
        persistSettingsQuietly()
    }

    public func updateReplayPreferences(
        enabled: Bool,
        durationSeconds: Int,
        maxMemoryMb: Int,
        screenshotCopyToClipboard: Bool
    ) {
        settings.replayBufferEnabled = enabled
        settings.replayDurationSeconds = AppSettings.normalizeReplayDurationSeconds(durationSeconds)
        settings.replayMaxMemoryMb = AppSettings.normalizeReplayMaxMemoryMb(maxMemoryMb)
        settings.screenshotCopyToClipboard = screenshotCopyToClipboard
        persistSettingsQuietly()
    }

    public func saveMirrorPrefix() {
        let trimmed = mirrorPrefixInput.trimmingCharacters(in: .whitespacesAndNewlines)
        if !trimmed.isEmpty {
            let probe = "https://github.com/test/repo/releases/download/v1/file.zip"
            if EngineCatalog.applyMirror(probe, mirrorPrefix: trimmed) == probe {
                mirrorFeedback = "镜像前缀无效：必须为合法 HTTPS 地址（例如 https://gh-proxy.com/）。"
                return
            }
        }
        settings.downloadMirrorPrefix = trimmed.isEmpty ? nil : trimmed
        persistSettingsQuietly()
        mirrorFeedback = trimmed.isEmpty ? "已清空下载加速镜像，使用直连 GitHub。" : "已保存 GitHub 加速镜像前缀。"
    }

    public func clearMirrorPrefix() {
        mirrorPrefixInput = ""
        settings.downloadMirrorPrefix = nil
        persistSettingsQuietly()
        mirrorFeedback = "已恢复直连 GitHub 下载。"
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

    public func setAutoCheckUpdates(_ enabled: Bool) {
        settings.autoCheckUpdates = enabled
        persistSettingsQuietly()
        if !enabled {
            pendingDeferredUpdateRelease = nil
            hasPendingDeferredUpdate = false
            updateCheckTimer?.invalidate()
            updateCheckTimer = nil
            startupUpdateCheckTask?.cancel()
            startupUpdateCheckTask = nil
        } else {
            ensurePeriodicUpdateTimerRunning()
        }
    }

    public func clearIgnoredUpdateVersion() {
        settings.ignoredUpdateVersion = nil
        persistSettingsQuietly()
        if let rel = latestReleaseResult, rel.isUpdateAvailable {
            updateStatusText = "已恢复版本提醒：发现新版本 v\(rel.latestVersion)。"
        }
    }

    private func startUpdateCheckSchedule() {
        guard !CommandLine.arguments.contains("--screenshot-out") else { return }
        ensurePeriodicUpdateTimerRunning()
        guard settings.autoCheckUpdates else { return }

        startupUpdateCheckTask?.cancel()
        startupUpdateCheckTask = Task { @MainActor [weak self] in
            do {
                try await Task.sleep(nanoseconds: UpdatePromptPolicy.startupCheckDelayNanoseconds)
            } catch {
                return
            }
            guard let self, !Task.isCancelled, self.settings.autoCheckUpdates else { return }
            await self.performAutomaticUpdateCheck(trigger: .startupAuto)
        }
    }

    private func ensurePeriodicUpdateTimerRunning() {
        updateCheckTimer?.invalidate()
        updateCheckTimer = nil
        guard settings.autoCheckUpdates else { return }
        updateCheckTimer = Timer.scheduledTimer(
            withTimeInterval: UpdatePromptPolicy.periodicCheckInterval,
            repeats: true
        ) { [weak self] _ in
            Task { @MainActor [weak self] in
                guard let self, self.settings.autoCheckUpdates else { return }
                await self.performAutomaticUpdateCheck(trigger: .periodicAuto)
            }
        }
    }

    /// Background check only inspects release metadata and changelog; never silently downloads installers.
    private func performAutomaticUpdateCheck(trigger: UpdatePromptTrigger) async {
        guard settings.autoCheckUpdates, !isCheckingUpdate, !isDownloadingUpdate else { return }
        isCheckingUpdate = true
        defer { isCheckingUpdate = false }

        do {
            let res = try await updateService.checkLatestRelease(
                currentVersion: Self.appVersion,
                repository: settings.updateRepository,
                architecture: .current
            )
            latestReleaseResult = res
            updateStatusText = formatUpdateStatusText(for: res)
            applyAutomaticUpdateDecision(for: res, trigger: trigger)
        } catch {
            // Automatic background checks stay silent on transient network failures.
            if latestReleaseResult == nil {
                updateStatusText = "后台检查更新未完成：\(error.localizedDescription)"
            }
        }
    }

    private func applyAutomaticUpdateDecision(for release: ReleaseCheckResult, trigger: UpdatePromptTrigger) {
        let decision = UpdatePromptPolicy.evaluate(
            release: release,
            trigger: trigger,
            autoCheckUpdates: settings.autoCheckUpdates,
            ignoredUpdateVersion: settings.ignoredUpdateVersion,
            dismissedSessionVersion: dismissedUpdateSessionVersion,
            isInRemoteSession: !activeSessionControllers.isEmpty,
            isAppInBackgroundOrMinimized: isMainWindowMinimizedOrBackground
        )

        switch decision {
        case .showDialog:
            pendingDeferredUpdateRelease = nil
            hasPendingDeferredUpdate = false
            if !isPresentingUpdatePrompt {
                presentUpdatePrompt(with: release)
            }
        case .deferWithBadge:
            pendingDeferredUpdateRelease = release
            hasPendingDeferredUpdate = true
        case .none, .suppressedIgnored, .suppressedSessionDismissed, .suppressedAutoCheckDisabled:
            pendingDeferredUpdateRelease = nil
            hasPendingDeferredUpdate = false
        }
    }

    public func handleMainWindowBecameInteractive() {
        tryPresentPendingDeferredUpdateIfReady()
    }

    public func tryPresentPendingDeferredUpdateIfReady() {
        guard let pending = pendingDeferredUpdateRelease, !isPresentingUpdatePrompt else { return }
        let decision = UpdatePromptPolicy.evaluate(
            release: pending,
            trigger: .pendingResume,
            autoCheckUpdates: settings.autoCheckUpdates,
            ignoredUpdateVersion: settings.ignoredUpdateVersion,
            dismissedSessionVersion: dismissedUpdateSessionVersion,
            isInRemoteSession: !activeSessionControllers.isEmpty,
            isAppInBackgroundOrMinimized: isMainWindowMinimizedOrBackground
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
        updateDownloadError = nil
        if !hasDownloadedInstallerForPrompt {
            updateInstallGuideMessage = nil
        }
        isPresentingUpdatePrompt = true
    }

    public func presentUpdatePromptForLatestRelease() {
        guard let rel = latestReleaseResult, rel.isUpdateAvailable else { return }
        presentUpdatePrompt(with: rel)
    }

    public func remindLaterForUpdate() {
        guard !isDownloadingUpdate else { return }
        if let rel = updatePromptRelease ?? latestReleaseResult {
            dismissedUpdateSessionVersion = UpdatePromptPolicy.normalizeVersion(rel.latestVersion)
        }
        pendingDeferredUpdateRelease = nil
        hasPendingDeferredUpdate = false
        isPresentingUpdatePrompt = false
    }

    public func handleUpdatePromptDismissed() {
        guard !isDownloadingUpdate else { return }
        if !hasDownloadedInstallerForPrompt, let rel = updatePromptRelease ?? latestReleaseResult {
            if !UpdatePromptPolicy.isVersionIgnored(latestVersion: rel.latestVersion, ignoredVersion: settings.ignoredUpdateVersion) {
                dismissedUpdateSessionVersion = UpdatePromptPolicy.normalizeVersion(rel.latestVersion)
            }
        }
        pendingDeferredUpdateRelease = nil
        hasPendingDeferredUpdate = false
        isPresentingUpdatePrompt = false
    }

    public func ignoreCurrentUpdateVersion() {
        guard !isDownloadingUpdate else { return }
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

    public func checkForUpdates(presentPromptIfAvailable: Bool = true) async {
        if isCheckingUpdate { return }
        isCheckingUpdate = true
        defer { isCheckingUpdate = false }
        updateStatusText = "正在检查 GitHub 最新 macOS 发行版…"
        do {
            let res = try await updateService.checkLatestRelease(
                currentVersion: Self.appVersion,
                repository: settings.updateRepository,
                architecture: .current
            )
            latestReleaseResult = res
            updateStatusText = formatUpdateStatusText(for: res)
            let decision = UpdatePromptPolicy.evaluate(
                release: res,
                trigger: .manual,
                autoCheckUpdates: settings.autoCheckUpdates,
                ignoredUpdateVersion: settings.ignoredUpdateVersion,
                dismissedSessionVersion: dismissedUpdateSessionVersion,
                isInRemoteSession: !activeSessionControllers.isEmpty,
                isAppInBackgroundOrMinimized: isMainWindowMinimizedOrBackground
            )
            if presentPromptIfAvailable && decision == .showDialog {
                pendingDeferredUpdateRelease = nil
                hasPendingDeferredUpdate = false
                presentUpdatePrompt(with: res)
            } else if !res.isUpdateAvailable {
                showBanner("当前已是最新版本（v\(res.currentVersion)）。", tone: .ready)
            }
        } catch {
            updateStatusText = "检查更新失败：\(error.localizedDescription)"
        }
    }

    public func startUpdateDownloadFromPrompt() {
        startUpdateDownload(autoOpenWhenFinished: true)
    }

    public func startUpdateDownload(autoOpenWhenFinished: Bool = false) {
        guard !isDownloadingUpdate else { return }
        updateDownloadTask?.cancel()
        updateDownloadTask = Task { @MainActor [weak self] in
            guard let self else { return }
            defer { self.updateDownloadTask = nil }
            await self.downloadLatestUpdate(autoOpenWhenFinished: autoOpenWhenFinished)
        }
    }

    public func cancelUpdateDownload() {
        guard isDownloadingUpdate else { return }
        updateDownloadTask?.cancel()
        updateDownloadTask = nil
        isDownloadingUpdate = false
        updateDownloadProgress = nil
        updateDownloadError = nil
        updateStatusText = "已取消更新下载。"
    }

    public func downloadLatestUpdate(autoOpenWhenFinished: Bool = false) async {
        guard let release = (isPresentingUpdatePrompt ? updatePromptRelease : nil) ?? latestReleaseResult ?? updatePromptRelease,
              let asset = release.setupAsset,
              !isDownloadingUpdate else { return }
        isDownloadingUpdate = true
        updateDownloadError = nil
        updateInstallGuideMessage = nil
        updateDownloadProgress = UpdateDownloadProgress(
            stage: "正在准备下载…",
            percentage: 0,
            bytesReceived: 0,
            totalBytes: asset.sizeBytes > 0 ? asset.sizeBytes : nil
        )
        defer { isDownloadingUpdate = false }

        do {
            let fileURL = try await updateService.downloadInstaller(
                asset: asset,
                mirrorPrefix: settings.downloadMirrorPrefix,
                checksumAsset: release.setupChecksumAsset
            ) { [weak self] prog in
                Task { @MainActor [weak self] in
                    self?.updateDownloadProgress = prog
                }
            }
            downloadedInstallerURL = fileURL
            downloadedInstallerVersion = UpdatePromptPolicy.normalizeVersion(release.latestVersion) ?? release.latestVersion
            downloadedInstallerVerifiedSha256 = (release.setupChecksumAsset != nil)
            let isDmg = fileURL.pathExtension.lowercased() == "dmg"
            updateInstallGuideMessage = isDmg
                ? "已就绪：点击「打开 / 挂载安装包」后，请将 RemoteDesk.app 拖入「应用程序 (Applications)」文件夹替换旧版本，随后重新打开 RemoteDesk。"
                : "已就绪：打开压缩包解压后，请将 RemoteDesk.app 拖入「应用程序 (Applications)」文件夹替换旧版本，随后重新打开 RemoteDesk。"
            updateStatusText = release.setupChecksumAsset != nil
                ? "更新安装包已下载并通过 SHA-256 校验：\(fileURL.lastPathComponent)"
                : "更新安装包已下载至：\(fileURL.lastPathComponent)"
            pendingDeferredUpdateRelease = nil
            hasPendingDeferredUpdate = false
            if autoOpenWhenFinished {
                openAndMountDownloadedInstaller()
            } else {
                showBanner("更新安装包下载完成，可直接打开安装或在 Finder 中查看。", tone: .ready)
            }
        } catch is CancellationError {
            updateDownloadProgress = nil
            updateStatusText = "已取消更新下载。"
        } catch {
            if Task.isCancelled {
                updateDownloadProgress = nil
                updateStatusText = "已取消更新下载。"
                return
            }
            updateDownloadError = error.localizedDescription
            updateStatusText = "下载更新失败：\(error.localizedDescription)"
        }
    }

    public func openAndMountDownloadedInstaller() {
        guard let url = downloadedInstallerURL, FileManager.default.fileExists(atPath: url.path) else { return }
        let opened = NSWorkspace.shared.open(url)
        if opened {
            let isDmg = url.pathExtension.lowercased() == "dmg"
            updateInstallGuideMessage = isDmg
                ? "已打开并挂载 \(url.lastPathComponent)：请在弹出的窗口中将 RemoteDesk.app 拖入「应用程序 (Applications)」文件夹覆盖安装，然后重启应用。"
                : "已打开 \(url.lastPathComponent)：解压后请将 RemoteDesk.app 拖入「应用程序 (Applications)」文件夹覆盖安装，然后重启应用。"
        } else {
            NSWorkspace.shared.activateFileViewerSelecting([url])
        }
    }

    public func openDownloadedInstaller() {
        guard let url = downloadedInstallerURL else { return }
        NSWorkspace.shared.activateFileViewerSelecting([url])
    }

    public func openUpdateReleasePage(url overrideUrl: String? = nil) {
        let urlStr = overrideUrl
            ?? updatePromptRelease?.releasePageUrl
            ?? latestReleaseResult?.releasePageUrl
            ?? (try? AppUpdateService.buildReleasesPageUrl(settings.updateRepository))
            ?? "https://github.com/\(AppUpdateService.defaultRepository)/releases/latest"
        if let url = URL(string: urlStr) {
            NSWorkspace.shared.open(url)
        }
    }

    private func formatUpdateStatusText(for res: ReleaseCheckResult) -> String {
        if res.isUpdateAvailable {
            if let asset = res.setupAsset {
                return "发现新版本 v\(res.latestVersion)（安装包：\(asset.name)，\(asset.formattedSize)）"
            }
            return "发现新版本 v\(res.latestVersion)，请前往发布页下载。"
        }
        return "当前已是最新版本（v\(res.currentVersion)）。"
    }

    // MARK: - Helpers

    public func copyToPasteboard(_ text: String) {
        let pb = NSPasteboard.general
        pb.clearContents()
        pb.setString(text, forType: .string)
    }

    private func applyEngineStatus(_ status: EngineStatus) {
        switch status.descriptor.kind {
        case .sunshine:
            sunshineEngineStatus = status
            sunshineExecutablePath = status.executablePath
        case .easyTier:
            easyTierEngineStatus = status
        }
    }

    private func pushConfigToDaemonIfRunning() async {
        guard daemonStatus?.serviceRunning == true else { return }

        let effectiveEasyTier: EasyTierConfig?
        let accountId: String?
        let agentAuthKey: String?
        let syncServerUrl: String?
        let syncServerCertThumbprint: String?
        let syncSessionToken: String?

        if isDirectP2PMode {
            effectiveEasyTier = effectiveEasyTierConfigForCurrentMode()
            accountId = nil
            agentAuthKey = activeDirectP2PAuthKey
            syncServerUrl = nil
            syncServerCertThumbprint = nil
            syncSessionToken = nil
        } else {
            effectiveEasyTier = settings.easyTier
            accountId = settings.account?.userId
            agentAuthKey = settings.account?.meshConfig?.agentAuthKey
            syncServerUrl = settings.account?.serverUrl
            syncServerCertThumbprint = settings.account?.serverCertThumbprint
            syncSessionToken = settings.account.flatMap { SecretProtector.tryUnprotect($0.protectedSessionToken) }
        }

        let payload = AgentApplyConfigPayload(
            easyTierExecutablePath: easyTierEngineStatus.executablePath,
            sunshineExecutablePath: sunshineExecutablePath,
            easyTier: effectiveEasyTier,
            hostModeEnabled: hostModeEnabled,
            deviceKey: localDeviceKey,
            deviceName: localDisplayName,
            accountId: accountId,
            agentAuthKey: agentAuthKey,
            agentPort: AgentIpcConstants.defaultAgentPort,
            securityPinRequired: securityPinRequired,
            securityPinSalt: settings.securityPinSalt,
            securityPinHash: settings.securityPinHash,
            syncServerUrl: syncServerUrl,
            syncServerCertThumbprint: syncServerCertThumbprint,
            syncSessionToken: syncSessionToken,
            liteConsoleFilesEnabled: liteConsoleFilesEnabled,
            liteConsoleProcessesEnabled: liteConsoleProcessesEnabled,
            liteConsoleTerminalEnabled: liteConsoleTerminalEnabled,
            liveThumbnailEnabled: liveThumbnailEnabled
        )
        let res = await agentIpc.applyConfig(payload)
        if let status = res.status {
            daemonStatus = status
        }
    }

    public func updateLiteConsoleToggles(
        files: Bool? = nil,
        processes: Bool? = nil,
        terminal: Bool? = nil,
        liveThumbnail: Bool? = nil
    ) async {
        if let files {
            liteConsoleFilesEnabled = files
            settings.liteConsoleFilesEnabled = files
        }
        if let processes {
            liteConsoleProcessesEnabled = processes
            settings.liteConsoleProcessesEnabled = processes
        }
        if let terminal {
            liteConsoleTerminalEnabled = terminal
            settings.liteConsoleTerminalEnabled = terminal
        }
        if let liveThumbnail {
            liveThumbnailEnabled = liveThumbnail
            settings.liveThumbnailEnabled = liveThumbnail
        }
        persistSettingsQuietly()
        await pushConfigToDaemonIfRunning()
        showBanner("已更新本机轻控制台权限开关。", tone: .ready)
    }

    public func openLiteConsole(for device: UnifiedDeviceItem) async {
        guard !isOpeningLiteConsole else { return }
        guard let authKey = activeAgentAuthKey(for: device), !authKey.isEmpty else {
            showBanner(
                isDirectP2PMode
                    ? "请先创建或导入 P2P 组网口令后再使用轻控制台。"
                    : "使用轻控制台需要先登录账号同步或启用 P2P 直连组网。",
                tone: .warning
            )
            return
        }

        isOpeningLiteConsole = true
        defer { isOpeningLiteConsole = false }

        var resolvedHost = device.primaryHost
        var agentPort = device.directP2PDevice?.agentPort ?? AgentIpcConstants.defaultAgentPort
        var peerInfo: AgentPeerInfoDto? = nil

        if device.isCloudSynced, let synced = device.syncedDevice {
            agentPort = synced.agentPort > 0 ? synced.agentPort : AgentIpcConstants.defaultAgentPort
            await ensureEasyTierPeersFreshForConnect(targetVirtualIp: synced.virtualIpv4)
            let res = await TargetHostResolver.resolve(
                synced: synced,
                easyTierPeers: easyTierStatus.peers,
                agentPort: agentPort,
                agentAuthKey: authKey,
                peerClient: peerClient,
                routeMode: easyTierRouteMode
            )
            if res.succeeded, let host = res.resolvedHost {
                resolvedHost = host
                peerInfo = res.peerInfo
            } else {
                showBanner(res.failureMessage ?? "无法直连目标节点 \(device.displayName) 的控制服务。", tone: .warning)
                return
            }
        } else {
            if device.isDirectP2P, let p2p = device.directP2PDevice {
                await ensureEasyTierPeersFreshForConnect(targetVirtualIp: p2p.virtualIpv4)
                let cleanIp = EasyTierPeerHelpers.stripCidrSuffix(p2p.virtualIpv4)
                if !cleanIp.isEmpty {
                    resolvedHost = cleanIp
                }
            }
            let infoRes = await peerClient.getInfo(
                targetHost: resolvedHost,
                agentPort: agentPort,
                agentAuthKey: authKey,
                timeoutOverride: 5.0
            )
            guard infoRes.ok else {
                showBanner(infoRes.error ?? "无法连接目标节点 \(device.displayName) 的控制服务。", tone: .warning)
                return
            }
            peerInfo = infoRes.info
        }

        if peerInfo?.supportsLiteConsole == false {
            showBanner("目标设备版本较旧，尚未支持 v2.4 轻控制台。", tone: .warning)
            return
        }

        activeLiteConsoleTarget = MacLiteConsoleTarget(
            deviceName: device.displayName,
            deviceKey: device.deviceKey,
            targetHost: resolvedHost,
            agentPort: agentPort,
            agentAuthKey: authKey,
            controllerDeviceKey: localDeviceKey,
            controllerDeviceName: localDisplayName,
            peerInfo: peerInfo,
            initialMetrics: device.syncedDevice?.hardwareMetrics
        )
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

    private static func locateAgentExecutable() -> String? {
        var candidates: [String] = []
        if let exeDir = Bundle.main.executableURL?.deletingLastPathComponent() {
            candidates.append(exeDir.appendingPathComponent("remotedesk-agent").path)
        }
        candidates.append(contentsOf: [
            "/Applications/RemoteDesk.app/Contents/MacOS/remotedesk-agent",
            "/Library/Application Support/RemoteDesk/remotedesk-agent",
            "/usr/local/bin/remotedesk-agent",
            "/opt/homebrew/bin/remotedesk-agent",
        ])
        return candidates.first { EngineManager.isExecutableFile($0) }
    }

    private static func parseOsBadge(_ osVersion: String?) -> String? {
        DeviceIdentityHelper.parseOsBadge(osVersion)
    }

    private static func resolveDirectP2PDeviceBadge(
        _ device: DirectP2PDiscoveredDevice
    ) -> (String, RDStatusBadge.Tone, Bool, String?) {
        if !device.isOnline {
            return ("离线", .neutral, false, nil)
        }
        if device.isBeingControlled {
            let byName = device.controlledByName ?? "其他设备"
            return ("被远控中", .warning, true, "正被「\(byName)」远控")
        }
        if device.isControllingOther {
            return ("正在远控", .purple, true, "正在远控其他设备")
        }
        if device.isPublicRelay {
            return ("公共中继 · 带宽受限", .warning, false, nil)
        }
        if device.connectionType == EasyTierManager.connectionTypeP2P {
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
            if peer.connectionType == EasyTierManager.connectionTypeP2P {
                return ("直连 P2P", .ready, false, nil)
            }
            if peer.connectionType == EasyTierManager.connectionTypeRelay {
                return ("中继 Relay", .warning, false, nil)
            }
        }
        return (synced.sunshineReady ? "在线就绪" : "在线", synced.sunshineReady ? .ready : .accent, false, nil)
    }

    private static func detectMacGpuEncoders() -> [GpuEncoderInfo] {
        var encoders: [GpuEncoderInfo] = []
        let devices = MTLCopyAllDevices()
        let hevcSupported = VTIsHardwareDecodeSupported(kCMVideoCodecType_HEVC)
        let h264Supported = VTIsHardwareDecodeSupported(kCMVideoCodecType_H264)
        let av1Supported: Bool = {
            if #available(macOS 14.0, *) {
                return VTIsHardwareDecodeSupported(kCMVideoCodecType_AV1)
            }
            return false
        }()

        var caps: [String] = []
        if h264Supported { caps.append("H.264") }
        if hevcSupported { caps.append("HEVC") }
        if av1Supported { caps.append("AV1") }
        let encSummary = caps.isEmpty ? "VideoToolbox" : "VideoToolbox (\(caps.joined(separator: "/")))"

        if devices.isEmpty {
            encoders.append(GpuEncoderInfo(adapterName: "Apple GPU", vendor: "Apple", encoderName: encSummary))
        } else {
            for dev in devices {
                let vendor = dev.name.localizedCaseInsensitiveContains("AMD") ? "AMD"
                    : (dev.name.localizedCaseInsensitiveContains("Intel") ? "Intel" : "Apple")
                encoders.append(GpuEncoderInfo(adapterName: dev.name, vendor: vendor, encoderName: encSummary))
            }
        }
        return encoders
    }
}
