import SwiftUI
import UIKit
import RemoteDeskCore

// MARK: - Session Sheet / Popover State

public enum MobileSessionSheetKind: Identifiable, Equatable {
    case quality
    case clipboard
    case privacy
    case help

    public var id: String {
        switch self {
        case .quality: return "quality"
        case .clipboard: return "clipboard"
        case .privacy: return "privacy"
        case .help: return "help"
        }
    }
}

public enum MobileSessionConnectionHealth: Equatable, Sendable {
    case connecting
    case healthy
    case warning
    case disconnected
}

public struct MobileIntrusionAlert: Identifiable, Equatable, Sendable {
    public let id = UUID()
    public let eventType: String
    public let title: String
    public let detail: String
    public let isHighSeverity: Bool
    public let autoLocked: Bool
    public let occurredAtUtc: Int64
}

// MARK: - Mobile Remote Session Controller

@MainActor
public final class MobileRemoteSessionController: ObservableObject {
    private static let maxClipboardTextLength = 1_000_000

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
    private let onStreamOptionsChanged: ((StreamOptions) -> Void)?
    private let onSessionPrefsChanged: ((Bool, Bool) -> Void)?
    private let onReplayPrefsChanged: ((Bool, Int, Int) -> Void)?
    public var onRequestDismiss: (() -> Void)?

    private let sessionId = UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()
    private let peerClient: AgentPeerClient?
    private let syncApiClient: SyncApiClient?
    private var identity: GameStreamIdentity?
    private var gsClient: GameStreamClient?

    @Published public var activeSession: NativeStreamSession?
    @Published public var currentOptions: StreamOptions
    @Published public var draftOptions: StreamOptions
    @Published public var codecCapabilityHint: String

    @Published public var touchMode: IOSTouchMode
    @Published public var trackpadSensitivity: CGFloat
    @Published public var stickyModifiers = IOSStickyModifiers()
    @Published public var isImeKeyboardActive: Bool = false
    @Published public var isHotkeyStripVisible: Bool = false
    @Published public var selectedKeyboardTab: MobileKeyboardPanelTab = .combos
    @Published public var currentZoomScale: CGFloat = 1.0

    @Published public var isMuted: Bool = false
    @Published public var isHudVisible: Bool
    @Published public var autoMatchResolution: Bool
    @Published public var clipboardSyncEnabled: Bool
    @Published private(set) var privacyEnabled: Bool?
    @Published private(set) var privacyBusy = false
    @Published private(set) var privacyMessage: String?
    @Published public var remotePrivacyTheme: PrivacyThemeConfigDto?
    @Published public var remoteThemeModeDraft: PrivacyBackdropMode = .solidBlack
    @Published public var remoteThemeIdDraft: String = PrivacyThemeIds.clockBadge
    @Published public var remoteThemeSubModeDraft: String = PrivacyThemeIds.clockSubMode24H
    @Published public var remoteThemeTitleDraft: String = ""
    @Published public var remoteThemeSubtitleDraft: String = ""
    @Published public var remoteThemeCountdownMinutesDraft: Int = PrivacyBackgroundConstants.defaultCountdownMinutes
    @Published public var isRemotePrivacyThemeBusy: Bool = false
    @Published public var activeIntrusionAlert: MobileIntrusionAlert?

    @Published public var replayBufferEnabled: Bool
    @Published public var replayDurationSeconds: Int
    @Published public var replayMaxMemoryMb: Int
    @Published public var isRecording: Bool = false
    @Published public var recordingElapsedSeconds: Int = 0
    @Published public var isMediaExporting: Bool = false
    @Published public var photoPermissionAlertMessage: String?

    private var privacyWrite: Task<Void, Never>?
    private var needsPrivacyCleanup = false
    private var activeRecordingTempURL: URL?
    private var teardownClaimedRecordingPaths: Set<String> = []

    @Published public var activeSheet: MobileSessionSheetKind?
    @Published public var pendingPowerAlertAction: (action: String, label: String)?

    @Published public var statusDotColor: Color = Color(hex: 0xFF9F0A)
    @Published public var connectionHealth: MobileSessionConnectionHealth = .connecting
    @Published public var showStatusCard: Bool = true
    @Published public var statusCardTitle: String = "正在初始化原生串流引擎…"
    @Published public var statusCardDetail: String = ""
    @Published public var statusCardShowRetry: Bool = false

    @Published public var toastMessage: String?
    @Published public var latestMetrics: StreamMetrics = StreamMetrics()

    public var isUsingDynamicIslandMode: Bool = false

    public var dynamicIslandQuickStatusText: String {
        switch connectionHealth {
        case .connecting:
            return "\(device.name) · 连接中"
        case .disconnected:
            return "\(device.name) · 已断开"
        case .healthy, .warning:
            if latestMetrics.rttMs > 0 {
                return "\(device.name) · \(latestMetrics.rttMs)ms"
            }
            return connectionHealth == .warning ? "\(device.name) · 网络波动" : "\(device.name) · 已连接"
        }
    }

    public weak var metalView: IOSMetalStreamUIView?

    private var connectionGeneration: Int = 0
    private var connectTask: Task<Void, Never>?
    private var eventStreamTask: Task<Void, Never>?
    private var clipboardTimer: Timer?
    private var heartbeatTimer: Timer?
    private var recordingTimer: Timer?
    private var toastTimer: Timer?
    private var isClosing: Bool = false
    private var displayOverrideApplied: Bool = false
    private var displayApplyAttempted: Bool = false
    private var launchedRemoteStream: Bool = false
    private var firstFrameReceived: Bool = false
    private var syncLockAcquired: Bool = false
    private var peerLockAcquired: Bool = false
    private var clipboardPollInFlight: Bool = false
    private var lastClipboardSha256: String?
    private var lastLocalPasteboardChangeCount: Int = UIPasteboard.general.changeCount
    private var connectWatchdogTask: Task<Void, Never>?
    private var firstFrameWatchdogTask: Task<Void, Never>?
    private var currentConnectStage: String = "初始化原生串流引擎"
    private var peerChannelReachable: Bool = true
    private let keyTapHaptic = UIImpactFeedbackGenerator(style: .light)
    private let alertHaptic = UINotificationFeedbackGenerator()

    public var currentSessionId: String { sessionId }
    public var hasPeerChannel: Bool { peerContext != nil }

    public var effectiveStreamWidth: Int {
        latestMetrics.videoWidth > 0 ? latestMetrics.videoWidth : currentOptions.width
    }

    public var effectiveStreamHeight: Int {
        latestMetrics.videoHeight > 0 ? latestMetrics.videoHeight : currentOptions.height
    }

    public var qualitySummaryLabel: String {
        let resTag: String
        switch (currentOptions.width, currentOptions.height) {
        case (3840, 2160): resTag = "4K"
        case (2560, 1440): resTag = "2K"
        case (2560, 1600): resTag = "2.5K"
        case (1920, 1080): resTag = "1080p"
        case (1280, 720): resTag = "720p"
        default: resTag = "\(currentOptions.width)×\(currentOptions.height)"
        }
        return "\(resTag) \(currentOptions.fps)"
    }

    public init(
        launch: ActiveMobileSessionLaunch,
        initialTouchMode: IOSTouchMode,
        trackpadSensitivity: Double,
        initialHudVisible: Bool,
        autoMatchResolution: Bool,
        autoSyncClipboard: Bool,
        replayBufferEnabled: Bool = false,
        replayDurationSeconds: Int = AppSettings.defaultReplayDurationSeconds,
        replayMaxMemoryMb: Int = AppSettings.defaultReplayMaxMemoryMb,
        onStreamOptionsChanged: ((StreamOptions) -> Void)?,
        onSessionPrefsChanged: ((Bool, Bool) -> Void)?,
        onReplayPrefsChanged: ((Bool, Int, Int) -> Void)? = nil
    ) {
        self.device = launch.device
        self.targetHost = launch.targetHost
        self.linkHint = launch.linkHint.isEmpty ? "直连" : launch.linkHint
        self.usingEasyTierTunnel = launch.usingEasyTierTunnel
        self.isPublicRelay = launch.isPublicRelay
        self.targetVirtualIp = launch.targetVirtualIp
        self.targetSunshinePort = launch.targetSunshinePort
        self.targetAgentPort = launch.targetAgentPort
        self.peerContext = launch.peerContext
        self.lockContext = launch.lockContext
        self.touchMode = initialTouchMode
        self.trackpadSensitivity = CGFloat(trackpadSensitivity)
        self.isHudVisible = initialHudVisible
        self.autoMatchResolution = autoMatchResolution
        self.clipboardSyncEnabled = autoSyncClipboard
        self.replayBufferEnabled = replayBufferEnabled
        self.replayDurationSeconds = AppSettings.normalizeReplayDurationSeconds(replayDurationSeconds)
        self.replayMaxMemoryMb = AppSettings.normalizeReplayMaxMemoryMb(replayMaxMemoryMb)
        self.onStreamOptionsChanged = onStreamOptionsChanged
        self.onSessionPrefsChanged = onSessionPrefsChanged
        self.onReplayPrefsChanged = onReplayPrefsChanged

        let normalized = StreamOptions.normalize(launch.device.stream)
        self.currentOptions = normalized
        self.draftOptions = normalized
        let mask = StreamCoreBridge.shared.querySupportedCodecs()
        self.codecCapabilityHint = StreamViewportMapper.formatCapabilitySummary(mask)

        self.peerClient = launch.peerContext != nil ? AgentPeerClient() : nil
        if let lc = launch.lockContext,
           let url = lc.syncServerUrl, !url.isEmpty,
           let tok = lc.syncSessionToken, !tok.isEmpty,
           let targetKey = lc.targetDeviceKey, !targetKey.isEmpty {
            self.syncApiClient = SyncApiClient()
        } else {
            self.syncApiClient = nil
        }
    }

    public func start() {
        IOSAudioSessionConfigurator.configureLowLatencyPlayback()
        if hasPeerChannel && clipboardSyncEnabled {
            startClipboardTimer()
        }
        startOrReconnect(cancelExisting: false)
    }

    public func startOrReconnect(cancelExisting: Bool) {
        connectionGeneration += 1
        let gen = connectionGeneration
        privacyEnabled = nil
        privacyBusy = false
        privacyMessage = nil
        connectTask?.cancel()
        eventStreamTask?.cancel()
        eventStreamTask = nil
        stopRecordingTimer()
        isRecording = false
        recordingElapsedSeconds = 0
        isMediaExporting = false
        cancelWatchdogs()
        clearStickyModifiers()
        firstFrameReceived = false
        launchedRemoteStream = false

        if let old = activeSession {
            metalView?.cancelActiveTouchInteraction(releasingOn: old)
            activeSession = nil
            metalView?.session = nil
            let pendingRecordingURL = claimPendingRecordingForTeardown()
            Task.detached { [weak self] in
                old.stop()
                if let pendingRecordingURL {
                    await old.bridge.waitForPendingRecorderExports(timeoutSeconds: 15.0)
                    if FileManager.default.fileExists(atPath: pendingRecordingURL.path) {
                        let res = await IOSPhotoLibrarySaver.saveVideoFile(at: pendingRecordingURL, deleteSourceAfter: true)
                        await MainActor.run { [weak self] in
                            guard let self, !self.isClosing else { return }
                            switch res {
                            case .saved:
                                self.alertHaptic.notificationOccurred(.success)
                                self.showToast("切换前录制的视频已自动保存至系统相册", duration: 3.8)
                            case .permissionDenied:
                                self.photoPermissionAlertMessage = "未获得「添加照片」权限，无法将录屏视频保存到系统相册。请前往系统设置开启照片写入权限。"
                            case .failed(let err):
                                self.showToast(err)
                            }
                        }
                    }
                }
            }
        } else if let pendingRecordingURL = claimPendingRecordingForTeardown() {
            Task.detached {
                await StreamCoreBridge.shared.waitForPendingRecorderExports(timeoutSeconds: 15.0)
                if FileManager.default.fileExists(atPath: pendingRecordingURL.path) {
                    _ = await IOSPhotoLibrarySaver.saveVideoFile(at: pendingRecordingURL, deleteSourceAfter: true)
                }
            }
        }

        connectTask = Task { [weak self] in
            await self?.runConnectFlow(generation: gen, cancelExisting: cancelExisting)
        }
    }

    public func cancelAndDisconnect() {
        cancelWatchdogs()
        connectTask?.cancel()
        cleanupAndClose()
        onRequestDismiss?()
    }

    public func cleanupAndClose() {
        guard !isClosing else { return }
        isClosing = true
        connectTask?.cancel()
        eventStreamTask?.cancel()
        eventStreamTask = nil
        cancelWatchdogs()
        clipboardTimer?.invalidate()
        heartbeatTimer?.invalidate()
        stopRecordingTimer()
        isRecording = false
        recordingElapsedSeconds = 0
        isMediaExporting = false
        toastTimer?.invalidate()
        clearStickyModifiers()

        let sess = activeSession
        activeSession = nil
        metalView?.session = nil
        let pendingRecordingURL = claimPendingRecordingForTeardown()

        let restoreNeeded = peerContext != nil && (displayOverrideApplied || displayApplyAttempted || autoMatchResolution)
        let disablePrivacy = needsPrivacyCleanup
        let pendingWrite = privacyWrite
        let hadSync = syncLockAcquired
        let hadPeer = peerLockAcquired
        let cancelRemote = launchedRemoteStream
        syncLockAcquired = false
        peerLockAcquired = false
        displayOverrideApplied = false
        displayApplyAttempted = false
        launchedRemoteStream = false
        privacyEnabled = nil

        let pClient = peerClient
        let pCtx = peerContext
        let sClient = syncApiClient
        let lCtx = lockContext
        let gClient = gsClient
        let host = targetHost
        let sid = sessionId

        Task.detached {
            sess?.stop()
            if let pendingRecordingURL {
                let bridgeRef = sess?.bridge ?? StreamCoreBridge.shared
                await bridgeRef.waitForPendingRecorderExports(timeoutSeconds: 15.0)
                if FileManager.default.fileExists(atPath: pendingRecordingURL.path) {
                    _ = await IOSPhotoLibrarySaver.saveVideoFile(at: pendingRecordingURL, deleteSourceAfter: true)
                }
            }
            if cancelRemote, let gClient {
                await gClient.cancelSession(host: host)
            }
            await pendingWrite?.value
            if disablePrivacy, let pClient, let pCtx {
                _ = await pClient.setPrivacyScreen(targetHost: host, agentPort: pCtx.agentPort, agentAuthKey: pCtx.agentAuthKey, enabled: false)
            }
            if restoreNeeded, let pClient, let pCtx {
                _ = await pClient.restoreDisplayMode(targetHost: host, agentPort: pCtx.agentPort, agentAuthKey: pCtx.agentAuthKey)
            }
            if hadPeer, let pClient, let pCtx {
                await pClient.releaseSession(targetHost: host, agentPort: pCtx.agentPort, agentAuthKey: pCtx.agentAuthKey, sessionId: sid)
            }
            if hadSync, let sClient, let lCtx, let url = lCtx.syncServerUrl, let tok = lCtx.syncSessionToken {
                _ = try? await sClient.releaseRemoteSession(
                    serverUrl: url,
                    sessionToken: tok,
                    sessionId: sid,
                    controllerDeviceKey: lCtx.localDeviceKey,
                    expectedThumbprint: lCtx.syncServerCertThumbprint
                )
            }
        }
    }

    // MARK: - Connection Pipeline

    private func runConnectFlow(generation: Int, cancelExisting: Bool) async {
        peerChannelReachable = true
        setConnecting("正在初始化原生串流引擎…", detail: "目标主机 \(diagnosticRouteSummary) · \(currentOptions.width)×\(currentOptions.height) @ \(currentOptions.fps)fps")
        armConnectWatchdog(generation: generation, timeoutSeconds: 25, phaseLabel: "控制通道握手")

        do {
            if identity == nil {
                identity = try GameStreamIdentity.loadOrCreate()
            }
            if gsClient == nil, let id = identity {
                gsClient = GameStreamClient(identity: id)
            }
            guard let gsClient else {
                cancelWatchdogs()
                return
            }

            if !cancelExisting || (!syncLockAcquired && !peerLockAcquired) {
                setConnecting("正在锁定远控独占会话…", detail: "核验 \(device.name) 当前未被其他设备远控")
                let syncCheck = await acquireSyncLock()
                if !syncCheck.ok {
                    await cleanupAfterConnectFailure(cancelRemoteStream: false)
                    setError("该设备当前不可被远控", detail: syncCheck.error ?? "目标设备正处于远控会话中。")
                    return
                }
                let peerCheck = await acquirePeerLock()
                if !peerCheck.ok {
                    await cleanupAfterConnectFailure(cancelRemoteStream: false)
                    setError("该设备当前不可被远控", detail: peerCheck.error ?? "目标设备正处于远控会话中。")
                    return
                }
                if peerCheck.unreachable {
                    peerChannelReachable = false
                }
                startSessionHeartbeatTimer()
            }

            if isStale(generation) { return }

            if cancelExisting {
                setConnecting("正在取消残留会话…", detail: "向 \(diagnosticRouteSummary) 发送 /cancel")
                await gsClient.cancelSession(host: targetHost)
            }

            if isStale(generation) { return }

            if let pCtx = peerContext, let pClient = peerClient, autoMatchResolution, peerChannelReachable {
                displayApplyAttempted = true
                setConnecting("正在匹配远程显示器分辨率…", detail: "\(currentOptions.width)×\(currentOptions.height) @ \(currentOptions.fps)Hz")
                let disp = await pClient.applyDisplayMode(
                    targetHost: targetHost,
                    agentPort: pCtx.agentPort,
                    agentAuthKey: pCtx.agentAuthKey,
                    width: currentOptions.width,
                    height: currentOptions.height,
                    refreshRate: currentOptions.fps,
                    sessionId: sessionId,
                    timeoutOverride: 4.0
                )
                if disp.ok && (disp.changed || disp.original != nil) {
                    displayOverrideApplied = true
                }
                if disp.ok && disp.changed {
                    if let msg = disp.message, !msg.isEmpty { showToast(msg) }
                    try? await Task.sleep(nanoseconds: 350_000_000)
                }
            }

            if isStale(generation) { return }

            setConnecting("正在探测 \(device.name)…", detail: "查询主机信息 (\(targetHost):47984/47989)")
            var serverInfo = try await gsClient.getServerInfo(host: targetHost)

            if isStale(generation) { return }

            if peerContext == nil && !syncLockAcquired && !cancelExisting && serverInfo.currentGameId != 0 {
                await cleanupAfterConnectFailure(cancelRemoteStream: false)
                setError("目标设备正被远控", detail: "目标主机当前已存在活跃远控会话。")
                return
            }

            if serverInfo.currentGameId != 0 && !cancelExisting && (peerContext != nil || syncLockAcquired) {
                setConnecting("正在清理残留串流会话…", detail: "重置 \(device.name) 上次未正常结束的 Sunshine 会话")
                await gsClient.cancelSession(host: targetHost)
                serverInfo = try await gsClient.getServerInfo(host: targetHost)
            }

            if isStale(generation) { return }

            if serverInfo.pairStatus != 1 {
                if let pCtx = peerContext, let pClient = peerClient {
                    setConnecting("正在自动完成 \(device.name) 安全配对…", detail: "同账号零 PIN 静默授权中")
                    let orchestrator = AutoPairOrchestrator(peerClient: pClient)
                    let clientName = lockContext?.localDeviceName ?? UIDevice.current.name
                    let pairRes = await orchestrator.nativeAutoPair(
                        gsClient: gsClient,
                        targetHost: targetHost,
                        agentPort: pCtx.agentPort,
                        agentAuthKey: pCtx.agentAuthKey,
                        clientName: clientName,
                        securityPin: nil
                    )
                    if isStale(generation) { return }
                    if !pairRes.isSuccess {
                        await cleanupAfterConnectFailure(cancelRemoteStream: false)
                        setError("自动配对失败", detail: pairRes.message)
                        return
                    }
                    serverInfo = try await gsClient.getServerInfo(host: targetHost)
                } else {
                    await cleanupAfterConnectFailure(cancelRemoteStream: false)
                    setError("目标主机尚未配对", detail: "请返回设备列表点击「配对」完成首次 PIN 配对。")
                    return
                }
            }

            if isStale(generation) { return }

            setConnecting("正在获取远程桌面会话…", detail: "读取 Sunshine 应用列表")
            let apps = try await gsClient.getAppList(host: targetHost)
            let targetApp = apps.first(where: { $0.title.caseInsensitiveCompare(device.streamAppName) == .orderedSame })
                ?? apps.first(where: { $0.title.caseInsensitiveCompare("Desktop") == .orderedSame })
                ?? apps.first

            guard let targetApp else {
                await cleanupAfterConnectFailure(cancelRemoteStream: false)
                setError("未找到可串流的应用", detail: "请检查目标电脑 Sunshine 配置，确保包含「Desktop」应用。")
                return
            }

            let shouldResume = (serverInfo.currentGameId == targetApp.id)
            setConnecting(
                shouldResume ? "正在恢复 \(targetApp.title)" : "正在启动 \(targetApp.title)",
                detail: "\(currentOptions.width)×\(currentOptions.height) @ \(currentOptions.fps)fps · \(currentOptions.bitrateMbps) Mbps"
            )

            let rawLaunch: GameStreamLaunchResult
            if shouldResume {
                do {
                    rawLaunch = try await gsClient.launchOrResume(
                        host: targetHost,
                        appId: targetApp.id,
                        width: currentOptions.width,
                        height: currentOptions.height,
                        fps: currentOptions.fps,
                        resumeIfRunning: true
                    )
                } catch {
                    if isStale(generation) { return }
                    await gsClient.cancelSession(host: targetHost)
                    rawLaunch = try await gsClient.launchOrResume(
                        host: targetHost,
                        appId: targetApp.id,
                        width: currentOptions.width,
                        height: currentOptions.height,
                        fps: currentOptions.fps,
                        resumeIfRunning: false
                    )
                }
            } else {
                rawLaunch = try await gsClient.launchOrResume(
                    host: targetHost,
                    appId: targetApp.id,
                    width: currentOptions.width,
                    height: currentOptions.height,
                    fps: currentOptions.fps,
                    resumeIfRunning: false
                )
            }
            launchedRemoteStream = true

            if isStale(generation) { return }

            // Rewrite rtsp_session_url host to 127.0.0.1 when connecting over EasyTier no-tun tunnel.
            // If Sunshine returned a non-default RTSP port, hot-patch EasyTier port_forward in-place.
            let effectiveLaunch: GameStreamLaunchResult
            if usingEasyTierTunnel {
                if let rtspPort = RtspUrlRewriter.extractPort(rawLaunch.sessionUrl),
                   rtspPort != EasyTierNoTunConfigBuilder.defaultRtspPort,
                   let virtualIp = targetVirtualIp, !virtualIp.isEmpty {
                    let sPort = targetSunshinePort
                    let aPort = targetAgentPort
                    try? await Task.detached(priority: .utility) {
                        try EasyTierFfiBridge.shared.reconfigure(
                            forTargetVirtualIp: virtualIp,
                            sunshinePort: sPort,
                            agentPort: aPort,
                            extraRtspPort: rtspPort
                        )
                    }.value
                }
                let rewrittenUrl = RtspUrlRewriter.rewriteHost(rawLaunch.sessionUrl, to: "127.0.0.1")
                effectiveLaunch = GameStreamLaunchResult(
                    sessionUrl: rewrittenUrl,
                    remoteInputAesKey: rawLaunch.remoteInputAesKey,
                    remoteInputAesIv: rawLaunch.remoteInputAesIv
                )
            } else {
                effectiveLaunch = rawLaunch
            }

            let mask = await Task.detached { StreamCoreBridge.shared.querySupportedCodecs() }.value
            let (nativeCodecId, _, fellBack) = StreamViewportMapper.resolveEffectiveCodec(requested: currentOptions.codec, supportedMask: mask)
            if fellBack {
                showToast("本机不支持所选编码，已自动回退至 H.264")
            }

            let session = NativeStreamSession()
            attachCallbacks(to: session, generation: generation)
            activeSession = session

            let pixelSize = metalView?.currentPixelSize() ?? (width: 1920, height: 1080)
            let isRemoteNet = usingEasyTierTunnel || !linkHint.contains("局域网")
            let capturedHost = targetHost
            let capturedInfo = serverInfo
            let capturedOptions = currentOptions

            // Give StreamCore (RTSP + ENet + UDP streams) its own fresh 25s media-handshake budget
            // independent of earlier HTTP pre-flight / pairing / resolution calls.
            armConnectWatchdog(generation: generation, timeoutSeconds: 25, phaseLabel: "加密媒体通道建立")
            setConnecting("正在建立加密音视频通道…", detail: "握手 RTSP / ENet 媒体传输流 (\(diagnosticRouteSummary))")
            try await Task.detached {
                try session.start(
                    viewportWidth: pixelSize.width,
                    viewportHeight: pixelSize.height,
                    host: capturedHost,
                    serverInfo: capturedInfo,
                    launch: effectiveLaunch,
                    options: capturedOptions,
                    effectiveCodecNativeId: nativeCodecId,
                    isRemoteNetwork: isRemoteNet
                )
            }.value

            if isStale(generation) {
                Task.detached { session.stop() }
                return
            }

            session.setAudioMuted(isMuted)
            session.setSharpening(currentOptions.sharpeningPercent)
            _ = session.setReplayConfig(
                enabled: replayBufferEnabled,
                durationSec: replayDurationSeconds,
                maxMemoryMb: replayMaxMemoryMb
            )
            metalView?.session = session
            startEventStream(generation: generation)
        } catch is CancellationError {
            return
        } catch {
            if !isStale(generation) {
                await cleanupAfterConnectFailure(cancelRemoteStream: launchedRemoteStream)
                setError("远控连接失败", detail: error.localizedDescription)
            }
        }
    }

    private var diagnosticRouteSummary: String {
        if usingEasyTierTunnel, let vip = targetVirtualIp, !vip.isEmpty {
            return "\(targetHost) → \(vip) (\(linkHint))"
        }
        return "\(targetHost) (\(linkHint))"
    }

    private func armConnectWatchdog(generation: Int, timeoutSeconds: Int = 25, phaseLabel: String = "加密媒体通道建立") {
        connectWatchdogTask?.cancel()
        connectWatchdogTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: UInt64(timeoutSeconds) * 1_000_000_000)
            guard !Task.isCancelled else { return }
            guard let self else { return }
            let stage = self.currentConnectStage
            let route = self.diagnosticRouteSummary
            await self.handleWatchdogTimeout(
                generation: generation,
                title: "远控连接超时",
                detail: "\(timeoutSeconds) 秒内未能完成\(phaseLabel)（卡在：\(stage)，路径：\(route)），已自动释放远控锁并清理会话，请重试连接。"
            )
        }
    }

    private func armFirstFrameWatchdog(generation: Int) {
        firstFrameWatchdogTask?.cancel()
        firstFrameWatchdogTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: 12_000_000_000)
            guard !Task.isCancelled else { return }
            guard let self else { return }
            let route = self.diagnosticRouteSummary
            await self.handleWatchdogTimeout(
                generation: generation,
                title: "等待首帧画面超时",
                detail: "已握手但 12 秒内未收到视频帧（路径：\(route)），已自动释放远控锁，请检查 UDP 47998-48010 端口后重试。"
            )
        }
    }

    private func cancelWatchdogs() {
        connectWatchdogTask?.cancel()
        connectWatchdogTask = nil
        firstFrameWatchdogTask?.cancel()
        firstFrameWatchdogTask = nil
    }

    private func handleWatchdogTimeout(generation: Int, title: String, detail: String) async {
        guard !isStale(generation), !firstFrameReceived else { return }
        connectionGeneration += 1
        connectTask?.cancel()
        cancelWatchdogs()
        let old = activeSession
        activeSession = nil
        metalView?.session = nil
        Task.detached { old?.stop() }
        await cleanupAfterConnectFailure(cancelRemoteStream: launchedRemoteStream)
        setError(title, detail: detail)
    }

    private func cleanupAfterConnectFailure(cancelRemoteStream: Bool) async {
        cancelWatchdogs()
        eventStreamTask?.cancel()
        eventStreamTask = nil
        stopRecordingTimer()
        isRecording = false
        recordingElapsedSeconds = 0
        isMediaExporting = false
        heartbeatTimer?.invalidate()
        privacyEnabled = nil
        privacyBusy = false
        privacyMessage = nil
        let old = activeSession
        activeSession = nil
        metalView?.session = nil
        let pendingRecordingURL = claimPendingRecordingForTeardown()
        if let old {
            Task.detached { [weak self] in
                old.stop()
                if let pendingRecordingURL {
                    await old.bridge.waitForPendingRecorderExports(timeoutSeconds: 15.0)
                    if FileManager.default.fileExists(atPath: pendingRecordingURL.path) {
                        let res = await IOSPhotoLibrarySaver.saveVideoFile(at: pendingRecordingURL, deleteSourceAfter: true)
                        await MainActor.run { [weak self] in
                            guard let self, !self.isClosing else { return }
                            if case .saved = res {
                                self.showToast("断连前录制的视频已自动保存至系统相册", duration: 3.8)
                            }
                        }
                    }
                }
            }
        } else if let pendingRecordingURL {
            Task.detached {
                await StreamCoreBridge.shared.waitForPendingRecorderExports(timeoutSeconds: 15.0)
                if FileManager.default.fileExists(atPath: pendingRecordingURL.path) {
                    _ = await IOSPhotoLibrarySaver.saveVideoFile(at: pendingRecordingURL, deleteSourceAfter: true)
                }
            }
        }
        if cancelRemoteStream, let gsClient {
            launchedRemoteStream = false
            await gsClient.cancelSession(host: targetHost)
        }
        if let pClient = peerClient, let pCtx = peerContext {
            await privacyWrite?.value
            if needsPrivacyCleanup {
                let result = await pClient.setPrivacyScreen(targetHost: targetHost, agentPort: pCtx.agentPort, agentAuthKey: pCtx.agentAuthKey, enabled: false)
                needsPrivacyCleanup = !result.ok || result.enabled
            }
            if displayOverrideApplied || displayApplyAttempted {
                displayOverrideApplied = false
                displayApplyAttempted = false
                _ = await pClient.restoreDisplayMode(
                    targetHost: targetHost,
                    agentPort: pCtx.agentPort,
                    agentAuthKey: pCtx.agentAuthKey,
                    timeoutOverride: 3.0
                )
            }
        }
        await releasePeerLock()
        await releaseSyncLock()
    }

    private func attachCallbacks(to session: NativeStreamSession, generation: Int) {
        session.onStageChanged = { [weak self] stage, name in
            Task { @MainActor [weak self] in
                guard let self, !self.isStale(generation) else { return }
                self.setConnecting("正在连接 \(self.device.name)", detail: "握手阶段 \(stage)：\(name)")
            }
        }

        session.onConnected = { [weak self] in
            Task { @MainActor [weak self] in
                guard let self, !self.isStale(generation) else { return }
                self.connectWatchdogTask?.cancel()
                self.connectWatchdogTask = nil
                self.armFirstFrameWatchdog(generation: generation)
                self.connectionHealth = .healthy
                self.statusDotColor = Color(hex: 0x30D158)
                self.showStatusCard = false
                if self.needsPrivacyCleanup || self.activeSheet == .privacy {
                    self.refreshPrivacy()
                }
                self.metalView?.focusHardwareKeyboard()
                let hint = self.isUsingDynamicIslandMode
                    ? "轻点灵动岛查看延迟，长按展开控制栏"
                    : "拖动悬浮胶囊可停靠四边"
                if self.isPublicRelay {
                    self.showToast("已通过公共中继连通（带宽受限），如卡顿可在画质菜单一键切「省流」预设", duration: 4.5)
                } else {
                    self.showToast("已连接 · \(self.touchMode.displayName) · \(hint)")
                }
            }
        }

        session.onDisconnected = { [weak self] code, message in
            Task { @MainActor [weak self] in
                guard let self, !self.isStale(generation) else { return }
                self.clearStickyModifiers()
                await self.cleanupAfterConnectFailure(cancelRemoteStream: false)
                self.connectionHealth = .disconnected
                self.statusDotColor = Color(hex: 0xFF453A)
                let title = code == 0 ? "远控会话已结束" : "远控连接已断开 (\(code))"
                self.setError(title, detail: message)
            }
        }

        session.onConnectionQualityChanged = { [weak self] isPoor in
            Task { @MainActor [weak self] in
                guard let self, !self.isStale(generation) else { return }
                self.connectionHealth = isPoor ? .warning : .healthy
                self.statusDotColor = isPoor ? Color(hex: 0xFF9F0A) : Color(hex: 0x30D158)
                if isPoor {
                    self.showToast("网络波动较大，建议在「画质」中降低码率")
                }
            }
        }

        session.onStatsUpdated = { [weak self] metrics in
            Task { @MainActor [weak self] in
                guard let self, !self.isStale(generation) else { return }
                self.latestMetrics = metrics
                if !self.firstFrameReceived && (metrics.renderedFps > 0 || metrics.receivedFps > 0) {
                    self.firstFrameReceived = true
                    self.cancelWatchdogs()
                }
                let poor = metrics.rttMs > 120 || metrics.droppedFrames > 20
                self.connectionHealth = poor ? .warning : .healthy
                self.statusDotColor = poor ? Color(hex: 0xFF9F0A) : Color(hex: 0x30D158)
            }
        }

        session.onRecorderEvent = { [weak self] event in
            Task { @MainActor [weak self] in
                self?.handleRecorderEvent(event, generation: generation)
            }
        }
    }

    private func isStale(_ generation: Int) -> Bool {
        isClosing || generation != connectionGeneration
    }

    // MARK: - Quick Controls Actions

    public func cancelActiveTouchInteraction() {
        metalView?.cancelActiveTouchInteraction()
    }

    public func toggleTouchMode() {
        metalView?.cancelActiveTouchInteraction()
        touchMode = (touchMode == .trackpad) ? .directTouch : .trackpad
        showToast("已切换至「\(touchMode.displayName)」")
    }

    public func toggleImeKeyboard() {
        metalView?.cancelActiveTouchInteraction()
        let nextActive = !isImeKeyboardActive
        if nextActive && isHotkeyStripVisible {
            isHotkeyStripVisible = false
            clearStickyModifiers()
        }
        isImeKeyboardActive = nextActive
        metalView?.setImeKeyboardVisible(nextActive)
    }

    public func toggleHotkeyStrip() {
        metalView?.cancelActiveTouchInteraction()
        if isHotkeyStripVisible {
            closeHotkeyStrip()
        } else {
            if isImeKeyboardActive {
                isImeKeyboardActive = false
                metalView?.setImeKeyboardVisible(false)
            }
            isHotkeyStripVisible = true
        }
    }

    public func closeHotkeyStrip() {
        isHotkeyStripVisible = false
        clearStickyModifiers()
    }

    public func switchFromShortcutPanelToSystemKeyboard() {
        metalView?.cancelActiveTouchInteraction()
        isHotkeyStripVisible = false
        clearStickyModifiers()
        isImeKeyboardActive = true
        metalView?.setImeKeyboardVisible(true)
    }

    public func switchFromSystemKeyboardToShortcutPanel() {
        metalView?.cancelActiveTouchInteraction()
        if isImeKeyboardActive {
            isImeKeyboardActive = false
            metalView?.setImeKeyboardVisible(false)
        }
        isHotkeyStripVisible = true
    }

    public func clearStickyModifiers() {
        if stickyModifiers.hasAny {
            stickyModifiers.reset()
        }
    }

    public func toggleStickyCtrl() {
        triggerKeyTapHaptic()
        stickyModifiers.ctrl.toggle()
    }

    public func toggleStickyAlt() {
        triggerKeyTapHaptic()
        stickyModifiers.alt.toggle()
    }

    public func toggleStickyShift() {
        triggerKeyTapHaptic()
        stickyModifiers.shift.toggle()
    }

    public func toggleStickyWin() {
        triggerKeyTapHaptic()
        stickyModifiers.win.toggle()
    }

    public func sendVirtualKey(vkCode: Int16, isExtended: Bool = false) {
        triggerKeyTapHaptic()
        IOSKeyMapper.sendVirtualKeyWithStickyModifiers(
            session: activeSession,
            vkCode: vkCode,
            isExtended: isExtended,
            sticky: &stickyModifiers
        )
    }

    public func sendKeyCombo(_ combo: MobileKeyComboDescriptor) {
        triggerKeyTapHaptic()
        let extraSummary = stickyModifiers.summaryText
        let canSend = (activeSession?.isStarted == true)
        IOSKeyMapper.sendKeyCombo(
            session: activeSession,
            combo: combo,
            sticky: &stickyModifiers
        )
        guard canSend else { return }
        if extraSummary.isEmpty {
            showToast("已发送：\(combo.label) (\(combo.keycapSubtitle))", duration: 1.4)
        } else {
            showToast("已发送：\(extraSummary) + \(combo.keycapSubtitle)", duration: 1.4)
        }
    }

    public func sendFunctionKey(_ key: MobileFunctionKeyDescriptor) {
        triggerKeyTapHaptic()
        let stickySummary = stickyModifiers.summaryText
        let canSend = (activeSession?.isStarted == true)
        IOSKeyMapper.sendFunctionKey(
            session: activeSession,
            key: key,
            sticky: &stickyModifiers
        )
        guard canSend, !stickySummary.isEmpty else { return }
        showToast("已发送：\(stickySummary)+\(key.label)", duration: 1.4)
    }

    public func sendHotkey(_ id: Int32, label: String) {
        triggerKeyTapHaptic()
        clearStickyModifiers()
        guard let session = activeSession, session.isStarted else { return }
        session.sendHotkey(id)
        showToast("已发送组合键：\(label)", duration: 1.4)
    }

    private func triggerKeyTapHaptic() {
        keyTapHaptic.impactOccurred()
    }

    public func toggleMute() {
        isMuted.toggle()
        activeSession?.setAudioMuted(isMuted)
        showToast(isMuted ? "已静音" : "已恢复声音")
    }

    public func toggleHud() {
        isHudVisible.toggle()
    }

    public func applyLiveSharpening(_ percent: Int) {
        let clamped = min(max(percent, 0), 100)
        draftOptions.sharpeningPercent = clamped
        currentOptions.sharpeningPercent = clamped
        activeSession?.setSharpening(clamped)
        metalView?.sharpeningNormalized = Float(clamped) / 100.0
        onStreamOptionsChanged?(currentOptions)
    }

    public func applyDraftQualityAndReconnect() {
        let normalized = StreamOptions.normalize(draftOptions)
        currentOptions = normalized
        onStreamOptionsChanged?(normalized)
        activeSheet = nil
        showToast("正在应用画质 \(normalized.width)×\(normalized.height) @ \(normalized.fps)fps…")
        startOrReconnect(cancelExisting: true)
    }

    public func applyLowBitrateRelayPreset() {
        let saver = StreamOptions.fromPreset(.saver)
        draftOptions = saver
        currentOptions = saver
        onStreamOptionsChanged?(saver)
        activeSheet = nil
        showToast("正在切换省流预设（\(saver.width)×\(saver.height) @ \(saver.fps)fps · \(saver.bitrateMbps) Mbps）…")
        startOrReconnect(cancelExisting: true)
    }

    public func restoreRemoteResolution() async {
        guard let pCtx = peerContext, let pClient = peerClient else { return }
        let res = await pClient.restoreDisplayMode(targetHost: targetHost, agentPort: pCtx.agentPort, agentAuthKey: pCtx.agentAuthKey)
        if res.ok {
            displayOverrideApplied = false
            showToast(res.message ?? "已恢复远程显示器原分辨率")
        } else {
            showToast(res.message ?? "恢复远程分辨率失败")
        }
    }

    public func setAutoMatchResolution(_ enabled: Bool) {
        autoMatchResolution = enabled
        onSessionPrefsChanged?(autoMatchResolution, clipboardSyncEnabled)
    }

    func openPrivacySheet() {
        activeSheet = .privacy
        refreshPrivacy()
        Task { await refreshRemotePrivacyTheme() }
    }

    // MARK: - Instant Replay, Manual Recording & Lossless PNG Screenshot (Saved to Photos)

    public var formattedRecordingDuration: String {
        let m = recordingElapsedSeconds / 60
        let s = recordingElapsedSeconds % 60
        return String(format: "%02d:%02d", m, s)
    }

    public func updateReplayConfigLive(enabled: Bool, durationSeconds: Int? = nil) {
        replayBufferEnabled = enabled
        if let durationSeconds {
            replayDurationSeconds = AppSettings.normalizeReplayDurationSeconds(durationSeconds)
        }
        onReplayPrefsChanged?(replayBufferEnabled, replayDurationSeconds, replayMaxMemoryMb)
        if let session = activeSession, session.isStarted {
            _ = session.setReplayConfig(
                enabled: replayBufferEnabled,
                durationSec: replayDurationSeconds,
                maxMemoryMb: replayMaxMemoryMb
            )
        }
        showToast(
            replayBufferEnabled
                ? "即时回放缓冲已开启（\(replayDurationSeconds) 秒）"
                : "即时回放缓冲已关闭"
        )
    }

    public func captureOriginalScreenshot() {
        guard let session = activeSession, session.isStarted else {
            showToast("请等待串流连接成功后再截图")
            return
        }
        guard session.isRecorderAvailable else {
            showToast("当前原生内核版本暂不支持原画截图")
            return
        }
        guard let tmpURL = Self.makeTempMediaURL(prefix: "RemoteDesk_Shot", ext: "png") else {
            showToast("无法创建临时截图目录")
            return
        }
        triggerKeyTapHaptic()
        let rc = session.captureScreenshot(to: tmpURL.path)
        if rc != RecorderErrorCode.ok.rawValue {
            try? FileManager.default.removeItem(at: tmpURL)
            showToast(RecorderErrorCode(rawValue: rc)?.localizedDescription ?? "截图失败（错误码 \(rc)）")
        }
    }

    public func saveInstantReplay() {
        guard let session = activeSession, session.isStarted else {
            showToast("请等待串流连接成功后再保存回放")
            return
        }
        guard session.isRecorderAvailable else {
            showToast("当前原生内核版本暂不支持即时回放")
            return
        }
        if !replayBufferEnabled {
            updateReplayConfigLive(enabled: true)
            showToast("已开启 \(replayDurationSeconds) 秒即时回放缓冲，请稍候片刻再保存", duration: 3.8)
            return
        }
        guard !isMediaExporting else {
            showToast("正在导出媒体文件，请稍候")
            return
        }
        guard let tmpURL = Self.makeTempMediaURL(prefix: "RemoteDesk_Replay", ext: "mp4") else {
            showToast("无法创建临时回放目录")
            return
        }
        triggerKeyTapHaptic()
        isMediaExporting = true
        let rc = session.saveReplay(to: tmpURL.path)
        if rc != RecorderErrorCode.ok.rawValue {
            isMediaExporting = false
            try? FileManager.default.removeItem(at: tmpURL)
            showToast(RecorderErrorCode(rawValue: rc)?.localizedDescription ?? "保存回放失败（错误码 \(rc)）")
        } else {
            showToast("正在导出最近 \(replayDurationSeconds) 秒回放…", duration: 4.0)
        }
    }

    public func toggleManualRecording() {
        guard let session = activeSession, session.isStarted else {
            showToast("请等待串流连接成功后再录制")
            return
        }
        guard session.isRecorderAvailable else {
            showToast("当前原生内核版本暂不支持录屏")
            return
        }
        triggerKeyTapHaptic()

        if isRecording {
            isMediaExporting = true
            let rc = session.stopRecording()
            if rc != RecorderErrorCode.ok.rawValue {
                isMediaExporting = false
                showToast(RecorderErrorCode(rawValue: rc)?.localizedDescription ?? "停止录制失败（错误码 \(rc)）")
            } else {
                showToast("正在封装录屏 MP4…", duration: 4.0)
            }
            return
        }

        guard let tmpURL = Self.makeTempMediaURL(prefix: "RemoteDesk_Rec", ext: "mp4") else {
            showToast("无法创建临时录制目录")
            return
        }
        let rc = session.startRecording(to: tmpURL.path)
        if rc == RecorderErrorCode.ok.rawValue {
            activeRecordingTempURL = tmpURL
            isRecording = true
            recordingElapsedSeconds = 0
            startRecordingTimer()
            showToast("已开始零重编码录屏，结束后将自动存入系统相册")
        } else {
            try? FileManager.default.removeItem(at: tmpURL)
            showToast(RecorderErrorCode(rawValue: rc)?.localizedDescription ?? "开始录制失败（错误码 \(rc)）")
        }
    }

    private func claimPendingRecordingForTeardown() -> URL? {
        guard let url = activeRecordingTempURL else { return nil }
        activeRecordingTempURL = nil
        teardownClaimedRecordingPaths.insert(url.standardizedFileURL.path)
        return url
    }

    private func handleRecorderEvent(_ event: RecorderEvent, generation: Int) {
        let fileURL = event.outputPath.isEmpty ? nil : URL(fileURLWithPath: event.outputPath)
        let standardizedPath = fileURL?.standardizedFileURL.path

        // If teardown already claimed this recording path, let the teardown task import & clean it up.
        if let standardizedPath, teardownClaimedRecordingPaths.contains(standardizedPath) {
            return
        }

        guard !isStale(generation) else {
            if event.eventType == .recordingStopped, event.isSuccess, let fileURL {
                if let standardizedPath, activeRecordingTempURL?.standardizedFileURL.path == standardizedPath {
                    activeRecordingTempURL = nil
                }
                Task.detached {
                    if FileManager.default.fileExists(atPath: fileURL.path) {
                        _ = await IOSPhotoLibrarySaver.saveVideoFile(at: fileURL, deleteSourceAfter: true)
                    }
                }
                return
            }
            if let fileURL {
                try? FileManager.default.removeItem(at: fileURL)
            }
            return
        }

        switch event.eventType {
        case .screenshotSaved:
            guard event.isSuccess, let fileURL else {
                if let fileURL { try? FileManager.default.removeItem(at: fileURL) }
                let msg = event.message.isEmpty
                    ? (RecorderErrorCode(rawValue: event.errorCode)?.localizedDescription ?? "截图保存失败")
                    : event.message
                showToast("原画截图失败：\(msg)")
                return
            }
            Task { @MainActor [weak self] in
                let result = await IOSPhotoLibrarySaver.saveImageFile(at: fileURL, deleteSourceAfter: true)
                guard let self, !self.isStale(generation) else { return }
                switch result {
                case .saved:
                    self.alertHaptic.notificationOccurred(.success)
                    self.showToast("原画截图已保存至系统相册")
                case .permissionDenied:
                    self.photoPermissionAlertMessage = "未获得「添加照片」权限，无法将原画截图保存到系统相册。请前往系统设置开启照片写入权限。"
                case .failed(let err):
                    self.showToast(err)
                }
            }

        case .replaySaved:
            isMediaExporting = false
            guard event.isSuccess, let fileURL else {
                if let fileURL { try? FileManager.default.removeItem(at: fileURL) }
                let msg = event.message.isEmpty
                    ? (RecorderErrorCode(rawValue: event.errorCode)?.localizedDescription ?? "回放导出失败")
                    : event.message
                showToast("保存回放失败：\(msg)")
                return
            }
            let secText = String(format: "%.1f秒", Double(event.durationMs) / 1000.0)
            Task { @MainActor [weak self] in
                let result = await IOSPhotoLibrarySaver.saveVideoFile(at: fileURL, deleteSourceAfter: true)
                guard let self, !self.isStale(generation) else { return }
                switch result {
                case .saved:
                    self.alertHaptic.notificationOccurred(.success)
                    self.showToast("即时回放（\(secText)）已保存至系统相册", duration: 3.8)
                case .permissionDenied:
                    self.photoPermissionAlertMessage = "未获得「添加照片」权限，无法将即时回放保存到系统相册。请前往系统设置开启照片写入权限。"
                case .failed(let err):
                    self.showToast(err)
                }
            }

        case .recordingStopped:
            isMediaExporting = false
            isRecording = false
            stopRecordingTimer()
            recordingElapsedSeconds = 0
            if let standardizedPath, activeRecordingTempURL?.standardizedFileURL.path == standardizedPath {
                activeRecordingTempURL = nil
            }
            guard event.isSuccess, let fileURL else {
                if let fileURL { try? FileManager.default.removeItem(at: fileURL) }
                let msg = event.message.isEmpty
                    ? (RecorderErrorCode(rawValue: event.errorCode)?.localizedDescription ?? "录屏封装失败")
                    : event.message
                showToast("录屏保存失败：\(msg)")
                return
            }
            let secText = String(format: "%.1f秒", Double(event.durationMs) / 1000.0)
            Task { @MainActor [weak self] in
                let result = await IOSPhotoLibrarySaver.saveVideoFile(at: fileURL, deleteSourceAfter: true)
                guard let self, !self.isStale(generation) else { return }
                switch result {
                case .saved:
                    self.alertHaptic.notificationOccurred(.success)
                    self.showToast("录屏视频（\(secText)）已保存至系统相册", duration: 3.8)
                case .permissionDenied:
                    self.photoPermissionAlertMessage = "未获得「添加照片」权限，无法将录屏视频保存到系统相册。请前往系统设置开启照片写入权限。"
                case .failed(let err):
                    self.showToast(err)
                }
            }

        case .error:
            isMediaExporting = false
            if let standardizedPath, activeRecordingTempURL?.standardizedFileURL.path == standardizedPath {
                activeRecordingTempURL = nil
            }
            if let fileURL { try? FileManager.default.removeItem(at: fileURL) }
            if let status = activeSession?.getRecorderStatus() {
                isRecording = status.isRecording
                if !status.isRecording { stopRecordingTimer() }
            }
            let msg = event.message.isEmpty
                ? (RecorderErrorCode(rawValue: event.errorCode)?.localizedDescription ?? "媒体导出异常")
                : event.message
            showToast("录制/截图异常：\(msg)")
        }
    }

    private func startRecordingTimer() {
        stopRecordingTimer()
        recordingTimer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
            Task { @MainActor [weak self] in
                guard let self, self.isRecording else { return }
                self.recordingElapsedSeconds += 1
            }
        }
    }

    private func stopRecordingTimer() {
        recordingTimer?.invalidate()
        recordingTimer = nil
    }

    private static func makeTempMediaURL(prefix: String, ext: String) -> URL? {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("RemoteDeskMedia", isDirectory: true)
        do {
            try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        } catch {
            return nil
        }
        let fmt = DateFormatter()
        fmt.locale = Locale(identifier: "en_US_POSIX")
        fmt.dateFormat = "yyyyMMdd_HHmmss"
        let stamp = fmt.string(from: Date())
        let suffix = UUID().uuidString.prefix(6).lowercased()
        return dir.appendingPathComponent("\(prefix)_\(stamp)_\(suffix).\(ext)")
    }

    // MARK: - Privacy 2.0 Remote Theme Switching & SSE Intrusion Stream

    public func refreshRemotePrivacyTheme() async {
        guard let pCtx = peerContext, let pClient = peerClient else { return }
        let gen = connectionGeneration
        let (ok, theme, _) = await pClient.getPrivacyTheme(
            targetHost: targetHost,
            agentPort: pCtx.agentPort,
            agentAuthKey: pCtx.agentAuthKey
        )
        guard !isStale(gen) else { return }
        if let theme {
            remotePrivacyTheme = theme
            remoteThemeModeDraft = theme.mode
            remoteThemeIdDraft = PrivacyThemeIds.normalizeThemeIdOrDefault(theme.themeId)
            remoteThemeSubModeDraft = theme.subMode ?? PrivacyThemeIds.defaultSubMode(for: remoteThemeIdDraft)
            remoteThemeTitleDraft = theme.title ?? ""
            remoteThemeSubtitleDraft = theme.subtitle ?? ""
            remoteThemeCountdownMinutesDraft = theme.countdownMinutes
        } else if !ok {
            remotePrivacyTheme = PrivacyThemeConfigDto(
                supported: false,
                error: PrivacyBackgroundConstants.errorUnsupportedHost,
                message: "目标主机版本较旧，不支持动态伪装皮肤。"
            )
        }
    }

    public func selectRemotePrivacyThemeId(_ themeId: String) {
        let normalized = PrivacyThemeIds.normalizeThemeIdOrDefault(themeId)
        remoteThemeIdDraft = normalized
        remoteThemeSubModeDraft = PrivacyThemeIds.defaultSubMode(for: normalized)
        remoteThemeModeDraft = .builtInTheme
    }

    public func applyRemotePrivacyTheme(resetCountdown: Bool = false) async {
        guard let pCtx = peerContext, let pClient = peerClient, !isRemotePrivacyThemeBusy else { return }
        let gen = connectionGeneration
        isRemotePrivacyThemeBusy = true
        defer { isRemotePrivacyThemeBusy = false }

        let req = PrivacyThemeUpdateRequestDto(
            mode: remoteThemeModeDraft,
            themeId: remoteThemeIdDraft,
            title: remoteThemeTitleDraft,
            subtitle: remoteThemeSubtitleDraft,
            countdownMinutes: remoteThemeCountdownMinutesDraft,
            subMode: remoteThemeSubModeDraft,
            resetCountdown: resetCountdown
        )
        let res = await pClient.setPrivacyTheme(
            targetHost: targetHost,
            agentPort: pCtx.agentPort,
            agentAuthKey: pCtx.agentAuthKey,
            request: req
        )
        guard !isStale(gen) else { return }

        if res.ok, let theme = res.theme {
            remotePrivacyTheme = theme
            remoteThemeModeDraft = theme.mode
            remoteThemeIdDraft = PrivacyThemeIds.normalizeThemeIdOrDefault(theme.themeId)
            remoteThemeSubModeDraft = theme.subMode ?? PrivacyThemeIds.defaultSubMode(for: remoteThemeIdDraft)
            remoteThemeTitleDraft = theme.title ?? ""
            remoteThemeSubtitleDraft = theme.subtitle ?? ""
            remoteThemeCountdownMinutesDraft = theme.countdownMinutes
            showToast(res.message ?? "已实时切换远程防窥伪装皮肤")
        } else if res.ok {
            showToast(res.message ?? "已实时切换远程防窥伪装皮肤")
        } else {
            showToast(res.message ?? "切换防窥伪装皮肤失败")
        }
    }

    public func dismissIntrusionAlert() {
        activeIntrusionAlert = nil
    }

    private func startEventStream(generation: Int) {
        eventStreamTask?.cancel()
        eventStreamTask = nil
        guard let pCtx = peerContext, let pClient = peerClient else { return }

        let host = targetHost
        let expectedDeviceKey = lockContext?.targetDeviceKey?.trimmingCharacters(in: .whitespacesAndNewlines)
        let expectedSessionId = sessionId

        eventStreamTask = Task.detached { [weak self] in
            var backoffSeconds: UInt64 = 2
            while !Task.isCancelled {
                let res = await pClient.subscribeEvents(
                    targetHost: host,
                    agentPort: pCtx.agentPort,
                    agentAuthKey: pCtx.agentAuthKey,
                    onEvent: { envelope in
                        await MainActor.run { [weak self] in
                            guard let self,
                                  !self.isStale(generation),
                                  self.currentSessionId == expectedSessionId else { return }
                            if let expectedKey = expectedDeviceKey, !expectedKey.isEmpty,
                               let incomingKey = envelope.deviceKey?.trimmingCharacters(in: .whitespacesAndNewlines),
                               !incomingKey.isEmpty,
                               expectedKey.caseInsensitiveCompare(incomingKey) != .orderedSame {
                                return
                            }
                            self.handleAgentEvent(envelope)
                        }
                    }
                )

                if Task.isCancelled { break }
                if !res.ok && (res.statusCode == 404 || res.statusCode == 501 || res.statusCode == 401) {
                    break
                }

                let shouldStop = await MainActor.run { [weak self] () -> Bool in
                    guard let self else { return true }
                    return self.isStale(generation)
                }
                if shouldStop { break }

                try? await Task.sleep(nanoseconds: backoffSeconds * 1_000_000_000)
                backoffSeconds = min(15, backoffSeconds * 2)
            }
        }
    }

    private func handleAgentEvent(_ envelope: AgentEventEnvelopeDto) {
        let type = envelope.eventType.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let intrusion = envelope.intrusion
        let timeStr = Self.formatEventTime(envelope.occurredAtUtc)

        switch type {
        case AgentEventTypes.privacyForceDismissed:
            let nextPrivacy = intrusion?.privacyEnabled ?? false
            privacyEnabled = nextPrivacy
            needsPrivacyCleanup = nextPrivacy
            let autoLocked = intrusion?.autoLocked ?? false
            let fallbackDetail = autoLocked
                ? "被控端本地按快捷键强行解除了防窥，已自动锁屏（\(timeStr)）。"
                : "被控端本地按快捷键强行解除了防窥，胶囊状态已同步关闭（\(timeStr)）。"
            activeIntrusionAlert = MobileIntrusionAlert(
                eventType: AgentEventTypes.privacyForceDismissed,
                title: autoLocked ? "防窥已被强解（已锁屏）" : "防窥已被本地强行解除",
                detail: (intrusion?.message?.isEmpty == false) ? "\(intrusion!.message!)（\(timeStr)）" : fallbackDetail,
                isHighSeverity: true,
                autoLocked: autoLocked,
                occurredAtUtc: envelope.occurredAtUtc
            )
            alertHaptic.notificationOccurred(.error)

        case AgentEventTypes.physicalInputDetected:
            let kindLabel = PrivacyIntrusionInputKinds.displayName(for: intrusion?.inputKind ?? "")
            let fallbackDetail = "检测到有人在被控主机本地触碰了物理\(kindLabel)（\(timeStr)）。"
            activeIntrusionAlert = MobileIntrusionAlert(
                eventType: AgentEventTypes.physicalInputDetected,
                title: "入侵预警：本地物理\(kindLabel)触碰",
                detail: (intrusion?.message?.isEmpty == false) ? "\(intrusion!.message!)（\(timeStr)）" : fallbackDetail,
                isHighSeverity: false,
                autoLocked: intrusion?.autoLocked ?? false,
                occurredAtUtc: envelope.occurredAtUtc
            )
            alertHaptic.notificationOccurred(.warning)

        default:
            break
        }
    }

    private static func formatEventTime(_ unixSeconds: Int64) -> String {
        guard unixSeconds > 0 else { return "刚刚" }
        let fmt = DateFormatter()
        fmt.locale = Locale(identifier: "en_US_POSIX")
        fmt.dateFormat = "HH:mm:ss"
        return fmt.string(from: Date(timeIntervalSince1970: TimeInterval(unixSeconds)))
    }

    func refreshPrivacy() { updatePrivacy(target: nil) }

    func setPrivacyScreen(_ enabled: Bool) { updatePrivacy(target: enabled) }

    private func updatePrivacy(target: Bool?) {
        guard let pCtx = peerContext, let pClient = peerClient, let session = activeSession,
              !isClosing, !showStatusCard, !privacyBusy else { return }
        let generation = connectionGeneration
        let previousWrite = privacyWrite
        if target == true { needsPrivacyCleanup = true }
        privacyEnabled = nil
        privacyBusy = true
        privacyMessage = nil
        // A submitted write must finish before disconnect sends the final disable.
        let operation = Task { @MainActor [weak self] in
            await previousWrite?.value
            guard let self, !self.isStale(generation), self.activeSession === session else { return }
            var failure: String?
            if let target {
                let result = await pClient.setPrivacyScreen(
                    targetHost: self.targetHost, agentPort: pCtx.agentPort, agentAuthKey: pCtx.agentAuthKey, enabled: target
                )
                guard !self.isStale(generation), self.activeSession === session else { return }
                if result.ok {
                    self.privacyEnabled = result.enabled
                    self.needsPrivacyCleanup = result.enabled
                    self.privacyBusy = false
                    return
                }
                failure = result.message ?? "切换防窥失败，请刷新状态。"
            }

            // Refresh and recovery after a lost response are both read-only.
            let probe = await pClient.getDisplayState(
                targetHost: self.targetHost, agentPort: pCtx.agentPort, agentAuthKey: pCtx.agentAuthKey
            )
            guard !self.isStale(generation), self.activeSession === session else { return }
            let observed = probe.ok ? probe.display?.privacyEnabled : nil
            self.privacyEnabled = observed
            if let observed { self.needsPrivacyCleanup = observed }
            if let failure, observed != target {
                self.privacyMessage = failure
            } else if !probe.ok {
                self.privacyMessage = probe.error ?? "无法读取防窥状态，请重试。"
            } else if observed == nil {
                self.privacyMessage = "电脑未返回防窥状态，请勿假定屏幕已遮挡。"
            }
            self.privacyBusy = false
        }
        if target != nil { privacyWrite = operation }
    }

    public func requestPowerAction(_ action: String, label: String) {
        if action == "lock" {
            Task { await executeConfirmedPowerAction(action: action, label: label) }
        } else {
            pendingPowerAlertAction = (action, label)
        }
    }

    public func executeConfirmedPowerAction(action: String, label: String) async {
        guard let pCtx = peerContext, let pClient = peerClient else { return }
        let res = await pClient.executePowerAction(targetHost: targetHost, agentPort: pCtx.agentPort, agentAuthKey: pCtx.agentAuthKey, action: action)
        showToast(res.message ?? (res.ok ? "已发送电源指令：\(label)" : "执行电源指令失败"))
    }

    // MARK: - Bidirectional Text Clipboard Sync (UIPasteboard w/ Echo Suppression)

    public func toggleClipboardAutoSync() {
        clipboardSyncEnabled.toggle()
        onSessionPrefsChanged?(autoMatchResolution, clipboardSyncEnabled)
        if clipboardSyncEnabled && hasPeerChannel {
            startClipboardTimer()
            showToast("自动双向剪贴板同步已开启")
        } else {
            clipboardTimer?.invalidate()
            showToast("自动剪贴板同步已暂停")
        }
    }

    public func pushClipboardToRemote() async {
        guard let pCtx = peerContext, let pClient = peerClient else {
            showToast("当前会话未启用守护通道，无法推送剪贴板")
            return
        }
        guard let text = UIPasteboard.general.string, !text.isEmpty, text.count <= Self.maxClipboardTextLength else {
            showToast("本机剪贴板暂无文本内容")
            return
        }
        let sha = CryptoHexHelpers.sha256Hex(Data(text.utf8))
        let res = await pClient.setClipboard(
            targetHost: targetHost,
            agentPort: pCtx.agentPort,
            agentAuthKey: pCtx.agentAuthKey,
            payload: AgentClipboardSetRequestDto(kind: "text", text: text)
        )
        if res.ok {
            lastClipboardSha256 = res.sha256 ?? sha
            lastLocalPasteboardChangeCount = UIPasteboard.general.changeCount
            showToast("已推送本机剪贴板文本至远程主机")
        } else {
            showToast(res.message ?? "推送剪贴板失败")
        }
    }

    public func pullClipboardFromRemote() async {
        guard let pCtx = peerContext, let pClient = peerClient else {
            showToast("当前会话未启用守护通道，无法拉取剪贴板")
            return
        }
        let (ok, remoteClip, err) = await pClient.getClipboard(targetHost: targetHost, agentPort: pCtx.agentPort, agentAuthKey: pCtx.agentAuthKey)
        guard ok, let clip = remoteClip else {
            showToast(err ?? "读取远程剪贴板失败")
            return
        }
        guard clip.kind == "text", let text = clip.text, !text.isEmpty, text.count <= Self.maxClipboardTextLength else {
            showToast("远程主机剪贴板暂无文本内容")
            return
        }
        let sha = clip.sha256 ?? CryptoHexHelpers.sha256Hex(Data(text.utf8))
        lastClipboardSha256 = sha
        UIPasteboard.general.string = text
        lastLocalPasteboardChangeCount = UIPasteboard.general.changeCount
        showToast("已拉取远程文本至本机剪贴板")
    }

    private func startClipboardTimer() {
        clipboardTimer?.invalidate()
        lastLocalPasteboardChangeCount = UIPasteboard.general.changeCount
        clipboardTimer = Timer.scheduledTimer(withTimeInterval: 1.5, repeats: true) { [weak self] _ in
            Task { @MainActor [weak self] in
                await self?.clipboardSyncTick()
            }
        }
    }

    private func clipboardSyncTick() async {
        guard clipboardSyncEnabled, !isClosing, !clipboardPollInFlight,
              let pCtx = peerContext, let pClient = peerClient else { return }
        clipboardPollInFlight = true
        defer { clipboardPollInFlight = false }

        let pb = UIPasteboard.general
        if pb.changeCount != lastLocalPasteboardChangeCount {
            lastLocalPasteboardChangeCount = pb.changeCount
            if pb.hasStrings, let text = pb.string, !text.isEmpty, text.count <= Self.maxClipboardTextLength {
                let sha = CryptoHexHelpers.sha256Hex(Data(text.utf8))
                if sha != lastClipboardSha256 {
                    let res = await pClient.setClipboard(
                        targetHost: targetHost,
                        agentPort: pCtx.agentPort,
                        agentAuthKey: pCtx.agentAuthKey,
                        payload: AgentClipboardSetRequestDto(kind: "text", text: text)
                    )
                    if res.ok {
                        lastClipboardSha256 = res.sha256 ?? sha
                    }
                }
            }
            return
        }

        let (ok, remoteClip, _) = await pClient.getClipboard(targetHost: targetHost, agentPort: pCtx.agentPort, agentAuthKey: pCtx.agentAuthKey)
        guard ok, let clip = remoteClip,
              clip.kind == "text",
              let text = clip.text, !text.isEmpty, text.count <= Self.maxClipboardTextLength else {
            return
        }
        let sha = clip.sha256 ?? CryptoHexHelpers.sha256Hex(Data(text.utf8))
        guard sha != lastClipboardSha256 else { return }
        lastClipboardSha256 = sha
        pb.string = text
        lastLocalPasteboardChangeCount = pb.changeCount
    }

    // MARK: - Exclusive Session Lease Heartbeats

    private func acquireSyncLock() async -> (ok: Bool, error: String?) {
        guard let sClient = syncApiClient, let lCtx = lockContext,
              let url = lCtx.syncServerUrl, let tok = lCtx.syncSessionToken, let targetKey = lCtx.targetDeviceKey else {
            return (true, nil)
        }
        do {
            let res = try await sClient.acquireRemoteSession(
                serverUrl: url,
                sessionToken: tok,
                sessionId: sessionId,
                controllerDeviceKey: lCtx.localDeviceKey,
                targetDeviceKey: targetKey,
                expectedThumbprint: lCtx.syncServerCertThumbprint
            )
            if let devs = res.devices { lCtx.onSyncedDevicesUpdated?(devs) }
            if res.ok {
                syncLockAcquired = !res.unsupportedByServer
                return (true, nil)
            }
            return (false, res.message)
        } catch {
            return (true, nil)
        }
    }

    private func releaseSyncLock() async {
        guard syncLockAcquired, let sClient = syncApiClient, let lCtx = lockContext,
              let url = lCtx.syncServerUrl, let tok = lCtx.syncSessionToken else { return }
        syncLockAcquired = false
        _ = try? await sClient.releaseRemoteSession(
            serverUrl: url,
            sessionToken: tok,
            sessionId: sessionId,
            controllerDeviceKey: lCtx.localDeviceKey,
            expectedThumbprint: lCtx.syncServerCertThumbprint
        )
    }

    private func acquirePeerLock() async -> (ok: Bool, error: String?, unreachable: Bool) {
        guard let pClient = peerClient, let pCtx = peerContext else { return (true, nil, false) }
        let res = await pClient.claimSession(
            targetHost: targetHost,
            agentPort: pCtx.agentPort,
            agentAuthKey: pCtx.agentAuthKey,
            sessionId: sessionId,
            controllerDeviceKey: lockContext?.localDeviceKey ?? "",
            controllerName: lockContext?.localDeviceName ?? UIDevice.current.name,
            timeoutOverride: 4.0
        )
        if res.ok {
            peerLockAcquired = !res.unsupported
            return (true, nil, false)
        }
        if res.error == "NETWORK_ERROR" {
            return (true, nil, true)
        }
        return (false, res.message, false)
    }

    private func releasePeerLock() async {
        guard peerLockAcquired, let pClient = peerClient, let pCtx = peerContext else { return }
        peerLockAcquired = false
        await pClient.releaseSession(targetHost: targetHost, agentPort: pCtx.agentPort, agentAuthKey: pCtx.agentAuthKey, sessionId: sessionId)
    }

    private func startSessionHeartbeatTimer() {
        heartbeatTimer?.invalidate()
        heartbeatTimer = Timer.scheduledTimer(withTimeInterval: 15.0, repeats: true) { [weak self] _ in
            Task { @MainActor [weak self] in
                guard let self, !self.isClosing else { return }
                if self.syncLockAcquired, let sClient = self.syncApiClient, let lCtx = self.lockContext,
                   let url = lCtx.syncServerUrl, let tok = lCtx.syncSessionToken, let targetKey = lCtx.targetDeviceKey {
                    let res = try? await sClient.heartbeatRemoteSession(
                        serverUrl: url,
                        sessionToken: tok,
                        sessionId: self.sessionId,
                        controllerDeviceKey: lCtx.localDeviceKey,
                        targetDeviceKey: targetKey,
                        expectedThumbprint: lCtx.syncServerCertThumbprint
                    )
                    if let devs = res?.devices { lCtx.onSyncedDevicesUpdated?(devs) }
                }
                if self.peerLockAcquired, let pClient = self.peerClient, let pCtx = self.peerContext {
                    _ = await pClient.claimSession(
                        targetHost: self.targetHost,
                        agentPort: pCtx.agentPort,
                        agentAuthKey: pCtx.agentAuthKey,
                        sessionId: self.sessionId,
                        controllerDeviceKey: self.lockContext?.localDeviceKey ?? "",
                        controllerName: self.lockContext?.localDeviceName ?? UIDevice.current.name
                    )
                }
            }
        }
    }

    // MARK: - Status & Toast

    private func setConnecting(_ title: String, detail: String) {
        currentConnectStage = detail.isEmpty ? title : "\(title) · \(detail)"
        connectionHealth = .connecting
        statusDotColor = Color(hex: 0xFF9F0A)
        statusCardTitle = title
        statusCardDetail = detail
        statusCardShowRetry = false
        showStatusCard = true
    }

    private func setError(_ title: String, detail: String) {
        connectionHealth = .disconnected
        statusDotColor = Color(hex: 0xFF453A)
        statusCardTitle = title
        statusCardDetail = detail
        statusCardShowRetry = true
        showStatusCard = true
    }

    public func showToast(_ message: String, duration: TimeInterval = 3.0) {
        guard !message.isEmpty else { return }
        toastMessage = message
        toastTimer?.invalidate()
        toastTimer = Timer.scheduledTimer(withTimeInterval: min(max(duration, 1.0), 8.0), repeats: false) { [weak self] _ in
            Task { @MainActor [weak self] in
                self?.toastMessage = nil
            }
        }
    }
}

// MARK: - Fullscreen Remote Session SwiftUI View

public struct RemoteSessionView: View {
    @ObservedObject private var orientation = OrientationManager.shared
    @StateObject private var controller: MobileRemoteSessionController
    @Environment(\.dismiss) private var dismiss
    @Environment(\.scenePhase) private var scenePhase

    private let preferLandscapeOnStart: Bool
    private let preferredStatusDisplayMode: MobileSessionStatusDisplayMode
    private let initialSupportsDynamicIsland: Bool
    private let onCapsuleDockStateChanged: ((MobileCapsuleDockState) -> Void)?

    // Floating Capsule & Context-Aware Control Bar state
    @Namespace private var sessionGlassNamespace
    @State private var isCapsuleExpanded: Bool = false
    @State private var isCapsuleIdle: Bool = false
    @State private var capsuleDockState: MobileCapsuleDockState
    @State private var capsuleDragOffset: CGSize = .zero
    @State private var isDraggingCapsule: Bool = false
    @State private var idleTimerTask: Task<Void, Never>?

    // Live orientation & Dynamic Island status mode state
    @State private var currentInterfaceOrientation: MobileInterfaceOrientation = IOSDeviceHardwareInfo.currentInterfaceOrientation()
    @State private var isIslandPressing: Bool = false
    @State private var islandLongPressTriggered: Bool = false
    @State private var islandLongPressTask: Task<Void, Never>?
    @State private var showIslandQuickStatus: Bool = false
    @State private var islandQuickStatusTask: Task<Void, Never>?
    @State private var isIslandRingSettled: Bool = false
    @State private var islandRingSettleTask: Task<Void, Never>?
    @State private var isConnectingPulseHigh: Bool = false

    public init(
        launch: ActiveMobileSessionLaunch,
        initialTouchMode: IOSTouchMode,
        trackpadSensitivity: Double,
        initialHudVisible: Bool,
        preferLandscape: Bool,
        autoMatchResolution: Bool,
        autoSyncClipboard: Bool,
        replayBufferEnabled: Bool = false,
        replayDurationSeconds: Int = AppSettings.defaultReplayDurationSeconds,
        replayMaxMemoryMb: Int = AppSettings.defaultReplayMaxMemoryMb,
        statusDisplayMode: MobileSessionStatusDisplayMode = .floatingCapsule,
        supportsDynamicIsland: Bool = false,
        initialCapsuleDockState: MobileCapsuleDockState = .defaultState,
        onCapsuleDockStateChanged: ((MobileCapsuleDockState) -> Void)? = nil,
        onStreamOptionsChanged: ((StreamOptions) -> Void)?,
        onSessionPrefsChanged: ((Bool, Bool) -> Void)?,
        onReplayPrefsChanged: ((Bool, Int, Int) -> Void)? = nil
    ) {
        self.preferLandscapeOnStart = preferLandscape
        self.preferredStatusDisplayMode = statusDisplayMode
        self.initialSupportsDynamicIsland = supportsDynamicIsland
        self.onCapsuleDockStateChanged = onCapsuleDockStateChanged
        _capsuleDockState = State(initialValue: initialCapsuleDockState)
        _controller = StateObject(wrappedValue: MobileRemoteSessionController(
            launch: launch,
            initialTouchMode: initialTouchMode,
            trackpadSensitivity: trackpadSensitivity,
            initialHudVisible: initialHudVisible,
            autoMatchResolution: autoMatchResolution,
            autoSyncClipboard: autoSyncClipboard,
            replayBufferEnabled: replayBufferEnabled,
            replayDurationSeconds: replayDurationSeconds,
            replayMaxMemoryMb: replayMaxMemoryMb,
            onStreamOptionsChanged: onStreamOptionsChanged,
            onSessionPrefsChanged: onSessionPrefsChanged,
            onReplayPrefsChanged: onReplayPrefsChanged
        ))
    }

    private func resolvedSafeInsets(from outerGeo: GeometryProxy) -> MobileSafeInsets {
        let geoSafe = MobileSafeInsets(
            top: Double(outerGeo.safeAreaInsets.top),
            bottom: Double(outerGeo.safeAreaInsets.bottom),
            leading: Double(outerGeo.safeAreaInsets.leading),
            trailing: Double(outerGeo.safeAreaInsets.trailing)
        )
        if geoSafe != .zero {
            return geoSafe
        }
        return IOSDeviceHardwareInfo.currentWindowSafeInsets()
    }

    private func resolvedDisplayMode(safeInsets: MobileSafeInsets) -> MobileSessionStatusDisplayMode {
        let supported = initialSupportsDynamicIsland || IOSDeviceHardwareInfo.supportsDynamicIsland(safeInsets: safeInsets)
        return MobileCapsuleLayoutPolicy.resolveEffectiveDisplayMode(
            preferred: preferredStatusDisplayMode,
            supportsDynamicIsland: supported
        )
    }

    public var body: some View {
        GeometryReader { outerGeo in
            let safeInsets = resolvedSafeInsets(from: outerGeo)
            let effectiveDisplayMode = resolvedDisplayMode(safeInsets: safeInsets)

            GeometryReader { fullGeo in
                let fullSize = MobileSize(
                    width: Double(fullGeo.size.width),
                    height: Double(fullGeo.size.height)
                )

                ZStack {
                    Color.black

                    IOSMetalStreamView(
                        session: controller.activeSession,
                        streamWidth: controller.effectiveStreamWidth,
                        streamHeight: controller.effectiveStreamHeight,
                        sharpeningPercent: controller.currentOptions.sharpeningPercent,
                        touchMode: controller.touchMode,
                        trackpadSensitivity: controller.trackpadSensitivity,
                        stickyModifiers: controller.stickyModifiers
                    ) { mtlView in
                        controller.metalView = mtlView
                        mtlView.trackpadSensitivity = controller.trackpadSensitivity
                        mtlView.onZoomChanged = { [weak controller] scale in
                            Task { @MainActor in controller?.currentZoomScale = scale }
                        }
                        mtlView.onImeActiveChanged = { [weak controller] active in
                            Task { @MainActor in
                                controller?.isImeKeyboardActive = active
                                if active, controller?.isHotkeyStripVisible == true {
                                    controller?.closeHotkeyStrip()
                                }
                            }
                        }
                        mtlView.onStickyModifiersConsumed = { [weak controller] updated in
                            Task { @MainActor in controller?.stickyModifiers = updated }
                        }
                        mtlView.onRequestShortcutPanel = { [weak controller] in
                            Task { @MainActor in
                                withAnimation(.spring(response: 0.26, dampingFraction: 0.86)) {
                                    controller?.switchFromSystemKeyboardToShortcutPanel()
                                }
                            }
                        }
                    }

                    // Click-through Telemetry HUD (clamped to safe area)
                    if controller.isHudVisible {
                        VStack {
                            HStack {
                                Spacer()
                                telemetryHudCard
                            }
                            Spacer()
                        }
                        .padding(.top, CGFloat(max(safeInsets.top, 6.0) + 6.0))
                        .padding(.trailing, CGFloat(max(safeInsets.trailing, 10.0) + 4.0))
                        .opacity(isCapsuleExpanded ? 0.10 : 0.92)
                        .animation(.easeOut(duration: 0.16), value: isCapsuleExpanded)
                        .allowsHitTesting(false)
                    }

                    // UU远程-Style Collapsible PC Shortcut & Function Keyboard Panel
                    if controller.isHotkeyStripVisible {
                        VStack(spacing: 0) {
                            Spacer(minLength: 0)
                            mobileShortcutKeyboardPanel(
                                screenSize: fullGeo.size,
                                safeInsets: safeInsets
                            )
                            .padding(.horizontal, CGFloat(max(max(safeInsets.leading, safeInsets.trailing), 10.0)))
                            .padding(.bottom, CGFloat(max(safeInsets.bottom, 8.0) + 4.0))
                        }
                        .transition(.move(edge: .bottom).combined(with: .opacity))
                    }

                    // Session Status Overlay: Dynamic Island Mode OR 4-Edge Floating Capsule + Context-Aware Control Bar
                    sessionStatusOverlay(
                        mode: effectiveDisplayMode,
                        screenSize: fullSize,
                        safeInsets: safeInsets
                    )

                    // Real-Time Privacy 2.0 Intrusion Alert Banner
                    if let intrusionAlert = controller.activeIntrusionAlert {
                        VStack {
                            mobileIntrusionBanner(intrusionAlert)
                                .padding(.top, CGFloat(max(safeInsets.top, 8.0) + 12.0))
                                .padding(.horizontal, CGFloat(max(max(safeInsets.leading, safeInsets.trailing), 14.0)))
                            Spacer()
                        }
                        .transition(.move(edge: .top).combined(with: .opacity))
                        .zIndex(35)
                    }

                    // Connecting / Error Status Card
                    if controller.showStatusCard {
                        centerStatusCard
                    }

                    // Toast Banner (moves to top when bottom shortcut panel is open so it never overlaps keys)
                    if let toast = controller.toastMessage {
                        VStack {
                            if !controller.isHotkeyStripVisible {
                                Spacer()
                            }
                            Text(toast)
                                .font(.footnote.weight(.medium))
                                .foregroundStyle(.white)
                                .padding(.horizontal, 16)
                                .padding(.vertical, 9)
                                .rdLiquidGlass(in: Capsule(style: .continuous))
                                .padding(.top, controller.isHotkeyStripVisible ? CGFloat(max(safeInsets.top, 8.0) + 10.0) : 0)
                                .padding(.bottom, controller.isHotkeyStripVisible ? 0 : CGFloat(20.0 + safeInsets.bottom))
                            if controller.isHotkeyStripVisible {
                                Spacer()
                            }
                        }
                        .allowsHitTesting(false)
                        .transition(.opacity)
                    }
                }
                .frame(width: fullGeo.size.width, height: fullGeo.size.height)
                .onChange(of: fullGeo.size) { _ in
                    refreshInterfaceOrientation()
                }
                .onAppear {
                    controller.isUsingDynamicIslandMode = (effectiveDisplayMode == .dynamicIsland)
                }
                .onChange(of: effectiveDisplayMode) { nextMode in
                    controller.isUsingDynamicIslandMode = (nextMode == .dynamicIsland)
                }
            }
            .ignoresSafeArea()
        }
        .ignoresSafeArea(.keyboard)
        .statusBarHidden(true)
        .defersSystemGestures(on: .all)
        .preferredColorScheme(.dark)
        .onAppear {
            orientation.enterRemoteSession(preferPortrait: !preferLandscapeOnStart)
            refreshInterfaceOrientation()
            controller.onRequestDismiss = {
                dismiss()
            }
            controller.start()
            armIdleTimer()
            syncDynamicIslandRingState(for: controller.connectionHealth)
        }
        .onDisappear {
            resetIslandPressGestureState()
            cancelAllOverlayTimers()
            controller.clearStickyModifiers()
            controller.cancelActiveTouchInteraction()
            controller.cleanupAndClose()
            orientation.exitRemoteSession()
        }
        .onReceive(NotificationCenter.default.publisher(for: UIDevice.orientationDidChangeNotification)) { _ in
            refreshInterfaceOrientation()
        }
        .onChange(of: orientation.isPortraitSessionMode) { _ in
            Task { @MainActor in
                try? await Task.sleep(nanoseconds: 120_000_000)
                refreshInterfaceOrientation()
            }
        }
        .onChange(of: scenePhase) { phase in
            if phase != .active {
                controller.clearStickyModifiers()
                controller.cancelActiveTouchInteraction()
                resetIslandPressGestureState()
                isDraggingCapsule = false
                capsuleDragOffset = .zero
                if !isCapsuleExpanded {
                    armIdleTimer()
                }
            } else {
                refreshInterfaceOrientation()
                if controller.activeSheet == .privacy || controller.privacyEnabled == true {
                    controller.refreshPrivacy()
                }
            }
        }
        .onChange(of: isCapsuleExpanded) { expanded in
            resetIslandPressGestureState()
            if expanded {
                controller.cancelActiveTouchInteraction()
                if controller.privacyEnabled == true { controller.refreshPrivacy() }
                hideIslandQuickStatus()
            }
        }
        .onChange(of: controller.connectionHealth) { health in
            syncDynamicIslandRingState(for: health)
        }
        .onChange(of: controller.activeSheet) { sheet in
            if sheet != nil {
                controller.cancelActiveTouchInteraction()
            }
        }
        .onChange(of: controller.pendingPowerAlertAction != nil) { hasAlert in
            if hasAlert {
                controller.cancelActiveTouchInteraction()
            }
        }
        .sheet(item: $controller.activeSheet) { sheet in
            switch sheet {
            case .quality:
                IOSQualitySheet(controller: controller)
            case .clipboard:
                IOSClipboardSheet(controller: controller)
            case .privacy:
                IOSPrivacySheet(controller: controller)
            case .help:
                IOSHelpSheet()
            }
        }
        .alert(
            "确认执行远程电源指令",
            isPresented: Binding(
                get: { controller.pendingPowerAlertAction != nil },
                set: { if !$0 { controller.pendingPowerAlertAction = nil } }
            )
        ) {
            if let pending = controller.pendingPowerAlertAction {
                Button("确认\(pending.label)", role: .destructive) {
                    let act = pending.action
                    let lbl = pending.label
                    controller.pendingPowerAlertAction = nil
                    Task { await controller.executeConfirmedPowerAction(action: act, label: lbl) }
                }
                Button("取消", role: .cancel) {
                    controller.pendingPowerAlertAction = nil
                }
            }
        } message: {
            if let pending = controller.pendingPowerAlertAction {
                Text("确定要对远程主机「\(controller.device.name)」执行「\(pending.label)」吗？")
            }
        }
        .alert(
            "需要系统相册写入权限",
            isPresented: Binding(
                get: { controller.photoPermissionAlertMessage != nil },
                set: { if !$0 { controller.photoPermissionAlertMessage = nil } }
            )
        ) {
            Button("前往系统设置") {
                controller.photoPermissionAlertMessage = nil
                IOSPhotoLibrarySaver.openAppSettings()
            }
            Button("暂不开启", role: .cancel) {
                controller.photoPermissionAlertMessage = nil
            }
        } message: {
            Text(controller.photoPermissionAlertMessage ?? "请在系统设置中允许 RemoteDesk 将截图和录屏添加到照片库。")
        }
    }

    // MARK: - Session Status Overlay (Floating Capsule + Dynamic Island Mode + 4-Edge Control Bar)

    @ViewBuilder
    private func sessionStatusOverlay(
        mode: MobileSessionStatusDisplayMode,
        screenSize: MobileSize,
        safeInsets: MobileSafeInsets
    ) -> some View {
        let islandEdge = MobileCapsuleLayoutPolicy.resolveDynamicIslandEdge(
            orientation: currentInterfaceOrientation,
            screenSize: screenSize,
            safeInsets: safeInsets
        )
        let activeAnchorEdge: MobileCapsuleEdge = (mode == .dynamicIsland) ? islandEdge : capsuleDockState.edge
        let activeAlongFraction: Double = (mode == .dynamicIsland) ? 0.5 : capsuleDockState.alongEdgeFraction

        RDGlassContainer(spacing: 12) {
            ZStack(alignment: .topLeading) {
                if isCapsuleExpanded {
                    expandedControlOverlay(
                        anchorEdge: activeAnchorEdge,
                        alongEdgeFraction: activeAlongFraction,
                        screenSize: screenSize,
                        safeInsets: safeInsets
                    )
                    .zIndex(20)
                } else if mode == .dynamicIsland {
                    dynamicIslandOverlay(
                        edge: islandEdge,
                        screenSize: screenSize,
                        safeInsets: safeInsets
                    )
                    .zIndex(10)
                } else {
                    floatingCapsuleCollapsedOverlay(
                        screenSize: screenSize,
                        safeInsets: safeInsets
                    )
                    .zIndex(10)
                }
            }
            .frame(width: CGFloat(screenSize.width), height: CGFloat(screenSize.height), alignment: .topLeading)
            .coordinateSpace(name: "sessionOverlay")
        }
    }

    // MARK: - 1. 4-Edge True Edge-Hugging Floating Capsule (Awake & Low-Obstruction Idle)

    @ViewBuilder
    private func floatingCapsuleCollapsedOverlay(
        screenSize: MobileSize,
        safeInsets: MobileSafeInsets
    ) -> some View {
        let hasRtt = controller.latestMetrics.rttMs > 0
        let visualState: MobileCapsuleVisualState = (isDraggingCapsule || !isCapsuleIdle) ? .awake : .idle
        let frame = MobileCapsuleLayoutPolicy.capsuleFrame(
            dockState: capsuleDockState,
            visualState: visualState,
            hasRtt: hasRtt,
            screenSize: screenSize,
            safeInsets: safeInsets,
            orientation: currentInterfaceOrientation
        )
        let hitW = max(CGFloat(frame.width) + 20, CGFloat(MobileCapsuleLayoutPolicy.minimumTouchTargetSize))
        let hitH = max(CGFloat(frame.height) + 20, CGFloat(MobileCapsuleLayoutPolicy.minimumTouchTargetSize))

        ZStack {
            if visualState == .idle {
                idleEdgeHandleView(width: CGFloat(frame.width), height: CGFloat(frame.height))
            } else {
                awakeCapsulePillView(
                    isVertical: capsuleDockState.edge.isVertical,
                    width: CGFloat(frame.width),
                    height: CGFloat(frame.height)
                )
            }
        }
        .rdGlassEffectID("sessionDock", in: sessionGlassNamespace)
        .frame(width: hitW, height: hitH)
        .contentShape(Rectangle())
        .gesture(
            DragGesture(minimumDistance: 0, coordinateSpace: .named("sessionOverlay"))
                .onChanged { value in
                    if !isDraggingCapsule {
                        let dist = hypot(value.translation.width, value.translation.height)
                        if dist >= 8.0 {
                            isDraggingCapsule = true
                            wakeCapsule()
                            capsuleDragOffset = value.translation
                        }
                    } else {
                        capsuleDragOffset = value.translation
                    }
                }
                .onEnded { value in
                    if isDraggingCapsule {
                        let finalCenter = MobilePoint(
                            x: frame.midX + Double(value.translation.width),
                            y: frame.midY + Double(value.translation.height)
                        )
                        let snapped = MobileCapsuleLayoutPolicy.snapToNearestEdge(
                            point: finalCenter,
                            screenSize: screenSize,
                            safeInsets: safeInsets
                        )
                        withAnimation(.spring(response: 0.30, dampingFraction: 0.82)) {
                            capsuleDockState = snapped
                            capsuleDragOffset = .zero
                            isDraggingCapsule = false
                        }
                        onCapsuleDockStateChanged?(snapped)
                        armIdleTimer()
                    } else {
                        wakeCapsule()
                        withAnimation(.spring(response: 0.28, dampingFraction: 0.84)) {
                            isCapsuleExpanded = true
                        }
                    }
                }
        )
        .position(
            x: CGFloat(frame.midX) + capsuleDragOffset.width,
            y: CGFloat(frame.midY) + capsuleDragOffset.height
        )
        .animation(.spring(response: 0.30, dampingFraction: 0.84), value: visualState)
        .animation(.spring(response: 0.30, dampingFraction: 0.84), value: capsuleDockState)
    }

    @ViewBuilder
    private func awakeCapsulePillView(isVertical: Bool, width: CGFloat, height: CGFloat) -> some View {
        let rtt = controller.latestMetrics.rttMs
        Group {
            if isVertical {
                VStack(spacing: 2) {
                    Circle()
                        .fill(controller.statusDotColor)
                        .frame(width: 7, height: 7)
                        .shadow(color: controller.statusDotColor.opacity(0.65), radius: 2.5)
                    if rtt > 0 {
                        Text("\(rtt)")
                            .font(.system(size: 10, weight: .bold, design: .monospaced))
                            .foregroundStyle(.white.opacity(0.95))
                            .lineLimit(1)
                            .minimumScaleFactor(0.75)
                        Text("ms")
                            .font(.system(size: 8, weight: .medium, design: .monospaced))
                            .foregroundStyle(.white.opacity(0.76))
                            .lineLimit(1)
                    }
                }
            } else {
                HStack(spacing: 5) {
                    Circle()
                        .fill(controller.statusDotColor)
                        .frame(width: 7, height: 7)
                        .shadow(color: controller.statusDotColor.opacity(0.65), radius: 2.5)
                    if rtt > 0 {
                        Text("\(rtt)ms")
                            .font(.system(size: 11, weight: .semibold, design: .monospaced))
                            .foregroundStyle(.white.opacity(0.95))
                            .lineLimit(1)
                    }
                }
            }
        }
        .frame(width: width, height: height)
        .rdLiquidGlass(in: Capsule(style: .continuous), interactive: true)
    }

    @ViewBuilder
    private func idleEdgeHandleView(width: CGFloat, height: CGFloat) -> some View {
        ZStack {
            Capsule(style: .continuous)
                .fill(Color.black.opacity(0.38))
                .overlay(
                    Capsule(style: .continuous)
                        .strokeBorder(Color.white.opacity(0.30), lineWidth: 0.75)
                )
            Circle()
                .fill(controller.statusDotColor)
                .frame(width: 5.5, height: 5.5)
                .shadow(color: controller.statusDotColor.opacity(0.75), radius: 2.5)
        }
        .frame(width: width, height: height)
        .opacity(0.55)
    }

    // MARK: - 2. In-App Cutout-Hugging Dynamic Island Status Mode

    @ViewBuilder
    private func dynamicIslandOverlay(
        edge: MobileCapsuleEdge,
        screenSize: MobileSize,
        safeInsets: MobileSafeInsets
    ) -> some View {
        let pillRect = MobileCapsuleLayoutPolicy.dynamicIslandPillRect(
            screenSize: screenSize,
            safeInsets: safeInsets,
            orientation: currentInterfaceOrientation
        )
        let hitRect = MobileCapsuleLayoutPolicy.dynamicIslandHitRect(
            screenSize: screenSize,
            safeInsets: safeInsets,
            orientation: currentInterfaceOrientation
        )
        let ringColor = controller.statusDotColor
        let isConnecting = (controller.connectionHealth == .connecting)
        let isCalmHealthy = (controller.connectionHealth == .healthy && isIslandRingSettled && !isIslandPressing && !showIslandQuickStatus)

        let ringOpacity: Double = {
            if isIslandPressing { return 1.0 }
            if showIslandQuickStatus { return 0.95 }
            if isConnecting { return isConnectingPulseHigh ? 0.95 : 0.40 }
            if isCalmHealthy { return 0.36 }
            return 0.86
        }()
        let glowRadius: CGFloat = {
            if isIslandPressing { return 10.0 }
            if showIslandQuickStatus { return 6.0 }
            if isConnecting { return isConnectingPulseHigh ? 7.0 : 2.5 }
            if isCalmHealthy { return 2.2 }
            return 5.0
        }()
        let strokeWidth: CGFloat = isIslandPressing ? 3.0 : 2.0
        let ringScale: CGFloat = isIslandPressing ? 1.08 : 1.0
        let ringW = CGFloat(pillRect.width) + 4.0
        let ringH = CGFloat(pillRect.height) + 4.0

        ZStack {
            // Softly glowing status ring tightly hugging the outside of the physical Dynamic Island pill
            Capsule(style: .continuous)
                .stroke(ringColor.opacity(ringOpacity), lineWidth: strokeWidth)
                .shadow(color: ringColor.opacity(ringOpacity * 0.85), radius: glowRadius)
                .frame(width: ringW, height: ringH)
                .scaleEffect(ringScale)
                .animation(.spring(response: 0.14, dampingFraction: 0.75), value: isIslandPressing)
                .animation(.easeInOut(duration: 0.45), value: isIslandRingSettled)
                .animation(.easeInOut(duration: 0.22), value: showIslandQuickStatus)
                .animation(
                    isConnecting ? .easeInOut(duration: 1.15).repeatForever(autoreverses: true) : .easeOut(duration: 0.25),
                    value: isConnectingPulseHigh
                )
                .allowsHitTesting(false)
                .position(x: CGFloat(pillRect.midX), y: CGFloat(pillRect.midY))

            // Dedicated native UIKit touch pad over asymmetrically inward-expanded hit zone
            // for instant frame-0 finger-down detection (Quick Tap: status peek; ~0.25s Long Press: control bar)
            IOSDynamicIslandTouchPad(
                driftCancelThreshold: MobileCapsuleLayoutPolicy.dynamicIslandPressDriftCancelThreshold,
                onPressBegan: {
                    beginIslandPressGesture()
                },
                onPressEnded: {
                    endIslandPressGesture()
                },
                onPressCancelled: {
                    resetIslandPressGestureState()
                }
            )
            .frame(width: CGFloat(hitRect.width), height: CGFloat(hitRect.height))
            .position(x: CGFloat(hitRect.midX), y: CGFloat(hitRect.midY))

            // Quick single-tap unobtrusive status summary pill right beside the Dynamic Island
            if showIslandQuickStatus {
                dynamicIslandQuickStatusPill(
                    edge: edge,
                    pillRect: pillRect,
                    screenSize: screenSize
                )
                .transition(.opacity.combined(with: .scale(scale: 0.92)))
            }
        }
        .animation(.easeOut(duration: 0.20), value: showIslandQuickStatus)
        .onAppear {
            resetIslandPressGestureState()
            if controller.connectionHealth == .connecting {
                restartDynamicIslandConnectingPulse()
            }
        }
        .onDisappear {
            resetIslandPressGestureState()
        }
    }

    @ViewBuilder
    private func dynamicIslandQuickStatusPill(
        edge: MobileCapsuleEdge,
        pillRect: MobileRect,
        screenSize: MobileSize
    ) -> some View {
        let badge = HStack(spacing: 6) {
            Circle()
                .fill(controller.statusDotColor)
                .frame(width: 6.5, height: 6.5)
            Text(controller.dynamicIslandQuickStatusText)
                .font(.system(size: 11.5, weight: .semibold))
                .foregroundStyle(.white)
                .lineLimit(1)
        }
        .padding(.horizontal, 11)
        .padding(.vertical, 5.5)
        .rdLiquidGlass(in: Capsule(style: .continuous))
        .allowsHitTesting(false)

        Group {
            switch edge {
            case .top:
                VStack(spacing: 0) {
                    badge
                        .padding(.top, CGFloat(pillRect.maxY) + 10)
                    Spacer(minLength: 0)
                }
                .frame(width: CGFloat(screenSize.width), height: CGFloat(screenSize.height), alignment: .top)
            case .bottom:
                VStack(spacing: 0) {
                    Spacer(minLength: 0)
                    badge
                        .padding(.bottom, CGFloat(max(0, screenSize.height - pillRect.minY)) + 10)
                }
                .frame(width: CGFloat(screenSize.width), height: CGFloat(screenSize.height), alignment: .bottom)
            case .left:
                HStack(spacing: 0) {
                    badge
                        .padding(.leading, CGFloat(pillRect.maxX) + 10)
                    Spacer(minLength: 0)
                }
                .frame(width: CGFloat(screenSize.width), height: CGFloat(screenSize.height), alignment: .leading)
            case .right:
                HStack(spacing: 0) {
                    Spacer(minLength: 0)
                    badge
                        .padding(.trailing, CGFloat(max(0, screenSize.width - pillRect.minX)) + 10)
                }
                .frame(width: CGFloat(screenSize.width), height: CGFloat(screenSize.height), alignment: .trailing)
            }
        }
        .allowsHitTesting(false)
    }

    // MARK: - 3. Context-Aware 4-Edge Expanded Control Bar Overlay

    @ViewBuilder
    private func expandedControlOverlay(
        anchorEdge: MobileCapsuleEdge,
        alongEdgeFraction: Double,
        screenSize: MobileSize,
        safeInsets: MobileSafeInsets
    ) -> some View {
        let layout = MobileCapsuleLayoutPolicy.expandedPanelLayout(
            anchorEdge: anchorEdge,
            alongEdgeFraction: alongEdgeFraction,
            screenSize: screenSize,
            safeInsets: safeInsets,
            orientation: currentInterfaceOrientation
        )

        ZStack(alignment: .topLeading) {
            // Tap-outside backdrop to collapse & re-arm idle timer
            Color.black.opacity(0.001)
                .frame(width: CGFloat(screenSize.width), height: CGFloat(screenSize.height))
                .contentShape(Rectangle())
                .onTapGesture {
                    collapseControlBar()
                }

            switch layout.layoutKind {
            case .horizontalBar:
                if anchorEdge == .bottom {
                    VStack(spacing: 0) {
                        Spacer(minLength: 0)
                        expandedHorizontalControlBar(
                            anchorEdge: .bottom,
                            maxWidth: CGFloat(layout.frame.width)
                        )
                        .rdGlassEffectID("sessionDock", in: sessionGlassNamespace)
                        .padding(.bottom, CGFloat(max(safeInsets.bottom, 10.0) + 8.0))
                        .padding(.horizontal, CGFloat(max(max(safeInsets.leading, safeInsets.trailing), 12.0)))
                    }
                    .frame(width: CGFloat(screenSize.width), height: CGFloat(screenSize.height))
                    .transition(.move(edge: .bottom).combined(with: .opacity))
                } else {
                    VStack(spacing: 0) {
                        expandedHorizontalControlBar(
                            anchorEdge: .top,
                            maxWidth: CGFloat(layout.frame.width)
                        )
                        .rdGlassEffectID("sessionDock", in: sessionGlassNamespace)
                        .padding(.top, CGFloat(max(safeInsets.top, 6.0) + 8.0))
                        .padding(.horizontal, CGFloat(max(max(safeInsets.leading, safeInsets.trailing), 12.0)))
                        Spacer(minLength: 0)
                    }
                    .frame(width: CGFloat(screenSize.width), height: CGFloat(screenSize.height))
                    .transition(.move(edge: .top).combined(with: .opacity))
                }

            case .sideDrawer:
                expandedSideDrawerPanel(
                    anchorEdge: anchorEdge,
                    width: CGFloat(layout.frame.width),
                    maxHeight: CGFloat(layout.frame.height)
                )
                .rdGlassEffectID("sessionDock", in: sessionGlassNamespace)
                .position(x: CGFloat(layout.frame.midX), y: CGFloat(layout.frame.midY))
                .transition(.move(edge: anchorEdge == .left ? .leading : .trailing).combined(with: .opacity))
            }
        }
    }

    private func collapseChevronIcon(for edge: MobileCapsuleEdge) -> String {
        switch edge {
        case .top: return "chevron.up.circle.fill"
        case .bottom: return "chevron.down.circle.fill"
        case .left: return "chevron.left.circle.fill"
        case .right: return "chevron.right.circle.fill"
        }
    }

    @ViewBuilder
    private func expandedHorizontalControlBar(anchorEdge: MobileCapsuleEdge, maxWidth: CGFloat) -> some View {
        VStack(spacing: 8) {
            HStack(spacing: 8) {
                Circle()
                    .fill(controller.statusDotColor)
                    .frame(width: 8, height: 8)

                Text(controller.device.name)
                    .font(.subheadline.weight(.bold))
                    .foregroundStyle(.white)
                    .lineLimit(1)

                if controller.isPublicRelay {
                    Button {
                        controller.activeSheet = .quality
                    } label: {
                        HStack(spacing: 4) {
                            Image(systemName: "exclamationmark.triangle.fill")
                                .font(.caption2)
                            Text("公共中继 · 带宽受限")
                                .font(.caption2.weight(.semibold))
                                .lineLimit(1)
                        }
                        .foregroundStyle(Color(hex: 0xFFD60A))
                        .padding(.horizontal, 8)
                        .padding(.vertical, 3)
                        .background(Color(uiColor: .systemOrange).opacity(0.28), in: Capsule(style: .continuous))
                    }
                    .buttonStyle(.plain)
                } else {
                    Text(controller.linkHint)
                        .font(.caption2.weight(.medium))
                        .foregroundStyle(.white.opacity(0.88))
                        .padding(.horizontal, 7)
                        .padding(.vertical, 2.5)
                        .background(Color.white.opacity(0.14), in: Capsule(style: .continuous))
                        .lineLimit(1)
                }

                Spacer(minLength: 4)

                Button {
                    controller.cancelAndDisconnect()
                } label: {
                    Label("断开", systemImage: "xmark.circle.fill")
                }
                .buttonStyle(RDSessionControlButtonStyle(tone: .danger, horizontalPadding: 10, verticalPadding: 5))

                Button {
                    collapseControlBar()
                } label: {
                    Image(systemName: collapseChevronIcon(for: anchorEdge))
                        .font(.title3)
                        .foregroundStyle(.white.opacity(0.85))
                }
                .buttonStyle(.plain)
            }

            // Row 1: Input, Orientation, Keyboard, Hotkeys, Quality, Zoom Reset
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 6) {
                    Button {
                        controller.toggleTouchMode()
                    } label: {
                        Label(controller.touchMode.displayName, systemImage: controller.touchMode.iconName)
                    }
                    .buttonStyle(RDSessionControlButtonStyle(tone: .active))

                    Button {
                        orientation.toggleSessionPortraitMode()
                    } label: {
                        Label(orientation.isPortraitSessionMode ? "切横屏" : "切竖屏", systemImage: "rotate.right")
                    }
                    .buttonStyle(RDSessionControlButtonStyle())

                    Button {
                        let willOpen = !controller.isImeKeyboardActive
                        controller.toggleImeKeyboard()
                        if willOpen {
                            collapseControlBar()
                        }
                    } label: {
                        Label("键盘", systemImage: "keyboard")
                    }
                    .buttonStyle(RDSessionControlButtonStyle(tone: controller.isImeKeyboardActive ? .active : .normal))

                    Button {
                        let willOpen = !controller.isHotkeyStripVisible
                        withAnimation(.spring(response: 0.26, dampingFraction: 0.86)) {
                            controller.toggleHotkeyStrip()
                        }
                        if willOpen {
                            collapseControlBar()
                        }
                    } label: {
                        Label("快捷键", systemImage: "command")
                    }
                    .buttonStyle(RDSessionControlButtonStyle(tone: controller.isHotkeyStripVisible ? .active : .normal))

                    Button {
                        controller.draftOptions = controller.currentOptions
                        controller.activeSheet = .quality
                    } label: {
                        Label(controller.qualitySummaryLabel, systemImage: "slider.horizontal.3")
                    }
                    .buttonStyle(RDSessionControlButtonStyle())

                    if controller.currentZoomScale > 1.03 {
                        Button {
                            controller.metalView?.resetZoom()
                        } label: {
                            Text(String(format: "重置 %.1fx", controller.currentZoomScale))
                        }
                        .buttonStyle(RDSessionControlButtonStyle(tone: .warning))
                    }
                }
            }

            // Row 2: Privacy, Screenshot, Replay, Record, Sound, HUD, Clipboard, Power, Help
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 6) {
                    Button {
                        controller.openPrivacySheet()
                    } label: {
                        Label(controller.privacyEnabled == true ? "防窥中" : "防窥",
                              systemImage: controller.privacyEnabled == true ? "eye.slash.fill" : "eye")
                    }
                    .buttonStyle(RDSessionControlButtonStyle(tone: controller.privacyEnabled == true ? .warning : .normal))

                    Button {
                        controller.captureOriginalScreenshot()
                    } label: {
                        Label("原画截图", systemImage: "camera.viewfinder")
                    }
                    .buttonStyle(RDSessionControlButtonStyle())

                    replayMenuButton(fullWidth: false)

                    Button {
                        controller.toggleManualRecording()
                    } label: {
                        Label(
                            controller.isRecording ? "停止 \(controller.formattedRecordingDuration)" : "录制",
                            systemImage: controller.isRecording ? "stop.circle.fill" : "record.circle"
                        )
                    }
                    .buttonStyle(RDSessionControlButtonStyle(tone: controller.isRecording ? .danger : .normal))
                    .disabled(controller.isMediaExporting && !controller.isRecording)

                    Button {
                        controller.toggleMute()
                    } label: {
                        Label(controller.isMuted ? "静音" : "声音", systemImage: controller.isMuted ? "speaker.slash.fill" : "speaker.wave.2.fill")
                    }
                    .buttonStyle(RDSessionControlButtonStyle(tone: controller.isMuted ? .warning : .normal))

                    Button {
                        controller.toggleHud()
                    } label: {
                        Label("HUD", systemImage: "speedometer")
                    }
                    .buttonStyle(RDSessionControlButtonStyle(tone: controller.isHudVisible ? .active : .normal))

                    Button {
                        controller.activeSheet = .clipboard
                    } label: {
                        Label("剪贴板", systemImage: "doc.on.clipboard")
                    }
                    .buttonStyle(RDSessionControlButtonStyle(tone: controller.clipboardSyncEnabled && controller.hasPeerChannel ? .active : .normal))
                    .disabled(!controller.hasPeerChannel)

                    powerMenuButton(fullWidth: false)

                    Button {
                        controller.activeSheet = .help
                    } label: {
                        Image(systemName: "questionmark.circle")
                    }
                    .buttonStyle(RDSessionControlButtonStyle())
                }
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 12)
        .frame(maxWidth: maxWidth)
        .rdLiquidGlass(in: RoundedRectangle(cornerRadius: 24, style: .continuous))
    }

    @ViewBuilder
    private func expandedSideDrawerPanel(
        anchorEdge: MobileCapsuleEdge,
        width: CGFloat,
        maxHeight: CGFloat
    ) -> some View {
        let columns = [
            GridItem(.flexible(), spacing: 6),
            GridItem(.flexible(), spacing: 6),
        ]

        VStack(spacing: 8) {
            // Compact drawer header: device identity, link hint, disconnect, collapse
            VStack(spacing: 6) {
                HStack(spacing: 6) {
                    Circle()
                        .fill(controller.statusDotColor)
                        .frame(width: 7.5, height: 7.5)

                    Text(controller.device.name)
                        .font(.footnote.weight(.bold))
                        .foregroundStyle(.white)
                        .lineLimit(1)

                    Spacer(minLength: 2)

                    Button {
                        collapseControlBar()
                    } label: {
                        Image(systemName: collapseChevronIcon(for: anchorEdge))
                            .font(.title3)
                            .foregroundStyle(.white.opacity(0.85))
                    }
                    .buttonStyle(.plain)
                }

                HStack(spacing: 6) {
                    if controller.isPublicRelay {
                        Button {
                            controller.activeSheet = .quality
                        } label: {
                            HStack(spacing: 3) {
                                Image(systemName: "exclamationmark.triangle.fill")
                                    .font(.caption2)
                                Text("公共中继 · 带宽受限")
                                    .font(.caption2.weight(.semibold))
                                    .lineLimit(1)
                            }
                            .foregroundStyle(Color(hex: 0xFFD60A))
                            .padding(.horizontal, 7)
                            .padding(.vertical, 2.5)
                            .background(Color(uiColor: .systemOrange).opacity(0.28), in: Capsule(style: .continuous))
                        }
                        .buttonStyle(.plain)
                    } else {
                        Text(controller.linkHint)
                            .font(.caption2.weight(.medium))
                            .foregroundStyle(.white.opacity(0.88))
                            .padding(.horizontal, 7)
                            .padding(.vertical, 2.5)
                            .background(Color.white.opacity(0.14), in: Capsule(style: .continuous))
                            .lineLimit(1)
                    }

                    if controller.latestMetrics.rttMs > 0 {
                        Text("\(controller.latestMetrics.rttMs)ms")
                            .font(.caption2.weight(.semibold).monospaced())
                            .foregroundStyle(.white.opacity(0.78))
                            .lineLimit(1)
                    }

                    Spacer(minLength: 2)

                    Button {
                        controller.cancelAndDisconnect()
                    } label: {
                        Label("断开", systemImage: "xmark.circle.fill")
                            .lineLimit(1)
                    }
                    .buttonStyle(RDSessionControlButtonStyle(tone: .danger, horizontalPadding: 9, verticalPadding: 4.5))
                }
            }

            Divider().overlay(Color.white.opacity(0.16))

            // Compact scrollable 2-column grid of all session controls
            ScrollView(.vertical, showsIndicators: false) {
                LazyVGrid(columns: columns, spacing: 6) {
                    sideDrawerButton(
                        title: controller.touchMode.displayName,
                        systemImage: controller.touchMode.iconName,
                        tone: .active
                    ) {
                        controller.toggleTouchMode()
                    }

                    sideDrawerButton(
                        title: orientation.isPortraitSessionMode ? "切横屏" : "切竖屏",
                        systemImage: "rotate.right",
                        tone: .normal
                    ) {
                        orientation.toggleSessionPortraitMode()
                    }

                    sideDrawerButton(
                        title: controller.privacyEnabled == true ? "防窥中" : "防窥",
                        systemImage: controller.privacyEnabled == true ? "eye.slash.fill" : "eye",
                        tone: controller.privacyEnabled == true ? .warning : .normal
                    ) {
                        controller.openPrivacySheet()
                    }

                    sideDrawerButton(
                        title: "原画截图",
                        systemImage: "camera.viewfinder",
                        tone: .normal
                    ) {
                        controller.captureOriginalScreenshot()
                    }

                    replayMenuButton(fullWidth: true)

                    sideDrawerButton(
                        title: controller.isRecording ? "停止 \(controller.formattedRecordingDuration)" : "录制",
                        systemImage: controller.isRecording ? "stop.circle.fill" : "record.circle",
                        tone: controller.isRecording ? .danger : .normal,
                        disabled: controller.isMediaExporting && !controller.isRecording
                    ) {
                        controller.toggleManualRecording()
                    }

                    powerMenuButton(fullWidth: true)

                    sideDrawerButton(
                        title: "键盘",
                        systemImage: "keyboard",
                        tone: controller.isImeKeyboardActive ? .active : .normal
                    ) {
                        let willOpen = !controller.isImeKeyboardActive
                        controller.toggleImeKeyboard()
                        if willOpen {
                            collapseControlBar()
                        }
                    }

                    sideDrawerButton(
                        title: "快捷键",
                        systemImage: "command",
                        tone: controller.isHotkeyStripVisible ? .active : .normal
                    ) {
                        let willOpen = !controller.isHotkeyStripVisible
                        withAnimation(.spring(response: 0.26, dampingFraction: 0.86)) {
                            controller.toggleHotkeyStrip()
                        }
                        if willOpen {
                            collapseControlBar()
                        }
                    }

                    sideDrawerButton(
                        title: controller.qualitySummaryLabel,
                        systemImage: "slider.horizontal.3",
                        tone: .normal
                    ) {
                        controller.draftOptions = controller.currentOptions
                        controller.activeSheet = .quality
                    }

                    sideDrawerButton(
                        title: controller.isMuted ? "静音" : "声音",
                        systemImage: controller.isMuted ? "speaker.slash.fill" : "speaker.wave.2.fill",
                        tone: controller.isMuted ? .warning : .normal
                    ) {
                        controller.toggleMute()
                    }

                    sideDrawerButton(
                        title: "HUD",
                        systemImage: "speedometer",
                        tone: controller.isHudVisible ? .active : .normal
                    ) {
                        controller.toggleHud()
                    }

                    sideDrawerButton(
                        title: "剪贴板",
                        systemImage: "doc.on.clipboard",
                        tone: controller.clipboardSyncEnabled && controller.hasPeerChannel ? .active : .normal,
                        disabled: !controller.hasPeerChannel
                    ) {
                        controller.activeSheet = .clipboard
                    }

                    sideDrawerButton(
                        title: "帮助",
                        systemImage: "questionmark.circle",
                        tone: .normal
                    ) {
                        controller.activeSheet = .help
                    }

                    if controller.currentZoomScale > 1.03 {
                        sideDrawerButton(
                            title: String(format: "重置 %.1fx", controller.currentZoomScale),
                            systemImage: "arrow.up.left.and.arrow.down.right",
                            tone: .warning
                        ) {
                            controller.metalView?.resetZoom()
                        }
                    }
                }
            }
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 11)
        .frame(width: width)
        .frame(maxHeight: maxHeight)
        .rdLiquidGlass(in: RoundedRectangle(cornerRadius: 22, style: .continuous))
    }

    @ViewBuilder
    private func sideDrawerButton(
        title: String,
        systemImage: String,
        tone: RDSessionControlButtonStyle.Tone,
        disabled: Bool = false,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            Label(title, systemImage: systemImage)
                .lineLimit(1)
                .minimumScaleFactor(0.80)
                .frame(maxWidth: .infinity)
        }
        .buttonStyle(RDSessionControlButtonStyle(tone: tone, horizontalPadding: 8, verticalPadding: 7))
        .disabled(disabled)
    }

    @ViewBuilder
    private func replayMenuButton(fullWidth: Bool) -> some View {
        Menu {
            Button {
                controller.saveInstantReplay()
            } label: {
                Label("立即保存回放（最近 \(controller.replayDurationSeconds) 秒）", systemImage: "square.and.arrow.down")
            }
            .disabled(controller.isMediaExporting)

            Divider()

            Button {
                controller.updateReplayConfigLive(enabled: !controller.replayBufferEnabled)
            } label: {
                Label(
                    controller.replayBufferEnabled ? "关闭即时回放缓冲" : "开启即时回放缓冲",
                    systemImage: controller.replayBufferEnabled ? "pause.circle" : "play.circle"
                )
            }

            Divider()

            ForEach(AppSettings.validReplayDurations, id: \.self) { sec in
                Button {
                    controller.updateReplayConfigLive(enabled: true, durationSeconds: sec)
                } label: {
                    if controller.replayDurationSeconds == sec {
                        Label("回放时长：\(sec) 秒", systemImage: "checkmark")
                    } else {
                        Text("回放时长：\(sec) 秒")
                    }
                }
            }
        } label: {
            Label(
                controller.replayBufferEnabled ? "回放 \(controller.replayDurationSeconds)s" : "保存回放",
                systemImage: "clock.arrow.circlepath"
            )
            .font(.system(size: 12.5, weight: .semibold))
            .foregroundStyle(.white)
            .lineLimit(1)
            .minimumScaleFactor(0.80)
            .frame(maxWidth: fullWidth ? .infinity : nil)
            .padding(.horizontal, fullWidth ? 8 : 11)
            .padding(.vertical, 7)
            .background(
                (controller.replayBufferEnabled ? Color(uiColor: .systemBlue).opacity(0.80) : Color.white.opacity(0.14)),
                in: Capsule(style: .continuous)
            )
        }
    }

    @ViewBuilder
    private func mobileIntrusionBanner(_ alert: MobileIntrusionAlert) -> some View {
        let tint: Color = alert.isHighSeverity ? Color(uiColor: .systemRed) : Color(uiColor: .systemOrange)
        HStack(spacing: 10) {
            Image(systemName: alert.isHighSeverity ? "exclamationmark.shield.fill" : "hand.raised.fill")
                .font(.system(size: 16, weight: .bold))
                .foregroundStyle(tint)

            VStack(alignment: .leading, spacing: 2) {
                Text(alert.title)
                    .font(.footnote.weight(.bold))
                    .foregroundStyle(.white)
                Text(alert.detail)
                    .font(.caption)
                    .foregroundStyle(.white.opacity(0.82))
                    .lineLimit(2)
            }

            Spacer(minLength: 4)

            if alert.isHighSeverity && controller.hasPeerChannel && controller.privacyEnabled != true {
                Button("重新防窥") {
                    controller.dismissIntrusionAlert()
                    controller.setPrivacyScreen(true)
                }
                .buttonStyle(RDSessionControlButtonStyle(tone: .warning, horizontalPadding: 9, verticalPadding: 5))
            }

            Button {
                controller.dismissIntrusionAlert()
            } label: {
                Image(systemName: "xmark")
                    .font(.caption.weight(.bold))
                    .foregroundStyle(.white.opacity(0.85))
                    .padding(6)
                    .background(Color.white.opacity(0.16), in: Circle())
            }
            .buttonStyle(.plain)
        }
        .padding(.horizontal, 13)
        .padding(.vertical, 10)
        .frame(maxWidth: 460)
        .rdLiquidGlass(in: RoundedRectangle(cornerRadius: 18, style: .continuous), tint: tint)
    }

    @ViewBuilder
    private func powerMenuButton(fullWidth: Bool) -> some View {
        Menu {
            Button {
                controller.requestPowerAction("lock", label: "锁定远程屏幕")
            } label: {
                Label("锁定远程屏幕", systemImage: "lock.fill")
            }
            Button(role: .destructive) {
                controller.requestPowerAction("restart", label: "重启远程电脑")
            } label: {
                Label("重启远程电脑", systemImage: "arrow.triangle.2.circlepath")
            }
            Button(role: .destructive) {
                controller.requestPowerAction("shutdown", label: "关闭远程电脑")
            } label: {
                Label("关闭远程电脑", systemImage: "power")
            }
        } label: {
            Label("电源", systemImage: "power")
                .font(.system(size: 12.5, weight: .semibold))
                .foregroundStyle(.white)
                .lineLimit(1)
                .minimumScaleFactor(0.80)
                .frame(maxWidth: fullWidth ? .infinity : nil)
                .padding(.horizontal, fullWidth ? 8 : 11)
                .padding(.vertical, 7)
                .background(Color.white.opacity(0.14), in: Capsule(style: .continuous))
                .opacity(controller.hasPeerChannel ? 1.0 : 0.42)
        }
        .disabled(!controller.hasPeerChannel)
    }

    // MARK: - Overlay Timers & Gesture Helpers

    private func refreshInterfaceOrientation() {
        let next = IOSDeviceHardwareInfo.currentInterfaceOrientation()
        if next != .unknown && next != currentInterfaceOrientation {
            currentInterfaceOrientation = next
        }
    }

    private func collapseControlBar() {
        resetIslandPressGestureState()
        withAnimation(.spring(response: 0.28, dampingFraction: 0.84)) {
            isCapsuleExpanded = false
        }
        armIdleTimer()
        if controller.connectionHealth == .healthy {
            armDynamicIslandRingSettleTimer()
        }
    }

    private func wakeCapsule() {
        idleTimerTask?.cancel()
        idleTimerTask = nil
        if isCapsuleIdle {
            isCapsuleIdle = false
        }
    }

    private func armIdleTimer() {
        idleTimerTask?.cancel()
        isCapsuleIdle = false
        idleTimerTask = Task { @MainActor in
            let nanos = UInt64(MobileCapsuleLayoutPolicy.idleTimeoutSeconds * 1_000_000_000)
            try? await Task.sleep(nanoseconds: nanos)
            guard !Task.isCancelled else { return }
            if !isCapsuleExpanded && !isDraggingCapsule {
                withAnimation(.easeInOut(duration: 0.28)) {
                    isCapsuleIdle = true
                }
            }
        }
    }

    private func beginIslandPressGesture() {
        guard !isCapsuleExpanded else { return }
        islandLongPressTask?.cancel()
        islandLongPressTriggered = false
        isIslandPressing = true

        // Immediate tactile confirmation on frame 0 so the user knows the Dynamic Island registered their touch
        let touchDownHaptic = UIImpactFeedbackGenerator(style: .light)
        touchDownHaptic.prepare()
        touchDownHaptic.impactOccurred()

        // Pre-warm medium haptic for snappier long-press completion
        let expandHaptic = UIImpactFeedbackGenerator(style: .medium)
        expandHaptic.prepare()

        islandLongPressTask = Task { @MainActor in
            let nanos = UInt64(MobileCapsuleLayoutPolicy.dynamicIslandLongPressSeconds * 1_000_000_000)
            try? await Task.sleep(nanoseconds: nanos)
            guard !Task.isCancelled, isIslandPressing else { return }
            islandLongPressTriggered = true
            isIslandPressing = false
            expandHaptic.impactOccurred()
            hideIslandQuickStatus()
            withAnimation(.spring(response: 0.28, dampingFraction: 0.84)) {
                isCapsuleExpanded = true
            }
        }
    }

    private func resetIslandPressGestureState() {
        islandLongPressTask?.cancel()
        islandLongPressTask = nil
        isIslandPressing = false
        islandLongPressTriggered = false
    }

    private func endIslandPressGesture() {
        let shouldTriggerQuickPeek = isIslandPressing && !islandLongPressTriggered
        resetIslandPressGestureState()

        if shouldTriggerQuickPeek {
            // Quick single tap: briefly brighten ring + show unobtrusive status summary pill for ~2.5s
            triggerIslandQuickStatusPeek()
        }
    }

    private func triggerIslandQuickStatusPeek() {
        islandRingSettleTask?.cancel()
        isIslandRingSettled = false
        showIslandQuickStatus = true

        islandQuickStatusTask?.cancel()
        islandQuickStatusTask = Task { @MainActor in
            let nanos = UInt64(MobileCapsuleLayoutPolicy.dynamicIslandQuickPeekSeconds * 1_000_000_000)
            try? await Task.sleep(nanoseconds: nanos)
            guard !Task.isCancelled else { return }
            withAnimation(.easeOut(duration: 0.22)) {
                showIslandQuickStatus = false
            }
            if controller.connectionHealth == .healthy {
                armDynamicIslandRingSettleTimer()
            }
        }
    }

    private func hideIslandQuickStatus() {
        islandQuickStatusTask?.cancel()
        islandQuickStatusTask = nil
        showIslandQuickStatus = false
    }

    private func syncDynamicIslandRingState(for health: MobileSessionConnectionHealth) {
        islandRingSettleTask?.cancel()
        islandRingSettleTask = nil

        switch health {
        case .connecting:
            isIslandRingSettled = false
            restartDynamicIslandConnectingPulse()
        case .healthy:
            isConnectingPulseHigh = false
            isIslandRingSettled = false
            armDynamicIslandRingSettleTimer()
        case .warning, .disconnected:
            isConnectingPulseHigh = false
            isIslandRingSettled = false
        }
    }

    private func restartDynamicIslandConnectingPulse() {
        isConnectingPulseHigh = false
        Task { @MainActor in
            await Task.yield()
            if controller.connectionHealth == .connecting {
                isConnectingPulseHigh = true
            }
        }
    }

    private func armDynamicIslandRingSettleTimer() {
        islandRingSettleTask?.cancel()
        islandRingSettleTask = Task { @MainActor in
            let nanos = UInt64(MobileCapsuleLayoutPolicy.dynamicIslandRingSettleSeconds * 1_000_000_000)
            try? await Task.sleep(nanoseconds: nanos)
            guard !Task.isCancelled else { return }
            if controller.connectionHealth == .healthy && !isCapsuleExpanded && !showIslandQuickStatus {
                withAnimation(.easeInOut(duration: 0.45)) {
                    isIslandRingSettled = true
                }
            }
        }
    }

    private func cancelAllOverlayTimers() {
        idleTimerTask?.cancel()
        idleTimerTask = nil
        islandLongPressTask?.cancel()
        islandLongPressTask = nil
        islandQuickStatusTask?.cancel()
        islandQuickStatusTask = nil
        islandRingSettleTask?.cancel()
        islandRingSettleTask = nil
    }

    // MARK: - UU远程-Style Mobile PC Shortcut & Function Keyboard Panel

    @ViewBuilder
    private func mobileShortcutKeyboardPanel(
        screenSize: CGSize,
        safeInsets: MobileSafeInsets
    ) -> some View {
        let horizontalPad = CGFloat(max(max(safeInsets.leading, safeInsets.trailing), 10.0))
        let panelWidth = min(max(screenSize.width - horizontalPad * 2, 280), 640)
        let isLandscape = screenSize.width > screenSize.height
        let isWideLayout = panelWidth >= 480
        let isSingleRowHeader = panelWidth >= 560
        let maxBodyHeight: CGFloat = isLandscape
            ? min(max(screenSize.height * 0.40, 128), 186)
            : min(max(screenSize.height * 0.36, 208), 276)

        VStack(spacing: 8) {
            shortcutPanelHeader(isSingleRowHeader: isSingleRowHeader)

            Divider()
                .overlay(Color.white.opacity(0.12))

            ScrollView(.vertical, showsIndicators: false) {
                switch controller.selectedKeyboardTab {
                case .combos:
                    shortcutCombosTabContent(isWideLayout: isWideLayout)
                case .functionKeys:
                    shortcutFunctionKeysTabContent(isWideLayout: isWideLayout)
                }
            }
            .id(controller.selectedKeyboardTab)
            .frame(maxHeight: maxBodyHeight)
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 10)
        .frame(width: panelWidth)
        .rdLiquidGlass(in: RoundedRectangle(cornerRadius: 22, style: .continuous))
    }

    @ViewBuilder
    private func shortcutPanelHeader(isSingleRowHeader: Bool) -> some View {
        if isSingleRowHeader {
            HStack(spacing: 8) {
                shortcutTabSegmentedControl
                    .fixedSize(horizontal: true, vertical: false)
                ScrollView(.horizontal, showsIndicators: false) {
                    shortcutStickyModifiersRow(showPrefixLabel: false)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                shortcutHeaderUtilityButtons
                    .fixedSize(horizontal: true, vertical: false)
            }
        } else {
            VStack(spacing: 7) {
                HStack(spacing: 8) {
                    shortcutTabSegmentedControl
                    Spacer(minLength: 4)
                    shortcutHeaderUtilityButtons
                }
                ScrollView(.horizontal, showsIndicators: false) {
                    shortcutStickyModifiersRow(showPrefixLabel: true)
                }
            }
        }
    }

    private var shortcutTabSegmentedControl: some View {
        HStack(spacing: 3) {
            ForEach(MobileKeyboardPanelTab.allCases) { tab in
                let isSelected = (controller.selectedKeyboardTab == tab)
                Button {
                    withAnimation(.spring(response: 0.24, dampingFraction: 0.84)) {
                        controller.selectedKeyboardTab = tab
                    }
                } label: {
                    Text(tab.displayName)
                        .font(.system(size: 12, weight: isSelected ? .bold : .semibold))
                        .foregroundStyle(isSelected ? .white : .white.opacity(0.70))
                        .padding(.horizontal, 11)
                        .padding(.vertical, 5.5)
                        .background(
                            isSelected ? Color(uiColor: .systemBlue).opacity(0.82) : Color.clear,
                            in: Capsule(style: .continuous)
                        )
                }
                .buttonStyle(.plain)
            }
        }
        .padding(3)
        .background(Color.black.opacity(0.32), in: Capsule(style: .continuous))
        .overlay(
            Capsule(style: .continuous)
                .strokeBorder(Color.white.opacity(0.12), lineWidth: 0.6)
        )
    }

    @ViewBuilder
    private func shortcutStickyModifiersRow(showPrefixLabel: Bool) -> some View {
        HStack(spacing: 5) {
            if showPrefixLabel {
                Text("修饰键")
                    .font(.system(size: 10.5, weight: .medium))
                    .foregroundStyle(.white.opacity(0.60))
                    .padding(.trailing, 2)
            }

            shortcutModifierPill("Ctrl", active: controller.stickyModifiers.ctrl) {
                controller.toggleStickyCtrl()
            }
            shortcutModifierPill("Alt", active: controller.stickyModifiers.alt) {
                controller.toggleStickyAlt()
            }
            shortcutModifierPill("Shift", active: controller.stickyModifiers.shift) {
                controller.toggleStickyShift()
            }
            shortcutModifierPill("Win", active: controller.stickyModifiers.win) {
                controller.toggleStickyWin()
            }

            if controller.stickyModifiers.hasAny {
                Button {
                    controller.clearStickyModifiers()
                } label: {
                    HStack(spacing: 3) {
                        Image(systemName: "xmark")
                            .font(.system(size: 9, weight: .bold))
                        if showPrefixLabel {
                            Text("清除")
                                .font(.system(size: 10.5, weight: .semibold))
                        }
                    }
                    .foregroundStyle(.white.opacity(0.92))
                    .padding(.horizontal, showPrefixLabel ? 7 : 6)
                    .padding(.vertical, 4.5)
                    .background(Color(uiColor: .systemOrange).opacity(0.75), in: Capsule(style: .continuous))
                }
                .buttonStyle(.plain)
                .accessibilityLabel("清除修饰键")
            }

            if showPrefixLabel {
                Spacer(minLength: 0)
            }
        }
    }

    private var shortcutHeaderUtilityButtons: some View {
        HStack(spacing: 6) {
            Button {
                withAnimation(.spring(response: 0.24, dampingFraction: 0.86)) {
                    controller.switchFromShortcutPanelToSystemKeyboard()
                }
            } label: {
                HStack(spacing: 4) {
                    Image(systemName: "keyboard")
                        .font(.system(size: 11, weight: .semibold))
                    Text("系统键盘")
                        .font(.system(size: 11.5, weight: .semibold))
                        .lineLimit(1)
                }
                .foregroundStyle(.white.opacity(0.92))
                .padding(.horizontal, 9)
                .padding(.vertical, 5.5)
                .background(Color.white.opacity(0.14), in: Capsule(style: .continuous))
                .overlay(
                    Capsule(style: .continuous)
                        .strokeBorder(Color.white.opacity(0.14), lineWidth: 0.5)
                )
            }
            .buttonStyle(.plain)

            Button {
                withAnimation(.spring(response: 0.24, dampingFraction: 0.86)) {
                    controller.closeHotkeyStrip()
                }
            } label: {
                Image(systemName: "chevron.down")
                    .font(.system(size: 12, weight: .bold))
                    .foregroundStyle(.white.opacity(0.86))
                    .frame(width: 28, height: 28)
                    .background(Color.white.opacity(0.14), in: Circle())
            }
            .buttonStyle(.plain)
            .accessibilityLabel("收起快捷键盘")
        }
    }

    @ViewBuilder
    private func shortcutModifierPill(_ title: String, active: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 11, weight: .semibold, design: .monospaced))
                .foregroundStyle(.white)
                .padding(.horizontal, 8)
                .padding(.vertical, 4.5)
                .background(
                    active ? Color(uiColor: .systemBlue).opacity(0.88) : Color.white.opacity(0.12),
                    in: Capsule(style: .continuous)
                )
                .overlay(
                    Capsule(style: .continuous)
                        .strokeBorder(
                            active ? Color.white.opacity(0.45) : Color.white.opacity(0.12),
                            lineWidth: 0.6
                        )
                )
        }
        .buttonStyle(.plain)
    }

    // MARK: Tab 1 — 常用组合

    @ViewBuilder
    private func shortcutCombosTabContent(isWideLayout: Bool) -> some View {
        let columnCount = isWideLayout ? 4 : 3
        let columns = Array(repeating: GridItem(.flexible(), spacing: 6), count: columnCount)

        VStack(alignment: .leading, spacing: 10) {
            ForEach(MobileComboSection.allCases) { section in
                VStack(alignment: .leading, spacing: 6) {
                    Text(section.displayName)
                        .font(.system(size: 11, weight: .semibold))
                        .foregroundStyle(.white.opacity(0.62))
                        .padding(.leading, 2)

                    LazyVGrid(columns: columns, spacing: 6) {
                        ForEach(MobileKeyboardPanelPolicy.combos(in: section)) { combo in
                            shortcutComboKeyCard(combo)
                        }
                    }
                }
            }
        }
        .padding(.vertical, 2)
    }

    @ViewBuilder
    private func shortcutComboKeyCard(_ combo: MobileKeyComboDescriptor) -> some View {
        let isCriticalSystem = (combo.id == "ctrl_alt_del" || combo.id == "win_l")
        Button {
            controller.sendKeyCombo(combo)
        } label: {
            VStack(spacing: 2) {
                Text(combo.label)
                    .font(.system(size: 12.5, weight: .semibold))
                    .foregroundStyle(.white)
                    .lineLimit(1)
                    .minimumScaleFactor(0.80)
                Text(combo.keycapSubtitle)
                    .font(.system(size: 9.5, weight: .medium, design: .monospaced))
                    .foregroundStyle(isCriticalSystem ? Color(hex: 0xFFB86C) : .white.opacity(0.64))
                    .lineLimit(1)
                    .minimumScaleFactor(0.75)
            }
            .frame(maxWidth: .infinity)
            .padding(.horizontal, 6)
            .padding(.vertical, 7.5)
        }
        .buttonStyle(RDShortcutKeycapButtonStyle(isAccentHighlighted: isCriticalSystem))
    }

    // MARK: Tab 2 — 功能键

    @ViewBuilder
    private func shortcutFunctionKeysTabContent(isWideLayout: Bool) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            if isWideLayout {
                HStack(alignment: .top, spacing: 8) {
                    VStack(spacing: 6) {
                        functionSystemNavGrid(columnCount: 6)
                        functionPrimaryEditRow
                    }
                    .frame(maxWidth: .infinity)

                    functionArrowCluster
                        .frame(width: 136)
                }

                functionFKeysGrid(columnCount: 6)
            } else {
                functionSystemNavGrid(columnCount: 4)
                functionPrimaryEditRow

                HStack {
                    Spacer(minLength: 0)
                    functionArrowCluster
                        .frame(width: 164)
                    Spacer(minLength: 0)
                }

                functionFKeysGrid(columnCount: 4)
            }
        }
        .padding(.vertical, 2)
    }

    @ViewBuilder
    private func functionSystemNavGrid(columnCount: Int) -> some View {
        let columns = Array(repeating: GridItem(.flexible(), spacing: 5), count: columnCount)
        LazyVGrid(columns: columns, spacing: 5) {
            ForEach(MobileKeyboardPanelPolicy.compactSystemAndNavKeys) { key in
                functionKeyButton(key, height: 32)
            }
        }
    }

    private var functionPrimaryEditRow: some View {
        HStack(spacing: 5) {
            ForEach(MobileKeyboardPanelPolicy.primaryEditingKeys) { key in
                Button {
                    controller.sendFunctionKey(key)
                } label: {
                    HStack(spacing: 4) {
                        Text(key.label)
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundStyle(.white)
                            .lineLimit(1)
                        if let subtitle = key.keycapSubtitle {
                            Text(subtitle)
                                .font(.system(size: 9.5, weight: .medium, design: .monospaced))
                                .foregroundStyle(.white.opacity(0.60))
                                .lineLimit(1)
                        }
                    }
                    .frame(maxWidth: .infinity)
                    .frame(height: 33)
                }
                .buttonStyle(RDShortcutKeycapButtonStyle(isAccentHighlighted: key.id == "enter"))
            }
        }
    }

    private var functionArrowCluster: some View {
        VStack(spacing: 5) {
            HStack(spacing: 5) {
                Color.clear.frame(maxWidth: .infinity, maxHeight: 31)
                functionArrowKeyButton(MobileKeyboardPanelPolicy.arrowUpKey)
                Color.clear.frame(maxWidth: .infinity, maxHeight: 31)
            }
            HStack(spacing: 5) {
                functionArrowKeyButton(MobileKeyboardPanelPolicy.arrowLeftKey)
                functionArrowKeyButton(MobileKeyboardPanelPolicy.arrowDownKey)
                functionArrowKeyButton(MobileKeyboardPanelPolicy.arrowRightKey)
            }
        }
        .padding(6)
        .background(Color.black.opacity(0.24), in: RoundedRectangle(cornerRadius: 12, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .strokeBorder(Color.white.opacity(0.10), lineWidth: 0.5)
        )
    }

    @ViewBuilder
    private func functionArrowKeyButton(_ key: MobileFunctionKeyDescriptor) -> some View {
        Button {
            controller.sendFunctionKey(key)
        } label: {
            Text(key.label)
                .font(.system(size: 14, weight: .bold))
                .foregroundStyle(.white)
                .frame(maxWidth: .infinity)
                .frame(height: 31)
        }
        .buttonStyle(RDShortcutKeycapButtonStyle())
    }

    @ViewBuilder
    private func functionFKeysGrid(columnCount: Int) -> some View {
        let columns = Array(repeating: GridItem(.flexible(), spacing: 5), count: columnCount)
        LazyVGrid(columns: columns, spacing: 5) {
            ForEach(MobileKeyboardPanelPolicy.fKeys) { key in
                functionKeyButton(key, height: 30)
            }
        }
    }

    @ViewBuilder
    private func functionKeyButton(_ key: MobileFunctionKeyDescriptor, height: CGFloat) -> some View {
        Button {
            controller.sendFunctionKey(key)
        } label: {
            Text(key.label)
                .font(.system(size: 11.5, weight: .semibold, design: .monospaced))
                .foregroundStyle(.white)
                .lineLimit(1)
                .minimumScaleFactor(0.75)
                .frame(maxWidth: .infinity)
                .frame(height: height)
        }
        .buttonStyle(RDShortcutKeycapButtonStyle())
    }

    // MARK: - Telemetry HUD

    private var telemetryHudCard: some View {
        let m = controller.latestMetrics
        let mbps = m.bitrateKbps > 0 ? Double(m.bitrateKbps) / 1000.0 : Double(controller.currentOptions.bitrateMbps)
        let resText = (m.videoWidth > 0 && m.videoHeight > 0)
            ? "\(m.videoWidth)×\(m.videoHeight)"
            : "\(controller.currentOptions.width)×\(controller.currentOptions.height)"

        return VStack(alignment: .leading, spacing: 2) {
            if controller.isPublicRelay {
                HStack(spacing: 6) {
                    HStack(spacing: 3) {
                        Image(systemName: "exclamationmark.triangle.fill")
                            .font(.system(size: 9))
                        Text("公共中继 · 带宽受限")
                            .font(.system(size: 9.5, weight: .bold))
                    }
                    .foregroundStyle(Color(hex: 0xFFD60A))
                    .padding(.horizontal, 6)
                    .padding(.vertical, 2)
                    .background(Color(uiColor: .systemOrange).opacity(0.28), in: Capsule(style: .continuous))

                    if controller.currentOptions.preset != .saver {
                        Button {
                            controller.applyLowBitrateRelayPreset()
                        } label: {
                            Text("切省流")
                                .font(.system(size: 9.5, weight: .semibold))
                                .foregroundStyle(.white)
                                .padding(.horizontal, 6)
                                .padding(.vertical, 2)
                                .background(Color.white.opacity(0.18), in: Capsule(style: .continuous))
                        }
                        .buttonStyle(.plain)
                    }
                }
                .padding(.bottom, 2)
            }
            HStack(spacing: 4) {
                Circle()
                    .fill(controller.statusDotColor)
                    .frame(width: 5.5, height: 5.5)
                Text("\(controller.linkHint) · \(resText) · \(m.codecDisplayName)")
                    .font(.system(size: 10, weight: .semibold))
                    .foregroundStyle(.white.opacity(0.92))
            }
            Text(String(format: "FPS %.1f (收 %.1f) · 丢帧 %u", m.renderedFps, m.receivedFps, m.droppedFrames))
                .font(.system(size: 10, weight: .semibold, design: .monospaced))
                .foregroundStyle(Color(hex: 0x52E57B))
            Text(String(format: "解码 %.1fms · RTT %@ · %.1f Mbps", m.decodeTimeMs, m.rttMs > 0 ? "\(m.rttMs)ms" : "--", mbps))
                .font(.system(size: 9.5, weight: .medium, design: .monospaced))
                .foregroundStyle(.white.opacity(0.84))
        }
        .shadow(color: Color.black.opacity(0.75), radius: 1.5, x: 0, y: 0.5)
        .padding(.horizontal, 10)
        .padding(.vertical, 6)
        .rdLiquidGlassClear(in: RoundedRectangle(cornerRadius: 14, style: .continuous))
    }

    // MARK: - Center Connecting / Error Card

    private var centerStatusCard: some View {
        VStack(spacing: 12) {
            if !controller.statusCardShowRetry {
                ProgressView()
                    .controlSize(.large)
                    .tint(Color(uiColor: .systemBlue))
            }
            Text(controller.statusCardTitle)
                .font(.headline)
                .foregroundStyle(.white)
                .multilineTextAlignment(.center)
            if !controller.statusCardDetail.isEmpty {
                Text(controller.statusCardDetail)
                    .font(.footnote)
                    .foregroundStyle(.white.opacity(0.75))
                    .multilineTextAlignment(.center)
            }
            HStack(spacing: 10) {
                if controller.statusCardShowRetry {
                    Button("重试连接") {
                        controller.startOrReconnect(cancelExisting: false)
                    }
                    .buttonStyle(RDSessionControlButtonStyle(tone: .active, horizontalPadding: 14, verticalPadding: 8))
                }
                Button(controller.statusCardShowRetry ? "退出" : "取消连接") {
                    controller.cancelAndDisconnect()
                }
                .buttonStyle(RDSessionControlButtonStyle(horizontalPadding: 14, verticalPadding: 8))
            }
            .padding(.top, 4)
        }
        .padding(.horizontal, 24)
        .padding(.vertical, 22)
        .frame(maxWidth: 380)
        .rdLiquidGlass(in: RoundedRectangle(cornerRadius: 26, style: .continuous))
        .padding(24)
    }
}

// MARK: - Shortcut Keyboard Keycap Button Style

private struct RDShortcutKeycapButtonStyle: ButtonStyle {
    var isAccentHighlighted: Bool = false

    func makeBody(configuration: Configuration) -> some View {
        let shape = RoundedRectangle(cornerRadius: 10, style: .continuous)
        let bgColor: Color = {
            if isAccentHighlighted {
                return configuration.isPressed
                    ? Color(uiColor: .systemBlue).opacity(0.42)
                    : Color.white.opacity(0.16)
            }
            return Color.white.opacity(configuration.isPressed ? 0.28 : 0.12)
        }()
        let borderColor: Color = {
            if isAccentHighlighted {
                return Color.white.opacity(configuration.isPressed ? 0.42 : 0.24)
            }
            return Color.white.opacity(configuration.isPressed ? 0.34 : 0.12)
        }()

        configuration.label
            .background(bgColor, in: shape)
            .overlay(shape.strokeBorder(borderColor, lineWidth: 0.6))
            .scaleEffect(configuration.isPressed ? 0.96 : 1.0)
            .animation(.spring(response: 0.18, dampingFraction: 0.82), value: configuration.isPressed)
    }
}

// MARK: - Session Quality Sheet

private struct IOSQualitySheet: View {
    @ObservedObject var controller: MobileRemoteSessionController
    @Environment(\.dismiss) private var dismiss

    private static let resolutions: [(label: String, w: Int, h: Int)] = [
        ("1280 × 720", 1280, 720),
        ("1920 × 1080", 1920, 1080),
        ("2560 × 1440", 2560, 1440),
        ("2560 × 1600", 2560, 1600),
        ("3840 × 2160", 3840, 2160),
    ]
    private static let fpsList: [Int] = [30, 60, 90, 120]

    var body: some View {
        NavigationStack {
            Form {
                if controller.isPublicRelay {
                    Section {
                        HStack(alignment: .top, spacing: 10) {
                            Image(systemName: "exclamationmark.triangle.fill")
                                .foregroundStyle(Color(uiColor: .systemOrange))
                            VStack(alignment: .leading, spacing: 4) {
                                Text("公共中继 · 带宽受限")
                                    .font(.subheadline.weight(.semibold))
                                    .foregroundStyle(Color(uiColor: .systemOrange))
                                Text("当前会话通过公共节点中继转发，高码率可能导致抖动或掉帧。建议一键切换「省流」低码率预设，或部署自建中继以获得满速带宽。")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                        }
                        Button {
                            controller.applyLowBitrateRelayPreset()
                            dismiss()
                        } label: {
                            HStack(spacing: 6) {
                                Image(systemName: "bolt.shield.fill")
                                    .imageScale(.small)
                                Text("一键切换省流画质并重连")
                                    .font(.subheadline.weight(.semibold))
                            }
                            .frame(maxWidth: .infinity)
                        }
                        .rdGlassProminentButton(tint: Color(uiColor: .systemOrange))
                    } header: {
                        Text("链路提示")
                    }
                }

                Section("预设画质") {
                    ScrollView(.horizontal, showsIndicators: false) {
                        RDGlassContainer(spacing: 8) {
                            HStack(spacing: 8) {
                                presetBtn("1080p60") {
                                    var o = StreamOptions.fromPreset(.custom)
                                    o.width = 1920; o.height = 1080; o.fps = 60; o.bitrateMbps = 22
                                    controller.draftOptions = o
                                }
                                presetBtn("1080p120") { controller.draftOptions = StreamOptions.fromPreset(.ultra120) }
                                presetBtn("2K60") { controller.draftOptions = StreamOptions.fromPreset(.high2K) }
                                presetBtn("省流") { controller.draftOptions = StreamOptions.fromPreset(.saver) }
                            }
                            .padding(.vertical, 4)
                        }
                    }
                    Text(controller.codecCapabilityHint)
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                }

                Section("视频参数（应用后自动重连）") {
                    Picker("分辨率", selection: Binding(
                        get: { "\(controller.draftOptions.width)x\(controller.draftOptions.height)" },
                        set: { raw in
                            let p = raw.split(separator: "x").compactMap { Int($0) }
                            if p.count == 2 {
                                controller.draftOptions.width = p[0]
                                controller.draftOptions.height = p[1]
                                controller.draftOptions.preset = .custom
                            }
                        }
                    )) {
                        ForEach(Self.resolutions, id: \.label) { r in
                            Text(r.label).tag("\(r.w)x\(r.h)")
                        }
                    }

                    Picker("帧率", selection: $controller.draftOptions.fps) {
                        ForEach(Self.fpsList, id: \.self) { f in Text("\(f) FPS").tag(f) }
                    }

                    Picker("编码", selection: $controller.draftOptions.codec) {
                        Text("自动").tag(VideoCodecPreference.auto)
                        Text("H.264").tag(VideoCodecPreference.h264)
                        Text("HEVC").tag(VideoCodecPreference.h265)
                        Text("AV1").tag(VideoCodecPreference.av1)
                    }

                    VStack(alignment: .leading) {
                        HStack {
                            Text("码率")
                            Spacer()
                            Text("\(controller.draftOptions.bitrateMbps) Mbps")
                                .monospacedDigit()
                                .foregroundStyle(.secondary)
                        }
                        Slider(
                            value: Binding(
                                get: { Double(controller.draftOptions.bitrateMbps) },
                                set: { controller.draftOptions.bitrateMbps = Int($0.rounded()) }
                            ),
                            in: 2...150,
                            step: 1
                        )
                    }
                }

                Section("实时 GPU CAS 锐化（立即生效）") {
                    VStack(alignment: .leading) {
                        HStack {
                            Text("锐化强度")
                            Spacer()
                            Text("\(controller.draftOptions.sharpeningPercent)%")
                                .monospacedDigit()
                                .foregroundStyle(.secondary)
                        }
                        Slider(
                            value: Binding(
                                get: { Double(controller.draftOptions.sharpeningPercent) },
                                set: { controller.applyLiveSharpening(Int($0.rounded())) }
                            ),
                            in: 0...100,
                            step: 1
                        )
                    }
                }

                Section("高级选项") {
                    Toggle("硬件解码 (VideoToolbox)", isOn: $controller.draftOptions.hardwareDecoding)
                    Toggle("Full Range (0-255)", isOn: $controller.draftOptions.fullColorRange)
                    Toggle("10-bit 色彩", isOn: $controller.draftOptions.enable10Bit)
                    Toggle("YUV 4:4:4", isOn: $controller.draftOptions.enableYuv444)
                    Toggle("自动匹配远程分辨率", isOn: Binding(
                        get: { controller.autoMatchResolution },
                        set: { controller.setAutoMatchResolution($0) }
                    ))
                    .disabled(!controller.hasPeerChannel)

                    if controller.hasPeerChannel {
                        Button("恢复远程主机原分辨率") {
                            Task { await controller.restoreRemoteResolution() }
                        }
                    }
                }
            }
            .navigationTitle("实时画质与编码")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("关闭") { dismiss() }
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button("应用并重连") {
                        controller.applyDraftQualityAndReconnect()
                    }
                    .fontWeight(.semibold)
                }
            }
        }
    }

    @ViewBuilder
    private func presetBtn(_ title: String, action: @escaping () -> Void) -> some View {
        Button(title, action: action)
            .font(.subheadline.weight(.medium))
            .rdGlassButton()
            .controlSize(.small)
    }
}

// MARK: - Session Privacy 2.0 Sheet

private struct IOSPrivacySheet: View {
    @ObservedObject var controller: MobileRemoteSessionController
    @Environment(\.dismiss) private var dismiss

    private var connected: Bool { controller.activeSession != nil && !controller.showStatusCard }

    private var status: String {
        guard connected else { return "未连接" }
        if controller.privacyBusy { return "处理中…" }
        guard let enabled = controller.privacyEnabled else { return "待确认" }
        return enabled ? "已开启" : "已关闭"
    }

    var body: some View {
        NavigationStack {
            List {
                if controller.hasPeerChannel {
                    Section {
                        LabeledContent("防窥状态", value: status)
                        if let message = controller.privacyMessage {
                            Text(message).font(.footnote).foregroundStyle(.secondary)
                        }
                        Button("刷新状态") {
                            controller.refreshPrivacy()
                            Task { await controller.refreshRemotePrivacyTheme() }
                        }
                    } footer: {
                        Text("开启后，电脑物理屏幕会显示所选防窥遮罩或伪装皮肤，手机仍可正常查看和操作桌面；若本地强行解除，手机会通过实时事件流即时预警。")
                    }

                    Section("开关控制") {
                        Button("开启防窥") { controller.setPrivacyScreen(true) }
                            .disabled(controller.privacyEnabled == true)
                        Button("关闭防窥") { controller.setPrivacyScreen(false) }
                            .disabled(controller.privacyEnabled == false)
                    }

                    if let theme = controller.remotePrivacyTheme, !theme.supported {
                        Section("动态伪装皮肤") {
                            Text(theme.message ?? "目标主机版本较旧，不支持动态伪装皮肤。")
                                .font(.footnote)
                                .foregroundStyle(.secondary)
                        }
                    } else {
                        Section("远程热切伪装皮肤（防窥 2.0）") {
                            Picker("遮罩模式", selection: $controller.remoteThemeModeDraft) {
                                Text("默认纯黑").tag(PrivacyBackdropMode.solidBlack)
                                Text("动态皮肤").tag(PrivacyBackdropMode.builtInTheme)
                                if controller.remotePrivacyTheme?.hasCustomMedia == true {
                                    Text("自定义图/GIF").tag(PrivacyBackdropMode.customMedia)
                                }
                            }
                            .pickerStyle(.segmented)

                            if controller.remoteThemeModeDraft == .builtInTheme {
                                ForEach(PrivacyThemeIds.all, id: \.self) { tid in
                                    Button {
                                        controller.selectRemotePrivacyThemeId(tid)
                                    } label: {
                                        HStack(spacing: 10) {
                                            Image(systemName: PrivacyThemeIds.systemImage(for: tid))
                                                .foregroundStyle(controller.remoteThemeIdDraft == tid ? Color(uiColor: .systemBlue) : Color.secondary)
                                                .frame(width: 22)
                                            VStack(alignment: .leading, spacing: 2) {
                                                Text(PrivacyThemeIds.displayName(for: tid))
                                                    .foregroundStyle(.primary)
                                                Text(PrivacyThemeIds.subtitleHint(for: tid))
                                                    .font(.caption)
                                                    .foregroundStyle(.secondary)
                                            }
                                            Spacer()
                                            if controller.remoteThemeIdDraft == tid {
                                                Image(systemName: "checkmark")
                                                    .font(.footnote.weight(.semibold))
                                                    .foregroundStyle(Color(uiColor: .systemBlue))
                                            }
                                        }
                                    }
                                }

                                let subChoices = PrivacyThemeIds.subModeChoices(for: controller.remoteThemeIdDraft)
                                if !subChoices.isEmpty {
                                    Picker("子样式", selection: $controller.remoteThemeSubModeDraft) {
                                        ForEach(subChoices, id: \.id) { c in
                                            Text(c.label).tag(c.id)
                                        }
                                    }
                                }

                                TextField(
                                    "主标题（留空使用默认）",
                                    text: $controller.remoteThemeTitleDraft
                                )
                                TextField(
                                    "副标题（留空使用默认）",
                                    text: $controller.remoteThemeSubtitleDraft
                                )

                                if controller.remoteThemeIdDraft == PrivacyThemeIds.pomodoroBoard {
                                    Picker("倒计时时长", selection: $controller.remoteThemeCountdownMinutesDraft) {
                                        ForEach([15, 25, 30, 45, 60, 90], id: \.self) { mins in
                                            Text("\(mins) 分钟").tag(mins)
                                        }
                                    }
                                    Button("重置并立即开始计时") {
                                        Task { await controller.applyRemotePrivacyTheme(resetCountdown: true) }
                                    }
                                    .disabled(controller.isRemotePrivacyThemeBusy)
                                }
                            }

                            Button {
                                Task { await controller.applyRemotePrivacyTheme(resetCountdown: false) }
                            } label: {
                                HStack {
                                    if controller.isRemotePrivacyThemeBusy {
                                        ProgressView().controlSize(.small)
                                    }
                                    Text(controller.remoteThemeModeDraft == .builtInTheme ? "实时应用伪装皮肤" : "应用遮罩模式")
                                        .fontWeight(.semibold)
                                }
                            }
                            .disabled(controller.isRemotePrivacyThemeBusy)
                        }
                    }
                } else {
                    Text("此连接没有设备控制通道。请从同一账号的同步设备列表发起远控。")
                }
            }
            .disabled(!connected || controller.privacyBusy)
            .navigationTitle("电脑防窥 2.0")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("完成") { dismiss() }
                }
            }
        }
        .presentationDetents([.medium, .large])
    }
}

// MARK: - Session Clipboard Sheet

private struct IOSClipboardSheet: View {
    @ObservedObject var controller: MobileRemoteSessionController
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            List {
                Section("双向文本同步") {
                    Toggle("自动同步剪贴板（防回声去重）", isOn: Binding(
                        get: { controller.clipboardSyncEnabled },
                        set: { _ in controller.toggleClipboardAutoSync() }
                    ))
                }

                Section("手动触发") {
                    Button {
                        Task {
                            await controller.pushClipboardToRemote()
                            dismiss()
                        }
                    } label: {
                        Label("推送本机剪贴板到远程主机", systemImage: "arrow.up.doc")
                    }

                    Button {
                        Task {
                            await controller.pullClipboardFromRemote()
                            dismiss()
                        }
                    } label: {
                        Label("拉取远程剪贴板到本机", systemImage: "arrow.down.doc")
                    }
                }
            }
            .navigationTitle("剪贴板同步")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("关闭") { dismiss() }
                }
            }
        }
        .presentationDetents([.medium])
    }
}

// MARK: - Touch Gesture Help Sheet

private struct IOSHelpSheet: View {
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            List {
                Section("平板触控（默认）") {
                    Label("单指轻点 / 双击：落点左键单击 / 双击（零延迟响应）", systemImage: "hand.tap")
                    Label("单指上下 / 左右滑动：自然网页滚动与惯性滑屏，不误选文本", systemImage: "scroll")
                    Label("单指长按（震动提示）后抬手：目标位置鼠标右键菜单", systemImage: "hand.point.up.left")
                    Label("单指长按（震动提示）后继续拖动：左键拖拽 / 框选文本 / 拖移窗口", systemImage: "hand.draw")
                    Label("双指轻点：快捷右键；双指捏合 / 拖动：1:1 缩放与平移画面", systemImage: "arrow.up.left.and.arrow.down.right")
                }
                Section("触控板") {
                    Label("单指滑动：速度自适应相对移动虚拟指针，抬手后从原位继续", systemImage: "cursorarrow.motionlines")
                    Label("单指轻点：左键点击；双击按住拖动或长按后拖动：左键拖拽", systemImage: "hand.tap")
                    Label("单指长按抬手 / 双指轻点：鼠标右键", systemImage: "hand.point.up.left")
                    Label("双指平行滑动：自然滚轮与惯性；双指捏合（或放大后拖动）：缩放与平移", systemImage: "scroll")
                }
                Section("键盘、悬浮胶囊与灵动岛") {
                    Label("悬浮胶囊支持拖移吸附至屏幕四边，静置 3 秒自动收窄为贴边细条，轻点即可按所在边缘展开控制栏", systemImage: "capsule")
                    Label("灵动岛模式（支持灵动岛的 iPhone 可在设置启用）：轻点查看设备与延迟，长按展开控制栏", systemImage: "iphone.gen3")
                    Label("支持蓝牙/妙控外接键盘硬件按键直通", systemImage: "keyboard")
                    Label("点击「键盘」可调出系统输入法发送中文/英文，顶部快捷栏支持一键切回快捷键盘", systemImage: "textformat")
                    Label("点击「快捷键」打开 PC 快捷键盘面板：包含「常用组合」（复制粘贴、切换窗口、区域截屏、安全选项等）与「功能键」（方向键、Esc/Del/Home/End、F1-F12 及 Ctrl/Alt/Shift/Win 组合修饰键）", systemImage: "command")
                }
            }
            .navigationTitle("操作手势指南")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("完成") { dismiss() }
                }
            }
        }
        .presentationDetents([.medium, .large])
    }
}
