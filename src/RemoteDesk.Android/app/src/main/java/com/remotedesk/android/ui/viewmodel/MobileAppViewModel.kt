package com.remotedesk.android.ui.viewmodel

import com.remotedesk.android.update.AppUpdates

import android.app.Application
import android.content.ClipData
import android.content.ClipboardManager
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.remotedesk.android.RemoteDeskApp
import com.remotedesk.android.gamestream.AutoPairOrchestrator
import com.remotedesk.android.gamestream.AutoPairStatus
import com.remotedesk.android.gamestream.GameStreamClient
import com.remotedesk.android.gamestream.GameStreamIdentity
import com.remotedesk.android.models.AccountSettings
import com.remotedesk.android.models.AgentClipboardSetRequestDto
import com.remotedesk.android.models.AgentIpcConstants
import com.remotedesk.android.models.AgentPeerInfoDto
import com.remotedesk.android.models.DeviceProfile
import com.remotedesk.android.models.DirectP2PCachedDevice
import com.remotedesk.android.models.DirectP2PConfig
import com.remotedesk.android.models.DirectP2PInviteTargetHost
import com.remotedesk.android.models.DirectP2PInviteUri
import com.remotedesk.android.models.DirectP2PKeyDeriver
import com.remotedesk.android.models.EasyTierConfig
import com.remotedesk.android.models.EasyTierPeerHelpers
import com.remotedesk.android.models.EasyTierPeerInfo
import com.remotedesk.android.models.EasyTierRouteMode
import com.remotedesk.android.models.HardwareMetricsSnapshot
import com.remotedesk.android.models.LiteConsoleErrorCodes
import com.remotedesk.android.models.NetworkMode
import com.remotedesk.android.models.RemoteFileEntry
import com.remotedesk.android.models.RemoteFileLocation
import com.remotedesk.android.models.RemoteProcessInfo
import com.remotedesk.android.models.ReplaySettingsPolicy
import com.remotedesk.android.models.StreamOptions
import com.remotedesk.android.models.StreamQualityPreset
import com.remotedesk.android.models.SyncApiException
import com.remotedesk.android.models.SyncCheckinRequest
import com.remotedesk.android.models.SyncedDeviceInfo
import com.remotedesk.android.models.TerminalMessage
import com.remotedesk.android.models.TerminalMessageTypes
import com.remotedesk.android.models.ThumbnailResult
import com.remotedesk.android.network.AgentPeerClient
import com.remotedesk.android.network.DirectP2PDiscoveredDevice
import com.remotedesk.android.network.DirectP2PPeerDiscovery
import com.remotedesk.android.network.EasyTierFfiBridge
import com.remotedesk.android.network.EasyTierNoTunConfig
import com.remotedesk.android.network.EasyTierNoTunConfigBuilder
import com.remotedesk.android.network.EasyTierPortForwardProto
import com.remotedesk.android.network.EasyTierPortForwardRule
import com.remotedesk.android.network.PublicRelayCache
import com.remotedesk.android.network.PublicRelayCatalog
import com.remotedesk.android.network.PublicRelayPeerEntry
import com.remotedesk.android.network.SyncApiClient
import com.remotedesk.android.network.TerminalSessionListener
import com.remotedesk.android.network.TerminalWebSocketHandle
import com.remotedesk.android.policies.CapsuleDockState
import com.remotedesk.android.policies.DeviceIdentityHelper
import com.remotedesk.android.policies.LiteConsolePolicy
import com.remotedesk.android.policies.PeerAddState
import com.remotedesk.android.policies.PeerClassification
import com.remotedesk.android.policies.ShareIntentPayload
import com.remotedesk.android.policies.StreamViewportMapper
import com.remotedesk.android.security.CryptoHexHelpers
import com.remotedesk.android.security.SecretProtector
import com.remotedesk.android.storage.AppSettings
import com.remotedesk.android.storage.SettingsStore
import com.remotedesk.android.streaming.StreamSessionManager
import com.remotedesk.android.ui.theme.AppThemeMode
import com.remotedesk.android.ui.theme.RDBadgeTone
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.io.File
import java.net.Inet4Address
import java.net.Inet6Address
import java.net.NetworkInterface
import java.util.UUID

enum class AndroidTouchMode(val rawValue: String, val displayName: String) {
    DIRECT_TOUCH("directTouch", "平板触控"),
    TRACKPAD("trackpad", "触控板");

    companion object {
        fun fromRaw(raw: String?): AndroidTouchMode =
            entries.firstOrNull { it.rawValue == raw } ?: DIRECT_TOUCH
    }
}

enum class DeviceLockStatus {
    IDLE,
    BEING_CONTROLLED,
    CONTROLLING;

    companion object {
        fun parse(rawState: String?): DeviceLockStatus = when {
            rawState.equals("controlled", ignoreCase = true) -> BEING_CONTROLLED
            rawState.equals("controlling", ignoreCase = true) -> CONTROLLING
            else -> IDLE
        }

        fun canInitiateConnection(
            targetStatus: DeviceLockStatus,
            isControlledByLocal: Boolean,
        ): Pair<Boolean, String?> {
            if (targetStatus == BEING_CONTROLLED && !isControlledByLocal) {
                return false to "该设备当前正被其他设备远控，暂不可连接。"
            }
            if (targetStatus == CONTROLLING) {
                return false to "该设备当前正在远控其他设备，期间不可被远控。"
            }
            return true to null
        }
    }
}

enum class LiteConsoleTab(val title: String) {
    FILES("文件"),
    PROCESSES("进程"),
    TERMINAL("终端"),
}

typealias ProcessSortOrder = com.remotedesk.android.policies.ProcessSortOrder

data class LiteConsoleTransferState(
    val fileName: String,
    val isUpload: Boolean,
    val bytesTransferred: Long = 0L,
    val totalBytes: Long = 0L,
    val fraction: Float = 0f,
    val statusText: String = "",
    val isFinished: Boolean = false,
    val error: String? = null,
)

data class LiteConsoleUiState(
    val activeDevice: UnifiedDeviceItem? = null,
    val resolvedHost: String? = null,
    val resolvedAgentPort: Int = AgentIpcConstants.DEFAULT_AGENT_PORT,
    val resolvedAuthKey: String? = null,
    val linkHint: String = "",
    val isConnecting: Boolean = false,
    val connectionError: String? = null,
    val peerInfo: AgentPeerInfoDto? = null,
    val selectedTab: LiteConsoleTab = LiteConsoleTab.FILES,
    // PIN Unlock
    val requiresPinUnlock: Boolean = false,
    val pinPromptMessage: String? = null,
    val isVerifyingPin: Boolean = false,
    // Live Metrics & Privacy-Gated Thumbnail
    val liveMetrics: HardwareMetricsSnapshot? = null,
    val thumbnailBytes: ByteArray? = null,
    val thumbnailWidth: Int = 0,
    val thumbnailHeight: Int = 0,
    val thumbnailBlockedReason: String? = null,
    val thumbnailBlockedMessage: String? = null,
    val thumbnailUnsupported: Boolean = false,
    val thumbnailLoading: Boolean = false,
    // Files Tab
    val currentPath: String? = null,
    val parentPath: String? = null,
    val roots: List<RemoteFileLocation> = emptyList(),
    val quickLinks: List<RemoteFileLocation> = emptyList(),
    val entries: List<RemoteFileEntry> = emptyList(),
    val filesLoading: Boolean = false,
    val filesError: String? = null,
    val filesFeatureDisabled: Boolean = false,
    val filesUnsupported: Boolean = false,
    val activeTransfer: LiteConsoleTransferState? = null,
    // Processes Tab
    val processes: List<RemoteProcessInfo> = emptyList(),
    val processesLoading: Boolean = false,
    val processesError: String? = null,
    val processesFeatureDisabled: Boolean = false,
    val processesUnsupported: Boolean = false,
    val processSearchQuery: String = "",
    val processSortBy: ProcessSortOrder = ProcessSortOrder.CPU,
    val killingPid: Int? = null,
    // Mini Terminal Tab
    val terminalConnected: Boolean = false,
    val terminalConnecting: Boolean = false,
    val terminalShell: String? = null,
    val terminalOutput: String = "",
    val terminalFeatureDisabled: Boolean = false,
    val terminalUnsupported: Boolean = false,
    val terminalError: String? = null,
) {
    val filteredProcesses: List<RemoteProcessInfo>
        get() {
            val q = processSearchQuery.trim()
            val base = if (q.isEmpty()) {
                processes
            } else {
                processes.filter {
                    it.name.contains(q, ignoreCase = true) ||
                        it.pid.toString().contains(q) ||
                        (it.userName?.contains(q, ignoreCase = true) == true)
                }
            }
            return LiteConsolePolicy.sortProcesses(base, processSortBy)
        }
}

data class QuickSendUiState(
    val payload: ShareIntentPayload? = null,
    val isSending: Boolean = false,
    val targetDevice: UnifiedDeviceItem? = null,
    val currentItemIndex: Int = 0,
    val totalItems: Int = 0,
    val currentFileName: String? = null,
    val progressFraction: Float = 0f,
    val statusMessage: String? = null,
    val errorMessage: String? = null,
    val requiresPinForDevice: UnifiedDeviceItem? = null,
    val pinPromptHint: String? = null,
    val completed: Boolean = false,
)

data class UnifiedDeviceItem(
    val uniqueKey: String,
    val isCloudSynced: Boolean,
    val isDirectP2P: Boolean = false,
    val isPublicRelay: Boolean = false,
    val syncedDevice: SyncedDeviceInfo?,
    val directP2PDevice: DirectP2PDiscoveredDevice? = null,
    val manualProfile: DeviceProfile?,
    val displayName: String,
    val primaryHost: String,
    val targetSubtitle: String,
    val osBadge: String?,
    val isOnline: Boolean,
    val linkBadgeText: String,
    val linkBadgeTone: RDBadgeTone,
    val isBusy: Boolean,
    val busyDetail: String?,
    val streamOptions: StreamOptions,
    val streamAppName: String,
    val securityPinRequired: Boolean,
    val deviceKey: String?,
    val hardwareMetrics: HardwareMetricsSnapshot? = null,
) {
    val supportsAgentFeatures: Boolean
        get() = isCloudSynced || isDirectP2P

    fun toDeviceProfile(overrideHost: String? = null): DeviceProfile {
        if (manualProfile != null && overrideHost == null) {
            return manualProfile
        }
        val host = overrideHost ?: primaryHost
        return try {
            DeviceProfile.create(
                name = displayName,
                hostAddress = host.ifEmpty { "127.0.0.1" },
                stream = streamOptions,
                streamAppName = streamAppName,
            )
        } catch (_: Exception) {
            DeviceProfile.create(name = "远程设备", hostAddress = "127.0.0.1")
        }
    }
}

data class EasyTierPeerRow(
    val id: String,
    val peer: EasyTierPeerInfo,
    val isSelf: Boolean,
    val classification: PeerClassification,
    val displayHostname: String,
    val displayVirtualIpv4: String,
    val connectionBadgeText: String,
    val connectionBadgeTone: RDBadgeTone,
    val latencyText: String,
    val protocolText: String,
) {
    val canAddAsDevice: Boolean get() = classification.state == PeerAddState.CanAdd
    val isAlreadyAdded: Boolean
        get() = classification.state == PeerAddState.AlreadySynced ||
            classification.state == PeerAddState.AlreadyLocal
}

data class AgentPeerSessionContext(
    val agentPort: Int,
    val agentAuthKey: String,
)

data class RemoteSessionLockContext(
    val localDeviceKey: String,
    val localDeviceName: String,
    val targetDeviceKey: String?,
    val syncServerUrl: String?,
    val syncSessionToken: String?,
    val syncServerCertThumbprint: String?,
    val onSyncedDevicesUpdated: ((List<SyncedDeviceInfo>) -> Unit)?,
)

data class ActiveMobileSessionLaunch(
    val id: String = UUID.randomUUID().toString(),
    val device: DeviceProfile,
    val targetHost: String,
    val linkHint: String,
    val usingEasyTierTunnel: Boolean,
    val isPublicRelay: Boolean = false,
    val targetVirtualIp: String?,
    val targetSunshinePort: Int,
    val targetAgentPort: Int,
    val peerContext: AgentPeerSessionContext?,
    val lockContext: RemoteSessionLockContext?,
)

data class TlsFingerprintMismatchPrompt(
    val id: String = UUID.randomUUID().toString(),
    val expectedThumbprint: String,
    val actualThumbprint: String,
)

data class LocalNetworkInfo(
    val hostName: String,
    val ipv4Addresses: List<String>,
    val ipv6Addresses: List<String>,
)

data class PendingDirectP2PAutoConnect(
    val generation: Long,
    val targetHost: DirectP2PInviteTargetHost?,
    val displayName: String,
    val networkName: String,
    val statusText: String = "正在加入组网并寻找目标主机…",
    val matchedDeviceUniqueKey: String? = null,
)

data class MobileAppUiState(
    val themeMode: AppThemeMode = AppThemeMode.LIGHT,
    val bannerMessage: String? = null,
    val bannerTone: RDBadgeTone = RDBadgeTone.ACCENT,
    val settings: AppSettings = AppSettings(),
    val streamCoreAvailable: Boolean = false,
    val easyTierAvailable: Boolean = false,
    val supportedCodecMask: Int = StreamViewportMapper.CODEC_MASK_H264,
    val codecCapabilityHint: String = "本机解码支持：检测中…",
    val defaultTouchMode: AndroidTouchMode = AndroidTouchMode.DIRECT_TOUCH,
    val hudVisibleByDefault: Boolean = false,
    val preferLandscapeSession: Boolean = true,
    val trackpadSensitivity: Float = 1.25f,
    val capsuleDockState: CapsuleDockState = CapsuleDockState.Default,
    val syncedDevices: List<SyncedDeviceInfo> = emptyList(),
    val unifiedDevices: List<UnifiedDeviceItem> = emptyList(),
    val selectedDeviceKey: String? = null,
    val deviceSearchText: String = "",
    val activeStreamOptions: StreamOptions = StreamOptions.fromPreset(StreamQualityPreset.High2K),
    val isPresentingDeviceSheet: Boolean = false,
    val editingManualDevice: DeviceProfile? = null,
    val pendingDeleteDevice: UnifiedDeviceItem? = null,
    val renamingDeviceItem: UnifiedDeviceItem? = null,
    val renameDeviceInput: String = "",
    val securityPinPromptDevice: UnifiedDeviceItem? = null,
    val securityPinPromptHint: String = "目标设备已启用独立安全密码，请输入安全密码后继续连接：",
    val connectSecurityPinInput: String = "",
    val manualPairPin: String? = null,
    val manualPairDeviceName: String? = null,
    val isConnectingOrPairing: Boolean = false,
    val connectingStatusMessage: String? = null,
    val activeSessionLaunch: ActiveMobileSessionLaunch? = null,
    val isRegisterMode: Boolean = false,
    val syncServerUrlInput: String = "",
    val syncUsernameInput: String = "",
    val syncPasswordInput: String = "",
    val syncInviteCodeInput: String = "",
    val isAuthBusy: Boolean = false,
    val isSyncingDevices: Boolean = false,
    val syncAccountFeedback: String? = null,
    val syncAccountFeedbackIsError: Boolean = false,
    val showResetTlsTrustButton: Boolean = false,
    val pendingTlsMismatchPrompt: TlsFingerprintMismatchPrompt? = null,
    val easyTierRunning: Boolean = false,
    val easyTierVirtualIpv4: String? = null,
    val easyTierDetailMessage: String = "EasyTier no-tun 隧道待命",
    val easyTierPeerRows: List<EasyTierPeerRow> = emptyList(),
    val manualEasyTierPeerUrl: String = "",
    val manualEasyTierNetworkName: String = "",
    val manualEasyTierSecret: String = "",
    val manualEasyTierVirtualIpv4: String = "",
    val manualEasyTierAutoAssign: Boolean = true,
    val easyTierRouteMode: EasyTierRouteMode = EasyTierRouteMode.AUTO_DIRECT,
    val easyTierFeedback: String? = null,
    val localNetworkInfo: LocalNetworkInfo = LocalNetworkInfo(Build.MODEL ?: "Android", emptyList(), emptyList()),
    val localHostRenameInput: String = "",
    val localDeviceKey: String = "",
    val directP2PDevices: List<DirectP2PDiscoveredDevice> = emptyList(),
    val directP2PInviteUri: String? = null,
    val directP2PInviteUriRevealed: Boolean = false,
    val directP2PPasteUriInput: String = "",
    val directP2PAdvancedLabelInput: String = "",
    val directP2PAdvancedNetworkNameInput: String = "",
    val directP2PAdvancedNetworkSecretInput: String = "",
    val directP2PCustomPeerInput: String = "",
    val isDiscoveringDirectP2P: Boolean = false,
    val isRefreshingPublicRelays: Boolean = false,
    val directP2PFeedback: String? = null,
    val directP2PFeedbackIsError: Boolean = false,
    val directP2PPublicRelayFeedback: String? = null,
    val pendingAutoConnect: PendingDirectP2PAutoConnect? = null,
    val highlightedDeviceUniqueKey: String? = null,
    val switchToDevicesTabToken: Long = 0L,
    val liteConsole: LiteConsoleUiState = LiteConsoleUiState(),
    val quickSend: QuickSendUiState = QuickSendUiState(),
) {
    val effectiveNetworkMode: NetworkMode
        get() = settings.getEffectiveNetworkMode()

    val isDirectP2PMode: Boolean
        get() = effectiveNetworkMode == NetworkMode.DIRECT_P2P

    val hasDirectP2PCredentials: Boolean
        get() = settings.directP2P?.hasCredentials == true

    val directP2PMaskedInviteUri: String
        get() = DirectP2PInviteUri.maskForDisplay(directP2PInviteUri)

    val activePublicRelayPeers: List<PublicRelayPeerEntry>
        get() = PublicRelayCatalog.getActivePublicPeers(settings.publicRelayCache)

    val onlineDirectP2PDeviceCount: Int
        get() = directP2PDevices.count { it.isOnline }

    val onlineManagedDeviceCount: Int
        get() = if (isDirectP2PMode) onlineDirectP2PDeviceCount else onlineRemoteDeviceCount

    val isLoggedIn: Boolean
        get() {
            val acct = settings.account ?: return false
            if (acct.serverUrl.isEmpty() || acct.username.isEmpty()) return false
            val token = SecretProtector.tryUnprotect(acct.protectedSessionToken)
            return !token.isNullOrEmpty()
        }

    val localDisplayName: String
        get() = DeviceIdentityHelper.getEffectiveLocalDeviceName(
            configuredLocalName = settings.localDeviceName,
            osHostName = localNetworkInfo.hostName,
        )

    val effectiveLocalVirtualIpv4: String?
        get() = easyTierVirtualIpv4?.takeIf { it.isNotEmpty() }
            ?: settings.account?.assignedVirtualIpv4?.takeIf { it.isNotEmpty() }

    val remoteSyncedDevices: List<SyncedDeviceInfo>
        get() = syncedDevices
            .filter {
                DeviceIdentityHelper.isControllableDevice(it) &&
                    !it.deviceKey.equals(localDeviceKey, ignoreCase = true)
            }
            .sortedWith(
                compareByDescending<SyncedDeviceInfo> { it.isOnline }
                    .thenBy(String.CASE_INSENSITIVE_ORDER) { it.name },
            )

    val onlineRemoteDeviceCount: Int
        get() = remoteSyncedDevices.count { it.isOnline }

    val filteredDevices: List<UnifiedDeviceItem>
        get() {
            val query = deviceSearchText.trim()
            if (query.isEmpty()) return unifiedDevices
            return unifiedDevices.filter {
                it.displayName.contains(query, ignoreCase = true) ||
                    it.primaryHost.contains(query, ignoreCase = true) ||
                    it.targetSubtitle.contains(query, ignoreCase = true) ||
                    (it.osBadge?.contains(query, ignoreCase = true) == true)
            }
        }
}

class MobileAppViewModel(application: Application) : AndroidViewModel(application) {
    internal val updates = AppUpdates(application, viewModelScope)
    private val app = application as RemoteDeskApp
    private val prefs = application.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
    private val settingsStore: SettingsStore = app.settingsStore
    private val syncApi: SyncApiClient = app.syncApiClient
    private val peerClient: AgentPeerClient = app.agentPeerClient
    private val autoPairOrchestrator = AutoPairOrchestrator(peerClient)
    private val easyTierBridge: EasyTierFfiBridge = app.easyTierBridge
    private val capabilityProbe = StreamSessionManager()

    private var cachedIdentity: GameStreamIdentity? = null
    private var activeTunnelTargetIp: String? = null
    private var activeTunnelSunshinePort: Int = 47989
    private var activeTunnelAgentPort: Int = AgentIpcConstants.DEFAULT_AGENT_PORT
    private val easyTierMutex = Mutex()
    private var lastRouteFailureReason: String? = null
    private var lastAgentProbeError: String? = null
    private var pollingJob: Job? = null
    private var easyTierRouteRefreshJob: Job? = null
    private var directP2PDiscoveryJob: Job? = null
    private var autoConnectJob: Job? = null
    private var autoConnectGeneration: Long = 0L
    private var syncMutationVersion: Long = 0L

    private data class CachedConsoleToken(val token: String, val expiresAtUtc: Long)
    private val consoleTokens = mutableMapOf<String, CachedConsoleToken>()
    private var liteConsoleOpenJob: Job? = null
    private var liteConsolePollingJob: Job? = null
    private var liteConsoleTransferJob: Job? = null
    private var liteConsoleForegroundActive: Boolean = false
    private var activeTerminalHandle: TerminalWebSocketHandle? = null
    private var quickSendJob: Job? = null

    private val _uiState = MutableStateFlow(MobileAppUiState())
    val uiState: StateFlow<MobileAppUiState> = _uiState.asStateFlow()

    init {
        loadInitialState()
    }

    override fun onCleared() {
        pollingJob?.cancel()
        easyTierRouteRefreshJob?.cancel()
        directP2PDiscoveryJob?.cancel()
        autoConnectJob?.cancel()
        liteConsoleOpenJob?.cancel()
        liteConsolePollingJob?.cancel()
        liteConsoleTransferJob?.cancel()
        quickSendJob?.cancel()
        activeTerminalHandle?.closeGracefully()
        activeTerminalHandle = null
        super.onCleared()
    }

    private fun loadInitialState() {
        var loadedSettings = try {
            settingsStore.load()
        } catch (_: Exception) {
            showBanner("读取本地配置失败，已使用默认配置。", RDBadgeTone.WARNING)
            AppSettings()
        }

        val savedBackupKey = prefs.getString(KEY_STABLE_DEVICE_KEY, null)?.trim()?.takeIf { it.isNotEmpty() }
        val resolvedKey = loadedSettings.localDeviceKey?.trim()?.takeIf { it.isNotEmpty() }
            ?: savedBackupKey
            ?: CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(16))
        if (savedBackupKey != resolvedKey) {
            prefs.edit().putString(KEY_STABLE_DEVICE_KEY, resolvedKey).apply()
        }
        if (loadedSettings.localDeviceKey != resolvedKey) {
            loadedSettings = loadedSettings.copy(localDeviceKey = resolvedKey)
            persistSettingsQuietly(loadedSettings)
        }

        val savedTheme = prefs.getString(KEY_THEME_MODE, null)
        val themeMode = if (savedTheme != null) {
            AppThemeMode.fromRaw(savedTheme)
        } else if (loadedSettings.useDarkTheme) {
            AppThemeMode.DARK
        } else {
            AppThemeMode.LIGHT
        }

        val touchMode = AndroidTouchMode.fromRaw(prefs.getString(KEY_TOUCH_MODE, null))
        val hudVisible = prefs.getBoolean(KEY_HUD_VISIBLE, false)
        val preferLandscape = prefs.getBoolean(KEY_PREFER_LANDSCAPE, true)
        val sensitivity = prefs.getFloat(KEY_TRACKPAD_SENSITIVITY, 1.25f).coerceIn(0.4f, 3.0f)
        val capsuleDockState = CapsuleDockState.deserialize(prefs.getString(KEY_CAPSULE_DOCK_STATE, null))

        val streamOpts = StreamOptions.normalize(loadedSettings.defaultStream)
        val netInfo = queryLocalNetworkInfo()
        val displayName = DeviceIdentityHelper.getEffectiveLocalDeviceName(
            configuredLocalName = loadedSettings.localDeviceName,
            osHostName = netInfo.hostName,
        )
        val acct = loadedSettings.account
        val et = loadedSettings.easyTier ?: EasyTierConfig()
        val p2p = loadedSettings.directP2P
        val p2pSecret = p2p?.tryUnprotectNetworkSecret()
        val p2pInviteUri = if (p2p != null && !p2pSecret.isNullOrEmpty()) {
            try {
                DirectP2PInviteUri.format(p2p, p2pSecret, includeCustomPeers = true)
            } catch (_: Exception) {
                null
            }
        } else {
            null
        }
        val initialP2PDevices = if (!loadedSettings.directP2PCachedDevices.isNullOrEmpty()) {
            DirectP2PPeerDiscovery.mergeDiscoveryResults(
                onlineProbes = emptyList(),
                existingCachedDevices = loadedSettings.directP2PCachedDevices,
                deviceAliases = loadedSettings.deviceAliases,
                localDeviceKey = loadedSettings.localDeviceKey,
                usingPublicRelay = PublicRelayCatalog.usesPublicRelayPeers(p2p, loadedSettings.publicRelayCache),
            ).devices
        } else {
            emptyList()
        }
        val effectiveRouteMode = if (loadedSettings.getEffectiveNetworkMode() == NetworkMode.DIRECT_P2P && p2p != null) {
            p2p.routeMode
        } else {
            et.routeMode
        }

        _uiState.update {
            it.copy(
                themeMode = themeMode,
                settings = loadedSettings,
                defaultTouchMode = touchMode,
                hudVisibleByDefault = hudVisible,
                preferLandscapeSession = preferLandscape,
                trackpadSensitivity = sensitivity,
                capsuleDockState = capsuleDockState,
                activeStreamOptions = streamOpts,
                localNetworkInfo = netInfo,
                localHostRenameInput = displayName,
                localDeviceKey = loadedSettings.localDeviceKey.orEmpty(),
                syncServerUrlInput = acct?.serverUrl.orEmpty(),
                syncUsernameInput = acct?.username.orEmpty(),
                showResetTlsTrustButton = !acct?.serverCertThumbprint.isNullOrEmpty(),
                manualEasyTierPeerUrl = et.peerUrl,
                manualEasyTierNetworkName = et.networkName,
                manualEasyTierSecret = et.networkSecret,
                manualEasyTierVirtualIpv4 = et.virtualIpv4.orEmpty(),
                manualEasyTierAutoAssign = et.autoAssignIpv4,
                easyTierRouteMode = effectiveRouteMode,
                directP2PDevices = initialP2PDevices,
                directP2PInviteUri = p2pInviteUri,
                directP2PAdvancedLabelInput = p2p?.label.orEmpty(),
                directP2PAdvancedNetworkNameInput = p2p?.networkName.orEmpty(),
                directP2PAdvancedNetworkSecretInput = p2pSecret.orEmpty(),
            )
        }

        refreshCapabilities()
        rebuildUnifiedDevices()
        startBackgroundLoop()
    }

    fun startBackgroundLoop() {
        pollingJob?.cancel()
        pollingJob = viewModelScope.launch {
            while (isActive) {
                refreshAllRuntimeState(includeCloudSync = true)
                val intervalMs = if (_uiState.value.isDirectP2PMode) 15_000L else 25_000L
                delay(intervalMs)
            }
        }
    }

    suspend fun refreshAllRuntimeState(includeCloudSync: Boolean) {
        val netInfo = withContext(Dispatchers.IO) { queryLocalNetworkInfo() }
        _uiState.update { it.copy(localNetworkInfo = netInfo) }
        refreshCapabilities()
        val mode = _uiState.value.effectiveNetworkMode
        if (includeCloudSync && mode == NetworkMode.CLOUD_SYNC && _uiState.value.isLoggedIn) {
            performCloudCheckin(silent = true)
        }
        ensureEasyTierStartedIfConfigured()
        refreshEasyTierStatusNow()
        if (mode == NetworkMode.DIRECT_P2P && _uiState.value.hasDirectP2PCredentials) {
            discoverDirectP2PPeersNow(silent = true)
        }
        rebuildUnifiedDevices()
    }

    fun refreshCapabilities() {
        val scAvail = capabilityProbe.isAvailable
        val mask = capabilityProbe.querySupportedCodecs()
        val summary = StreamViewportMapper.formatCapabilitySummary(mask)
        val hint = if (scAvail) "$summary · MediaCodec" else "$summary（等待原生库就绪）"
        val etAvail = easyTierBridge.isAvailable
        _uiState.update {
            it.copy(
                streamCoreAvailable = scAvail,
                supportedCodecMask = mask,
                codecCapabilityHint = hint,
                easyTierAvailable = etAvail,
            )
        }
    }

    // MARK: - UI Preferences & Banner

    fun setThemeMode(mode: AppThemeMode) {
        prefs.edit().putString(KEY_THEME_MODE, mode.rawValue).apply()
        val updatedSettings = _uiState.value.settings.copy(useDarkTheme = (mode == AppThemeMode.DARK))
        persistSettingsQuietly(updatedSettings)
        _uiState.update { it.copy(themeMode = mode, settings = updatedSettings) }
    }

    fun setDefaultTouchMode(mode: AndroidTouchMode) {
        prefs.edit().putString(KEY_TOUCH_MODE, mode.rawValue).apply()
        _uiState.update { it.copy(defaultTouchMode = mode) }
    }

    fun setHudVisibleByDefault(visible: Boolean) {
        prefs.edit().putBoolean(KEY_HUD_VISIBLE, visible).apply()
        _uiState.update { it.copy(hudVisibleByDefault = visible) }
    }

    fun setPreferLandscapeSession(preferLandscape: Boolean) {
        prefs.edit().putBoolean(KEY_PREFER_LANDSCAPE, preferLandscape).apply()
        _uiState.update { it.copy(preferLandscapeSession = preferLandscape) }
    }

    fun setTrackpadSensitivity(sensitivity: Float) {
        val clamped = sensitivity.coerceIn(0.5f, 2.5f)
        prefs.edit().putFloat(KEY_TRACKPAD_SENSITIVITY, clamped).apply()
        _uiState.update { it.copy(trackpadSensitivity = clamped) }
    }

    fun setCapsuleDockState(dockState: CapsuleDockState) {
        val normalized = dockState.normalized()
        prefs.edit().putString(KEY_CAPSULE_DOCK_STATE, normalized.serialize()).apply()
        _uiState.update { it.copy(capsuleDockState = normalized) }
    }

    fun showBanner(message: String, tone: RDBadgeTone = RDBadgeTone.ACCENT) {
        _uiState.update { it.copy(bannerMessage = message, bannerTone = tone) }
    }

    fun dismissBanner() {
        _uiState.update { it.copy(bannerMessage = null) }
    }

    fun setDeviceSearchText(text: String) {
        _uiState.update { it.copy(deviceSearchText = text) }
    }

    fun setLocalHostRenameInput(text: String) {
        _uiState.update { it.copy(localHostRenameInput = text) }
    }

    fun setRenameDeviceInput(text: String) {
        _uiState.update { it.copy(renameDeviceInput = text) }
    }

    fun setConnectSecurityPinInput(text: String) {
        _uiState.update { it.copy(connectSecurityPinInput = text) }
    }

    fun dismissSecurityPinPrompt() {
        _uiState.update { it.copy(securityPinPromptDevice = null, connectSecurityPinInput = "") }
    }

    fun dismissRenameDevice() {
        _uiState.update { it.copy(renamingDeviceItem = null) }
    }

    fun requestDeleteDevice(item: UnifiedDeviceItem?) {
        _uiState.update { it.copy(pendingDeleteDevice = item) }
    }

    fun cancelManualPinDisplay() {
        _uiState.update { it.copy(manualPairPin = null, manualPairDeviceName = null) }
    }

    fun dismissDeviceSheet() {
        _uiState.update { it.copy(isPresentingDeviceSheet = false, editingManualDevice = null) }
    }

    fun clearActiveSessionLaunch() {
        _uiState.update { it.copy(activeSessionLaunch = null) }
    }

    // MARK: - Account Input Setters

    fun setRegisterMode(register: Boolean) {
        _uiState.update { it.copy(isRegisterMode = register) }
    }

    fun setSyncServerUrlInput(value: String) {
        _uiState.update { it.copy(syncServerUrlInput = value) }
    }

    fun setSyncUsernameInput(value: String) {
        _uiState.update { it.copy(syncUsernameInput = value) }
    }

    fun setSyncPasswordInput(value: String) {
        _uiState.update { it.copy(syncPasswordInput = value) }
    }

    fun setSyncInviteCodeInput(value: String) {
        _uiState.update { it.copy(syncInviteCodeInput = value) }
    }

    fun dismissTlsMismatchPrompt() {
        _uiState.update { it.copy(pendingTlsMismatchPrompt = null) }
    }

    fun setManualEasyTierPeerUrl(value: String) {
        _uiState.update { it.copy(manualEasyTierPeerUrl = value) }
    }

    fun setManualEasyTierNetworkName(value: String) {
        _uiState.update { it.copy(manualEasyTierNetworkName = value) }
    }

    fun setManualEasyTierSecret(value: String) {
        _uiState.update { it.copy(manualEasyTierSecret = value) }
    }

    fun setManualEasyTierVirtualIpv4(value: String) {
        _uiState.update { it.copy(manualEasyTierVirtualIpv4 = value) }
    }

    fun setManualEasyTierAutoAssign(autoAssign: Boolean) {
        _uiState.update { it.copy(manualEasyTierAutoAssign = autoAssign) }
    }

    fun setEasyTierRouteMode(mode: EasyTierRouteMode) {
        val state = _uiState.value
        val isP2P = state.isDirectP2PMode
        val previousMode = if (isP2P) {
            state.settings.directP2P?.routeMode ?: EasyTierRouteMode.AUTO_DIRECT
        } else {
            state.settings.easyTier?.routeMode ?: EasyTierRouteMode.AUTO_DIRECT
        }
        if (previousMode == mode) {
            if (state.easyTierRouteMode != mode) {
                _uiState.update { it.copy(easyTierRouteMode = mode) }
            }
            return
        }

        val currentEt = state.settings.easyTier ?: EasyTierConfig()
        val updatedEt = currentEt.copy(routeMode = mode)
        val updatedP2P = state.settings.directP2P?.copy(routeMode = mode)
        val updatedSettings = state.settings.copy(
            easyTier = updatedEt,
            directP2P = updatedP2P ?: state.settings.directP2P,
        )
        persistSettingsQuietly(updatedSettings)
        _uiState.update {
            it.copy(
                settings = updatedSettings,
                easyTierRouteMode = mode,
            )
        }

        easyTierRouteRefreshJob?.cancel()
        val shouldRestart = easyTierBridge.isAvailable && (easyTierBridge.isRunning || state.easyTierRunning)
        if (!shouldRestart) return

        easyTierRouteRefreshJob = viewModelScope.launch {
            try {
                val refreshedState = _uiState.value
                val rawTargetIp = activeTunnelTargetIp
                    ?: if (refreshedState.isDirectP2PMode) {
                        refreshedState.directP2PDevices.firstOrNull { it.isOnline && it.virtualIpv4.isNotEmpty() }?.virtualIpv4
                    } else {
                        refreshedState.remoteSyncedDevices.firstOrNull { it.isOnline && it.virtualIpv4.isNotEmpty() }?.virtualIpv4
                    }
                val targetIp = rawTargetIp?.let { EasyTierPeerHelpers.stripCidrSuffix(it).trim() }?.ifEmpty { null }
                withContext(Dispatchers.IO) {
                    val activeNoTun = buildActiveNoTunConfig(
                        state = refreshedState,
                        targetVirtualIp = targetIp,
                        sunshinePort = activeTunnelSunshinePort,
                        agentPort = activeTunnelAgentPort,
                        routeModeOverride = mode,
                    )
                    if (activeNoTun != null) {
                        easyTierBridge.start(activeNoTun)
                    } else if (easyTierBridge.currentConfig != null) {
                        easyTierBridge.reconfigure(
                            targetVirtualIp = targetIp,
                            sunshinePort = activeTunnelSunshinePort,
                            agentPort = activeTunnelAgentPort,
                            hostname = refreshedState.localDisplayName,
                            routeMode = mode,
                        )
                    }
                }
                activeTunnelTargetIp = targetIp
                showBanner("已切换选路策略：${mode.displayName}。", RDBadgeTone.READY)

                // Cancellable multi-stage refresh so remote peer routes reappear promptly after restart.
                val delayMarksMs = longArrayOf(600L, 1800L, 3500L, 6000L)
                var elapsedMs = 0L
                for (markMs in delayMarksMs) {
                    delay(markMs - elapsedMs)
                    elapsedMs = markMs
                    if (!easyTierBridge.isRunning && !_uiState.value.easyTierRunning) break
                    refreshEasyTierStatusNow()
                    val hasRemotePeer = _uiState.value.easyTierPeerRows.any {
                        !it.isSelf && it.peer.virtualIpv4.trim().isNotEmpty()
                    }
                    if (hasRemotePeer) {
                        if (_uiState.value.isDirectP2PMode) {
                            discoverDirectP2PPeersNow(silent = true)
                        }
                        break
                    }
                }
            } catch (e: kotlinx.coroutines.CancellationException) {
                throw e
            } catch (e: Exception) {
                val msg = "切换选路策略失败：${e.message ?: "未知错误"}"
                _uiState.update { it.copy(easyTierDetailMessage = msg) }
                showBanner(msg, RDBadgeTone.DANGER)
            }
        }
    }

    // MARK: - Unified Device List & CRUD

    fun rebuildUnifiedDevices() {
        val state = _uiState.value
        val myKey = state.localDeviceKey
        val aliases = state.settings.deviceAliases
        val peers = state.easyTierPeerRows.map { it.peer }
        val list = mutableListOf<UnifiedDeviceItem>()
        val managedVirtualIps = HashSet<String>()
        val mode = state.effectiveNetworkMode

        if (mode == NetworkMode.DIRECT_P2P) {
            for (p2pDev in state.directP2PDevices) {
                if (p2pDev.deviceKey.equals(myKey, ignoreCase = true)) continue
                if (p2pDev.virtualIpv4.isNotEmpty()) {
                    managedVirtualIps.add(p2pDev.virtualIpv4.lowercase())
                }
                val displayName = aliases?.entries
                    ?.firstOrNull { it.key.equals(p2pDev.deviceKey, ignoreCase = true) }
                    ?.value?.trim()?.takeIf { it.isNotEmpty() }
                    ?: p2pDev.displayName

                val subtitleParts = mutableListOf<String>()
                if (p2pDev.virtualIpv4.isNotEmpty()) subtitleParts.add(p2pDev.virtualIpv4)
                if (p2pDev.isOnline && p2pDev.latencyMs != null) {
                    subtitleParts.add(String.format("%.0f ms", p2pDev.latencyMs))
                }
                if (p2pDev.isOnline && p2pDev.protocol.isNotEmpty()) {
                    subtitleParts.add(p2pDev.protocol.uppercase())
                }
                if (!p2pDev.isOnline && p2pDev.virtualIpv4.isNotEmpty()) {
                    subtitleParts.add("离线缓存")
                } else if (!p2pDev.isOnline) {
                    subtitleParts.add("离线缓存 · 等待重连")
                }
                val subtitle = if (subtitleParts.isEmpty()) p2pDev.hostname else subtitleParts.joinToString(" · ")

                val badge = resolveDirectP2PDeviceBadge(p2pDev)
                list.add(
                    UnifiedDeviceItem(
                        uniqueKey = "p2p:${p2pDev.deviceKey}",
                        isCloudSynced = false,
                        isDirectP2P = true,
                        isPublicRelay = p2pDev.isPublicRelay,
                        syncedDevice = p2pDev.toSyncedDeviceInfo(),
                        directP2PDevice = p2pDev,
                        manualProfile = null,
                        displayName = displayName,
                        primaryHost = p2pDev.virtualIpv4.ifEmpty { p2pDev.hostname },
                        targetSubtitle = subtitle,
                        osBadge = "P2P",
                        isOnline = p2pDev.isOnline,
                        linkBadgeText = badge.text,
                        linkBadgeTone = badge.tone,
                        isBusy = badge.isBusy,
                        busyDetail = badge.busyDetail,
                        streamOptions = StreamOptions.normalize(state.settings.defaultStream),
                        streamAppName = DeviceProfile.DEFAULT_STREAM_APP_NAME,
                        securityPinRequired = p2pDev.securityPinRequired,
                        deviceKey = p2pDev.deviceKey,
                        hardwareMetrics = null,
                    ),
                )
            }
        } else {
            val sortedCloud = state.syncedDevices
                .filter {
                    DeviceIdentityHelper.isControllableDevice(it) &&
                        !it.deviceKey.equals(myKey, ignoreCase = true)
                }
                .sortedWith(
                    compareByDescending<SyncedDeviceInfo> { it.isOnline }
                        .thenBy(String.CASE_INSENSITIVE_ORDER) {
                            DeviceIdentityHelper.resolveSyncedDeviceDisplayName(
                                device = it,
                                aliases = aliases,
                                localDeviceKey = myKey,
                                configuredLocalName = state.settings.localDeviceName,
                            )
                        },
                )

            for (synced in sortedCloud) {
                if (synced.virtualIpv4.isNotEmpty()) {
                    managedVirtualIps.add(synced.virtualIpv4.lowercase())
                }
                val displayName = DeviceIdentityHelper.resolveSyncedDeviceDisplayName(
                    device = synced,
                    aliases = aliases,
                    localDeviceKey = myKey,
                    configuredLocalName = state.settings.localDeviceName,
                )
                val osBadge = parseOsBadge(synced.osVersion)
                val primaryHost = synced.virtualIpv4.ifEmpty { synced.lanIpv4 ?: synced.hostname }
                val subtitleParts = mutableListOf<String>()
                if (synced.virtualIpv4.isNotEmpty()) subtitleParts.add(synced.virtualIpv4)
                val lan = synced.lanIpv4
                if (!lan.isNullOrEmpty() && lan != synced.virtualIpv4) {
                    subtitleParts.add("LAN $lan")
                }
                val gpu = synced.gpuEncoder
                if (!gpu.isNullOrEmpty()) {
                    subtitleParts.add(gpu)
                }
                val subtitle = if (subtitleParts.isEmpty()) synced.hostname else subtitleParts.joinToString(" · ")

                val lockStatus = DeviceLockStatus.parse(synced.remoteControlState)
                val isControlledByMe = synced.controlledByDeviceKey?.equals(myKey, ignoreCase = true) == true
                val badge = resolveCloudDeviceBadge(synced, peers, lockStatus, isControlledByMe)

                list.add(
                    UnifiedDeviceItem(
                        uniqueKey = "cloud:${synced.id}",
                        isCloudSynced = true,
                        isDirectP2P = false,
                        isPublicRelay = false,
                        syncedDevice = synced,
                        directP2PDevice = null,
                        manualProfile = null,
                        displayName = displayName,
                        primaryHost = primaryHost,
                        targetSubtitle = subtitle,
                        osBadge = osBadge,
                        isOnline = synced.isOnline,
                        linkBadgeText = badge.text,
                        linkBadgeTone = badge.tone,
                        isBusy = badge.isBusy,
                        busyDetail = badge.busyDetail,
                        streamOptions = StreamOptions.normalize(state.settings.defaultStream),
                        streamAppName = DeviceProfile.DEFAULT_STREAM_APP_NAME,
                        securityPinRequired = synced.securityPinRequired,
                        deviceKey = synced.deviceKey,
                        hardwareMetrics = LiteConsolePolicy.sanitizeHardwareMetrics(synced.hardwareMetrics),
                    ),
                )
            }
        }

        for (profile in state.settings.devices) {
            if (managedVirtualIps.contains(profile.hostAddress.lowercase()) &&
                profile.streamAppName.equals(DeviceProfile.DEFAULT_STREAM_APP_NAME, ignoreCase = true)
            ) {
                continue
            }
            val peerMatch = peers.firstOrNull {
                !it.isSelf && it.virtualIpv4.equals(profile.hostAddress, ignoreCase = true)
            }
            val (badgeText, badgeTone) = when {
                peerMatch == null -> "手动" to RDBadgeTone.NEUTRAL
                peerMatch.connectionType == EasyTierPeerHelpers.CONNECTION_TYPE_P2P -> "P2P" to RDBadgeTone.READY
                peerMatch.connectionType == EasyTierPeerHelpers.CONNECTION_TYPE_RELAY -> "中继" to RDBadgeTone.WARNING
                else -> "虚拟网" to RDBadgeTone.ACCENT
            }

            list.add(
                UnifiedDeviceItem(
                    uniqueKey = "local:${profile.name}:${profile.hostAddress}",
                    isCloudSynced = false,
                    isDirectP2P = false,
                    isPublicRelay = false,
                    syncedDevice = null,
                    directP2PDevice = null,
                    manualProfile = profile,
                    displayName = profile.name,
                    primaryHost = profile.hostAddress,
                    targetSubtitle = "${profile.hostAddress} · ${profile.streamAppName}",
                    osBadge = null,
                    isOnline = peerMatch != null || profile.hostAddress.isNotEmpty(),
                    linkBadgeText = badgeText,
                    linkBadgeTone = badgeTone,
                    isBusy = false,
                    busyDetail = null,
                    streamOptions = StreamOptions.normalize(profile.stream),
                    streamAppName = profile.streamAppName,
                    securityPinRequired = false,
                    deviceKey = null,
                ),
            )
        }

        val pending = state.pendingAutoConnect
        val pinnedUniqueKey = pending?.matchedDeviceUniqueKey
            ?: pending?.targetHost?.let { target ->
                DirectP2PInviteUri.findBestMatch(
                    targetHost = target,
                    candidates = list,
                    deviceKeySelector = { it.deviceKey },
                    virtualIpv4Selector = { it.directP2PDevice?.virtualIpv4 ?: it.syncedDevice?.virtualIpv4 ?: it.primaryHost },
                    lanIpv4Selector = { it.directP2PDevice?.lanIpv4 ?: it.syncedDevice?.lanIpv4 ?: it.manualProfile?.hostAddress },
                    hostNameSelector = { it.directP2PDevice?.hostname ?: it.syncedDevice?.hostname ?: it.displayName },
                    displayNameSelector = { it.displayName },
                    isOnlineSelector = { it.isOnline },
                )?.uniqueKey
            }
            ?: state.highlightedDeviceUniqueKey

        if (!pinnedUniqueKey.isNullOrEmpty()) {
            val idx = list.indexOfFirst { it.uniqueKey == pinnedUniqueKey }
            if (idx > 0) {
                val pinnedItem = list.removeAt(idx)
                list.add(0, pinnedItem)
            }
        }

        val currentSel = state.selectedDeviceKey
        val existing = currentSel?.let { key -> list.firstOrNull { it.uniqueKey == key } }
        _uiState.update {
            it.copy(
                unifiedDevices = list,
                selectedDeviceKey = existing?.uniqueKey ?: list.firstOrNull()?.uniqueKey,
                activeStreamOptions = existing?.streamOptions ?: it.activeStreamOptions,
            )
        }
    }

    fun presentAddDeviceSheet() {
        _uiState.update { it.copy(editingManualDevice = null, isPresentingDeviceSheet = true) }
    }

    fun presentEditDeviceSheet(item: UnifiedDeviceItem) {
        if (item.supportsAgentFeatures || item.manualProfile == null) {
            showBanner("自动发现设备请使用「重命名」，地址由组网自动维护。", RDBadgeTone.NEUTRAL)
            return
        }
        _uiState.update { it.copy(editingManualDevice = item.manualProfile, isPresentingDeviceSheet = true) }
    }

    fun saveManualDevice(name: String, hostAddress: String, streamAppName: String): String? {
        return try {
            val state = _uiState.value
            val profile = DeviceProfile.create(
                name = name,
                hostAddress = hostAddress,
                stream = state.activeStreamOptions,
                streamAppName = streamAppName.trim().ifEmpty { null },
            )
            val devices = state.settings.devices.toMutableList()
            val original = state.editingManualDevice
            val idx = if (original != null) devices.indexOf(original) else -1
            if (idx >= 0) {
                devices[idx] = profile
            } else {
                devices.removeAll {
                    it.hostAddress.equals(profile.hostAddress, ignoreCase = true) && it.name == profile.name
                }
                devices.add(profile)
            }

            val updatedSettings = state.settings.copy(devices = devices)
            settingsStore.save(updatedSettings)
            _uiState.update {
                it.copy(
                    settings = updatedSettings,
                    isPresentingDeviceSheet = false,
                    editingManualDevice = null,
                    selectedDeviceKey = "local:${profile.name}:${profile.hostAddress}",
                )
            }
            rebuildUnifiedDevices()
            showBanner("已保存设备「${profile.name}」。", RDBadgeTone.READY)
            null
        } catch (e: Exception) {
            e.message ?: "保存设备失败。"
        }
    }

    fun confirmDeleteDevice(item: UnifiedDeviceItem) {
        viewModelScope.launch {
            _uiState.update { it.copy(pendingDeleteDevice = null) }
            val state = _uiState.value
            if (item.isCloudSynced && item.syncedDevice != null) {
                val acct = state.settings.account
                val token = acct?.let { SecretProtector.tryUnprotect(it.protectedSessionToken) }
                if (acct == null || token.isNullOrEmpty()) {
                    showBanner("当前未登录同步账号，无法移除云端设备。", RDBadgeTone.WARNING)
                    return@launch
                }
                syncMutationVersion += 1L
                try {
                    val updatedDevices = withContext(Dispatchers.IO) {
                        syncApi.deleteDevice(
                            serverUrl = acct.serverUrl,
                            sessionToken = token,
                            deviceId = item.syncedDevice.id,
                            expectedThumbprint = acct.serverCertThumbprint,
                            allowTrustOnFirstUse = (acct.serverCertThumbprint == null),
                        )
                    }
                    syncMutationVersion += 1L
                    val aliases = state.settings.deviceAliases?.toMutableMap()?.apply {
                        remove(item.syncedDevice.deviceKey)
                    }
                    val updatedSettings = state.settings.copy(deviceAliases = aliases)
                    persistSettingsQuietly(updatedSettings)
                    _uiState.update { s ->
                        s.copy(
                            settings = updatedSettings,
                            syncedDevices = updatedDevices ?: s.syncedDevices.filterNot {
                                it.id == item.syncedDevice.id ||
                                    it.deviceKey.equals(item.syncedDevice.deviceKey, ignoreCase = true)
                            },
                        )
                    }
                    rebuildUnifiedDevices()
                    showBanner("已移除云端设备「${item.displayName}」。", RDBadgeTone.READY)
                } catch (e: SyncApiException.ApiError) {
                    if (e.statusCode == 404) {
                        syncMutationVersion += 1L
                        val aliases = state.settings.deviceAliases?.toMutableMap()?.apply {
                            remove(item.syncedDevice.deviceKey)
                        }
                        val updatedSettings = state.settings.copy(deviceAliases = aliases)
                        persistSettingsQuietly(updatedSettings)
                        _uiState.update { s ->
                            s.copy(
                                settings = updatedSettings,
                                syncedDevices = s.syncedDevices.filterNot {
                                    it.id == item.syncedDevice.id ||
                                        it.deviceKey.equals(item.syncedDevice.deviceKey, ignoreCase = true)
                                },
                            )
                        }
                        rebuildUnifiedDevices()
                        showBanner("「${item.displayName}」已从云端移除。", RDBadgeTone.READY)
                    } else {
                        showBanner("移除云端设备失败：${e.message ?: "未知错误"}", RDBadgeTone.DANGER)
                    }
                } catch (e: Exception) {
                    showBanner("移除云端设备失败：${e.message ?: "未知错误"}", RDBadgeTone.DANGER)
                }
            } else if (item.isDirectP2P && item.deviceKey != null) {
                val updatedCache = DirectP2PPeerDiscovery.removeCachedDevice(
                    cachedDevices = state.settings.directP2PCachedDevices,
                    deviceKey = item.deviceKey,
                )
                val aliases = state.settings.deviceAliases?.toMutableMap()?.apply {
                    keys.filter { it.equals(item.deviceKey, ignoreCase = true) }.forEach { remove(it) }
                }?.takeIf { it.isNotEmpty() }
                val updatedSettings = state.settings.copy(
                    directP2PCachedDevices = updatedCache.takeIf { it.isNotEmpty() },
                    deviceAliases = aliases,
                )
                persistSettingsQuietly(updatedSettings)
                _uiState.update { s ->
                    s.copy(
                        settings = updatedSettings,
                        directP2PDevices = s.directP2PDevices.filterNot {
                            it.deviceKey.equals(item.deviceKey, ignoreCase = true)
                        },
                    )
                }
                rebuildUnifiedDevices()
                showBanner("已移除 P2P 缓存设备「${item.displayName}」。", RDBadgeTone.READY)
            } else if (item.manualProfile != null) {
                val updatedDevices = state.settings.devices.filterNot { it == item.manualProfile }
                val updatedSettings = state.settings.copy(devices = updatedDevices)
                persistSettingsQuietly(updatedSettings)
                _uiState.update { it.copy(settings = updatedSettings) }
                rebuildUnifiedDevices()
                showBanner("已移除手动主机「${item.displayName}」。", RDBadgeTone.READY)
            }
        }
    }

    fun beginRenameDevice(item: UnifiedDeviceItem) {
        _uiState.update { it.copy(renameDeviceInput = item.displayName, renamingDeviceItem = item) }
    }

    suspend fun confirmRenameDevice(): String? {
        val state = _uiState.value
        val dev = state.renamingDeviceItem ?: return null
        return try {
            val normalized = DeviceIdentityHelper.normalizeDeviceName(state.renameDeviceInput)
            if (dev.isCloudSynced && dev.syncedDevice != null) {
                val synced = dev.syncedDevice
                val acct = state.settings.account
                val token = acct?.let { SecretProtector.tryUnprotect(it.protectedSessionToken) }
                var updatedList = state.syncedDevices
                if (acct != null && !token.isNullOrEmpty()) {
                    val updated = withContext(Dispatchers.IO) {
                        syncApi.renameDevice(
                            serverUrl = acct.serverUrl,
                            sessionToken = token,
                            deviceId = synced.id,
                            newName = normalized,
                            expectedThumbprint = acct.serverCertThumbprint,
                            allowTrustOnFirstUse = (acct.serverCertThumbprint == null),
                        )
                    }
                    updatedList = state.syncedDevices.map { if (it.id == updated.id) updated else it }
                }
                val aliases = (state.settings.deviceAliases ?: emptyMap()).toMutableMap()
                aliases[synced.deviceKey] = normalized
                val updatedSettings = state.settings.copy(deviceAliases = aliases)
                persistSettingsQuietly(updatedSettings)
                _uiState.update {
                    it.copy(
                        settings = updatedSettings,
                        syncedDevices = updatedList,
                        renamingDeviceItem = null,
                    )
                }
                rebuildUnifiedDevices()
                showBanner("设备名称已更新为「$normalized」。", RDBadgeTone.READY)
            } else if (dev.isDirectP2P && dev.deviceKey != null) {
                val aliases = (state.settings.deviceAliases ?: emptyMap()).toMutableMap()
                aliases.keys.filter { it.equals(dev.deviceKey, ignoreCase = true) }.forEach { aliases.remove(it) }
                aliases[dev.deviceKey] = normalized
                val updatedCache = state.settings.directP2PCachedDevices?.map {
                    if (it.deviceKey.equals(dev.deviceKey, ignoreCase = true)) {
                        it.copy(deviceName = normalized)
                    } else {
                        it
                    }
                }
                val updatedSettings = state.settings.copy(
                    deviceAliases = aliases,
                    directP2PCachedDevices = updatedCache,
                )
                persistSettingsQuietly(updatedSettings)
                _uiState.update { s ->
                    s.copy(
                        settings = updatedSettings,
                        directP2PDevices = s.directP2PDevices.map {
                            if (it.deviceKey.equals(dev.deviceKey, ignoreCase = true)) {
                                it.copy(displayName = normalized)
                            } else {
                                it
                            }
                        },
                        renamingDeviceItem = null,
                    )
                }
                rebuildUnifiedDevices()
                showBanner("设备名称已更新为「$normalized」。", RDBadgeTone.READY)
            } else if (dev.manualProfile != null) {
                val devices = state.settings.devices.toMutableList()
                val idx = devices.indexOf(dev.manualProfile)
                if (idx >= 0) {
                    devices[idx] = DeviceProfile.create(
                        name = normalized,
                        hostAddress = dev.manualProfile.hostAddress,
                        stream = dev.manualProfile.stream,
                        streamAppName = dev.manualProfile.streamAppName,
                    )
                    val updatedSettings = state.settings.copy(devices = devices)
                    settingsStore.save(updatedSettings)
                    _uiState.update { it.copy(settings = updatedSettings, renamingDeviceItem = null) }
                    rebuildUnifiedDevices()
                    showBanner("设备名称已更新为「$normalized」。", RDBadgeTone.READY)
                }
            }
            null
        } catch (e: Exception) {
            e.message ?: "重命名设备失败。"
        }
    }

    fun saveLocalDeviceName() {
        try {
            val normalized = DeviceIdentityHelper.normalizeDeviceName(_uiState.value.localHostRenameInput)
            val updatedSettings = _uiState.value.settings.copy(localDeviceName = normalized)
            persistSettingsQuietly(updatedSettings)
            _uiState.update {
                it.copy(
                    settings = updatedSettings,
                    localHostRenameInput = normalized,
                )
            }
            showBanner("本机显示名称已更新为「$normalized」。", RDBadgeTone.READY)
            if (_uiState.value.isLoggedIn) {
                viewModelScope.launch { performCloudCheckin(silent = true) }
            }
        } catch (e: Exception) {
            showBanner(e.message ?: "设备名称无效。", RDBadgeTone.WARNING)
        }
    }

    // MARK: - Stream Options

    fun applyStreamPreset(preset: StreamQualityPreset) {
        if (preset == StreamQualityPreset.Custom) {
            updateDefaultStreamOptions(_uiState.value.activeStreamOptions.copy(preset = StreamQualityPreset.Custom))
        } else {
            updateDefaultStreamOptions(StreamOptions.fromPreset(preset))
        }
    }

    fun applyPreset1080p60() {
        val current = _uiState.value.activeStreamOptions
        updateDefaultStreamOptions(
            StreamOptions(
                preset = StreamQualityPreset.Custom,
                width = 1920,
                height = 1080,
                fps = 60,
                bitrateMbps = 22,
                codec = current.codec,
                hardwareDecoding = true,
                fullColorRange = current.fullColorRange,
                enable10Bit = current.enable10Bit,
                enableYuv444 = current.enableYuv444,
                sharpeningPercent = current.sharpeningPercent,
            ),
        )
    }

    fun updateDefaultStreamOptions(newOptions: StreamOptions) {
        val normalized = StreamOptions.normalize(newOptions)
        val updatedSettings = _uiState.value.settings.copy(defaultStream = normalized)
        persistSettingsQuietly(updatedSettings)
        _uiState.update {
            it.copy(
                activeStreamOptions = normalized,
                settings = updatedSettings,
            )
        }
        rebuildUnifiedDevices()
    }

    fun updateSessionPreferences(autoMatch: Boolean, autoClipboard: Boolean) {
        val updatedSettings = _uiState.value.settings.copy(
            autoMatchResolution = autoMatch,
            autoSyncClipboard = autoClipboard,
        )
        persistSettingsQuietly(updatedSettings)
        _uiState.update { it.copy(settings = updatedSettings) }
    }

    fun updateReplayPreferences(
        enabled: Boolean,
        durationSeconds: Int = _uiState.value.settings.replayDurationSeconds,
        maxMemoryMb: Int = _uiState.value.settings.replayMaxMemoryMb,
    ) {
        val normalizedDuration = ReplaySettingsPolicy.normalizeDurationSeconds(durationSeconds)
        val normalizedMem = ReplaySettingsPolicy.normalizeMaxMemoryMb(maxMemoryMb)
        val updatedSettings = _uiState.value.settings.copy(
            replayBufferEnabled = enabled,
            replayDurationSeconds = normalizedDuration,
            replayMaxMemoryMb = normalizedMem,
        )
        persistSettingsQuietly(updatedSettings)
        _uiState.update { it.copy(settings = updatedSettings) }
    }

    // MARK: - Smart Route Resolution & Connect / Pair

    private data class ResolvedRoute(
        val targetHost: String,
        val linkHint: String,
        val usingEasyTierTunnel: Boolean,
        val isPublicRelay: Boolean = false,
        val targetVirtualIp: String?,
        val sunshinePort: Int,
        val agentPort: Int,
        val peerInfo: AgentPeerInfoDto?,
    )

    private fun hasEasyTierNetworkCredentials(state: MobileAppUiState): Boolean {
        if (state.isDirectP2PMode) {
            val p2p = state.settings.directP2P
            if (p2p != null && p2p.hasCredentials && !p2p.tryUnprotectNetworkSecret().isNullOrEmpty()) {
                return true
            }
        }
        val mesh = state.settings.account?.meshConfig
        if (mesh != null && mesh.networkName.trim().isNotEmpty() && mesh.networkSecret.trim().isNotEmpty()) {
            return true
        }
        val et = state.settings.easyTier
        return et != null && et.networkName.trim().isNotEmpty() && et.networkSecret.trim().isNotEmpty()
    }

    private fun resolveDirectP2PAgentAuthKey(state: MobileAppUiState): String {
        val p2p = state.settings.directP2P ?: return ""
        val secret = p2p.tryUnprotectNetworkSecret() ?: return ""
        return try {
            DirectP2PKeyDeriver.deriveAgentAuthKey(p2p.networkName, secret)
        } catch (_: Exception) {
            ""
        }
    }

    private fun resolveAgentAuthKeyForDevice(state: MobileAppUiState, dev: UnifiedDeviceItem?): String {
        if (dev?.isDirectP2P == true) {
            return resolveDirectP2PAgentAuthKey(state)
        }
        if (dev?.isCloudSynced == true) {
            return state.settings.account?.meshConfig?.agentAuthKey?.trim().orEmpty()
        }
        return if (state.isDirectP2PMode) {
            resolveDirectP2PAgentAuthKey(state)
        } else {
            state.settings.account?.meshConfig?.agentAuthKey?.trim().orEmpty()
        }
    }

    private fun isLikelyLocalTunnelUnreachableError(error: String?): Boolean {
        if (error.isNullOrEmpty()) return true
        return error.contains("无法连接目标节点控制服务")
    }

    private suspend fun probeTunnelAgentWithRecovery(
        targetVirtualIp: String,
        sunshinePort: Int,
        agentPort: Int,
        agentAuthKey: String,
        linkHint: String,
    ): Pair<ResolvedRoute?, String?> {
        val (tunnelReady, failureReason) = configureAndAwaitNoTunTunnel(
            targetVirtualIp = targetVirtualIp,
            sunshinePort = sunshinePort,
            agentPort = agentPort,
            forceRestart = false,
        )
        if (!tunnelReady) {
            return null to failureReason
        }

        var lastProbeError: String? = null
        // Retry briefly to absorb EasyTier Tokio port_forward bind latency right after start/reconfigure.
        for (attempt in 0 until 3) {
            val res = withContext(Dispatchers.IO) {
                peerClient.getInfo(
                    targetHost = "127.0.0.1",
                    agentPort = agentPort,
                    agentAuthKey = agentAuthKey,
                    timeoutOverrideSeconds = 3.5,
                )
            }
            if (res.ok && res.info != null) {
                lastAgentProbeError = null
                return ResolvedRoute(
                    targetHost = "127.0.0.1",
                    linkHint = linkHint,
                    usingEasyTierTunnel = true,
                    targetVirtualIp = targetVirtualIp,
                    sunshinePort = sunshinePort,
                    agentPort = agentPort,
                    peerInfo = res.info,
                ) to null
            }
            lastProbeError = res.error
            if (!isLikelyLocalTunnelUnreachableError(res.error)) {
                break
            }
            if (attempt < 2) {
                delay(300L)
            }
        }

        // If 127.0.0.1:<agentPort> is still unreachable (e.g. stale/dead listener after backgrounding),
        // perform one clean cold restart of EasyTier and re-probe.
        if (isLikelyLocalTunnelUnreachableError(lastProbeError)) {
            _uiState.update { it.copy(connectingStatusMessage = "隧道端口未就绪，正在重建 EasyTier 转发 ($targetVirtualIp)…") }
            val (restartReady, restartReason) = configureAndAwaitNoTunTunnel(
                targetVirtualIp = targetVirtualIp,
                sunshinePort = sunshinePort,
                agentPort = agentPort,
                forceRestart = true,
            )
            if (restartReady) {
                delay(250L)
                for (attempt in 0 until 2) {
                    val res = withContext(Dispatchers.IO) {
                        peerClient.getInfo(
                            targetHost = "127.0.0.1",
                            agentPort = agentPort,
                            agentAuthKey = agentAuthKey,
                            timeoutOverrideSeconds = 4.5,
                        )
                    }
                    if (res.ok && res.info != null) {
                        lastAgentProbeError = null
                        return ResolvedRoute(
                            targetHost = "127.0.0.1",
                            linkHint = linkHint,
                            usingEasyTierTunnel = true,
                            targetVirtualIp = targetVirtualIp,
                            sunshinePort = sunshinePort,
                            agentPort = agentPort,
                            peerInfo = res.info,
                        ) to null
                    }
                    lastProbeError = res.error
                    if (!isLikelyLocalTunnelUnreachableError(res.error)) {
                        break
                    }
                    if (attempt < 1) {
                        delay(350L)
                    }
                }
            } else if (!restartReason.isNullOrEmpty()) {
                lastProbeError = restartReason
            }
        }

        lastAgentProbeError = lastProbeError
        return ResolvedRoute(
            targetHost = "127.0.0.1",
            linkHint = linkHint,
            usingEasyTierTunnel = true,
            targetVirtualIp = targetVirtualIp,
            sunshinePort = sunshinePort,
            agentPort = agentPort,
            peerInfo = null,
        ) to lastProbeError
    }

    private suspend fun resolveRouteForDevice(dev: UnifiedDeviceItem): ResolvedRoute? {
        val state = _uiState.value
        val p2pDev = dev.directP2PDevice
        if (dev.isDirectP2P && p2pDev != null) {
            val agentPort = if (p2pDev.agentPort > 0) p2pDev.agentPort else AgentIpcConstants.DEFAULT_AGENT_PORT
            val sunshinePort = if (p2pDev.sunshinePort > 0) p2pDev.sunshinePort else 47989
            val authKey = resolveDirectP2PAgentAuthKey(state)
            if (authKey.isEmpty()) {
                lastRouteFailureReason = "P2P 组网密钥不可用，请重新导入或创建组网口令。"
                return null
            }

            val routeMode = state.settings.directP2P?.routeMode ?: state.easyTierRouteMode
            val lanIp = p2pDev.lanIpv4?.trim().orEmpty()
            if (routeMode != EasyTierRouteMode.FORCE_RELAY &&
                lanIp.isNotEmpty() &&
                !lanIp.startsWith("127.")
            ) {
                _uiState.update { it.copy(connectingStatusMessage = "正在探测局域网直连 $lanIp…") }
                val lanRes = withContext(Dispatchers.IO) {
                    peerClient.getInfo(
                        targetHost = lanIp,
                        agentPort = agentPort,
                        agentAuthKey = authKey,
                        timeoutOverrideSeconds = 2.0,
                    )
                }
                val info = lanRes.info
                if (lanRes.ok && info != null &&
                    (info.deviceKey.isEmpty() || p2pDev.deviceKey.isEmpty() || info.deviceKey.equals(p2pDev.deviceKey, ignoreCase = true))
                ) {
                    lastAgentProbeError = null
                    return ResolvedRoute(
                        targetHost = lanIp,
                        linkHint = "局域网直连",
                        usingEasyTierTunnel = false,
                        isPublicRelay = false,
                        targetVirtualIp = null,
                        sunshinePort = if (info.sunshinePort in 1..65535) info.sunshinePort else sunshinePort,
                        agentPort = agentPort,
                        peerInfo = info,
                    )
                }
            }

            val virtualIp = EasyTierPeerHelpers.stripCidrSuffix(p2pDev.virtualIpv4).trim()
            if (virtualIp.isEmpty()) {
                lastRouteFailureReason = "「${dev.displayName}」当前离线且缺少历史虚拟 IP，请等待对方重新上线。"
                return null
            }
            val linkHint = when {
                p2pDev.isPublicRelay -> "公共中继 · 带宽受限"
                p2pDev.connectionType == EasyTierPeerHelpers.CONNECTION_TYPE_P2P -> "EasyTier P2P"
                DirectP2PPeerDiscovery.isRelayConnection(p2pDev.connectionType) -> "EasyTier 中继"
                else -> "EasyTier P2P 隧道"
            }
            _uiState.update { it.copy(connectingStatusMessage = "正在建立 P2P 连接 ($virtualIp)…") }
            val (tunnelRoute, failureReason) = probeTunnelAgentWithRecovery(
                targetVirtualIp = virtualIp,
                sunshinePort = sunshinePort,
                agentPort = agentPort,
                agentAuthKey = authKey,
                linkHint = linkHint,
            )
            if (tunnelRoute != null) {
                return tunnelRoute.copy(isPublicRelay = p2pDev.isPublicRelay)
            }
            lastRouteFailureReason = failureReason ?: "无法连接 P2P 设备「${dev.displayName}」($virtualIp)。"
            return null
        }

        val synced = dev.syncedDevice
        val acct = state.settings.account
        val mesh = acct?.meshConfig
        if (dev.isCloudSynced && synced != null && mesh != null) {
            val agentPort = if (synced.agentPort > 0) synced.agentPort else AgentIpcConstants.DEFAULT_AGENT_PORT
            val sunshinePort = if (synced.sunshinePort > 0) synced.sunshinePort else 47989
            val routeMode = state.settings.easyTier?.routeMode ?: state.easyTierRouteMode
            val lanIp = synced.lanIpv4?.trim().orEmpty()
            val virtualIp = EasyTierPeerHelpers.stripCidrSuffix(synced.virtualIpv4).trim()

            suspend fun probeLanDirect(): ResolvedRoute? {
                if (lanIp.isEmpty() || lanIp.startsWith("127.")) return null
                _uiState.update { it.copy(connectingStatusMessage = "正在探测局域网直连 $lanIp…") }
                val res = withContext(Dispatchers.IO) {
                    peerClient.getInfo(
                        targetHost = lanIp,
                        agentPort = agentPort,
                        agentAuthKey = mesh.agentAuthKey,
                        timeoutOverrideSeconds = 2.0,
                    )
                }
                val info = res.info
                if (res.ok && info != null &&
                    (info.deviceKey.isEmpty() || synced.deviceKey.isEmpty() || info.deviceKey.equals(synced.deviceKey, ignoreCase = true))
                ) {
                    lastAgentProbeError = null
                    return ResolvedRoute(
                        targetHost = lanIp,
                        linkHint = "局域网直连",
                        usingEasyTierTunnel = false,
                        targetVirtualIp = null,
                        sunshinePort = sunshinePort,
                        agentPort = agentPort,
                        peerInfo = info,
                    )
                }
                return null
            }

            suspend fun establishTunnel(linkHintOverride: String? = null): Pair<ResolvedRoute?, String?> {
                if (virtualIp.isEmpty()) return null to null
                _uiState.update { it.copy(connectingStatusMessage = "正在建立 EasyTier no-tun 隧道 ($virtualIp)…") }
                val defaultHint = if (dev.linkBadgeText.contains("中继")) "EasyTier 中继" else "EasyTier 隧道"
                return probeTunnelAgentWithRecovery(
                    targetVirtualIp = virtualIp,
                    sunshinePort = sunshinePort,
                    agentPort = agentPort,
                    agentAuthKey = mesh.agentAuthKey,
                    linkHint = linkHintOverride ?: defaultHint,
                )
            }

            when {
                routeMode == EasyTierRouteMode.FORCE_RELAY && virtualIp.isNotEmpty() -> {
                    val (tunnelRoute, failureReason) = establishTunnel(linkHintOverride = "EasyTier 强制中转")
                    if (tunnelRoute != null) return tunnelRoute
                    lastRouteFailureReason = failureReason
                        ?: "无法通过强制中转连接目标节点「${synced.name}」：EasyTier 中转链路暂不可达，请等待节点同步完成或切换选路模式后重试。"
                    return null
                }
                routeMode == EasyTierRouteMode.LATENCY_FIRST && virtualIp.isNotEmpty() -> {
                    val (tunnelRoute, failureReason) = establishTunnel()
                    if (tunnelRoute != null && tunnelRoute.peerInfo != null) return tunnelRoute
                    probeLanDirect()?.let { return it }
                    if (tunnelRoute != null) return tunnelRoute
                    lastRouteFailureReason = failureReason
                    return null
                }
                else -> {
                    probeLanDirect()?.let { return it }
                    if (virtualIp.isNotEmpty()) {
                        val (tunnelRoute, failureReason) = establishTunnel()
                        if (tunnelRoute != null) return tunnelRoute
                        lastRouteFailureReason = failureReason
                        return null
                    }
                }
            }

            return ResolvedRoute(
                targetHost = dev.primaryHost,
                linkHint = dev.linkBadgeText,
                usingEasyTierTunnel = false,
                targetVirtualIp = null,
                sunshinePort = sunshinePort,
                agentPort = agentPort,
                peerInfo = null,
            )
        }

        val host = dev.primaryHost.trim()
        val isMeshPeerIp = state.easyTierPeerRows.any {
            !it.isSelf && EasyTierPeerHelpers.stripCidrSuffix(it.peer.virtualIpv4).equals(host, ignoreCase = true)
        }
        val isMeshIpTarget = isMeshPeerIp || ((state.easyTierRunning || hasEasyTierNetworkCredentials(state)) && isPrivateMeshIp(host))
        if (isMeshIpTarget) {
            _uiState.update { it.copy(connectingStatusMessage = "正在通过 EasyTier no-tun 转发至 $host…") }
            val authKey = resolveAgentAuthKeyForDevice(state, dev)
            if (authKey.isNotEmpty()) {
                val (tunnelRoute, failureReason) = probeTunnelAgentWithRecovery(
                    targetVirtualIp = host,
                    sunshinePort = 47989,
                    agentPort = AgentIpcConstants.DEFAULT_AGENT_PORT,
                    agentAuthKey = authKey,
                    linkHint = "EasyTier 隧道",
                )
                if (tunnelRoute != null) return tunnelRoute
                lastRouteFailureReason = failureReason
                return null
            }
            val (tunnelReady, failureReason) = configureAndAwaitNoTunTunnel(host, 47989, AgentIpcConstants.DEFAULT_AGENT_PORT)
            if (tunnelReady) {
                return ResolvedRoute(
                    targetHost = "127.0.0.1",
                    linkHint = "EasyTier 隧道",
                    usingEasyTierTunnel = true,
                    targetVirtualIp = host,
                    sunshinePort = 47989,
                    agentPort = AgentIpcConstants.DEFAULT_AGENT_PORT,
                    peerInfo = null,
                )
            }
            lastRouteFailureReason = failureReason
            return null
        }

        return ResolvedRoute(
            targetHost = host,
            linkHint = "局域网直连",
            usingEasyTierTunnel = false,
            targetVirtualIp = null,
            sunshinePort = 47989,
            agentPort = AgentIpcConstants.DEFAULT_AGENT_PORT,
            peerInfo = null,
        )
    }

    fun connectDevice(dev: UnifiedDeviceItem, securityPin: String? = null) {
        if (_uiState.value.isConnectingOrPairing) return
        if (_uiState.value.pendingAutoConnect != null) {
            cancelPendingAutoConnect(silent = true)
        }
        viewModelScope.launch {
            val state = _uiState.value
            if (dev.isCloudSynced && dev.syncedDevice != null) {
                val lockStatus = DeviceLockStatus.parse(dev.syncedDevice.remoteControlState)
                val isMine = dev.syncedDevice.controlledByDeviceKey?.equals(state.localDeviceKey, ignoreCase = true) == true
                val (allowed, reason) = DeviceLockStatus.canInitiateConnection(lockStatus, isMine)
                if (!allowed) {
                    showBanner(reason ?: "目标设备当前不可连接。", RDBadgeTone.WARNING)
                    return@launch
                }
            }

            _uiState.update {
                it.copy(
                    selectedDeviceKey = dev.uniqueKey,
                    isConnectingOrPairing = true,
                    connectingStatusMessage = "正在解析连接路径…",
                )
            }

            try {
                lastRouteFailureReason = null
                val route = resolveRouteForDevice(dev)
                if (route == null) {
                    showBanner(lastRouteFailureReason ?: "无法解析「${dev.displayName}」的有效网络路径。", RDBadgeTone.DANGER)
                    return@launch
                }

                route.peerInfo?.let { peerInfo ->
                    if (peerInfo.isBeingControlled) {
                        val by = peerInfo.controlledByName ?: "其他设备"
                        showBanner("「${dev.displayName}」正被「$by」远控中，暂不可连接。", RDBadgeTone.WARNING)
                        return@launch
                    }
                    if (peerInfo.isControllingOther) {
                        showBanner("「${dev.displayName}」当前正在远控其他设备，期间不可被远控。", RDBadgeTone.WARNING)
                        return@launch
                    }
                }

                var peerContext: AgentPeerSessionContext? = null
                var lockContext: RemoteSessionLockContext? = null

                val latestState = _uiState.value
                val synced = dev.syncedDevice
                val acct = latestState.settings.account
                val mesh = acct?.meshConfig
                val resolvedAuthKey = resolveAgentAuthKeyForDevice(latestState, dev)

                if (dev.isCloudSynced && synced != null && acct != null && mesh != null) {
                    if (mesh.agentAuthKey.isNotEmpty()) {
                        peerContext = AgentPeerSessionContext(route.agentPort, mesh.agentAuthKey)
                    }
                    val sessionToken = SecretProtector.tryUnprotect(acct.protectedSessionToken)
                    lockContext = RemoteSessionLockContext(
                        localDeviceKey = latestState.localDeviceKey,
                        localDeviceName = latestState.localDisplayName,
                        targetDeviceKey = synced.deviceKey,
                        syncServerUrl = acct.serverUrl,
                        syncSessionToken = sessionToken,
                        syncServerCertThumbprint = acct.serverCertThumbprint,
                        onSyncedDevicesUpdated = { devices ->
                            viewModelScope.launch {
                                _uiState.update { it.copy(syncedDevices = devices) }
                                rebuildUnifiedDevices()
                            }
                        },
                    )
                } else if (dev.isDirectP2P && resolvedAuthKey.isNotEmpty()) {
                    peerContext = AgentPeerSessionContext(route.agentPort, resolvedAuthKey)
                    lockContext = RemoteSessionLockContext(
                        localDeviceKey = latestState.localDeviceKey,
                        localDeviceName = latestState.localDisplayName,
                        targetDeviceKey = dev.deviceKey,
                        syncServerUrl = null,
                        syncSessionToken = null,
                        syncServerCertThumbprint = null,
                        onSyncedDevicesUpdated = null,
                    )
                }

                if (dev.supportsAgentFeatures && peerContext != null) {
                    run {
                        _uiState.update { it.copy(connectingStatusMessage = "正在核验设备配对状态…") }
                        val gsClient = makeGameStreamClient()
                        var infoError: Exception? = null
                        val info = withContext(Dispatchers.IO) {
                            try {
                                gsClient.getServerInfo(route.targetHost)
                            } catch (e: Exception) {
                                infoError = e
                                null
                            }
                        }
                        if (info == null) {
                            val routeLabel = if (route.usingEasyTierTunnel) {
                                "${route.targetHost} → ${route.targetVirtualIp ?: dev.primaryHost}"
                            } else {
                                route.targetHost
                            }
                            val agentHint = if (route.peerInfo != null) {
                                "（守护端口 ${route.agentPort} 可达，Sunshine 未响应）"
                            } else {
                                "（守护端口与 Sunshine 均未响应）"
                            }
                            showBanner(
                                "无法连接「${dev.displayName}」的 Sunshine 服务（$routeLabel:47984/47989）$agentHint：${infoError?.message ?: "连接超时"}",
                                RDBadgeTone.DANGER,
                            )
                            return@launch
                        }
                        if (info.pairStatus == 0) {
                            _uiState.update { it.copy(connectingStatusMessage = "正在进行零 PIN 安全配对…") }
                            val pairResult = withContext(Dispatchers.IO) {
                                autoPairOrchestrator.nativeAutoPair(
                                    gsClient = gsClient,
                                    targetHost = route.targetHost,
                                    agentPort = peerContext.agentPort,
                                    agentAuthKey = peerContext.agentAuthKey,
                                    clientName = latestState.localDisplayName,
                                    securityPin = securityPin,
                                )
                            }
                            when (pairResult.status) {
                                AutoPairStatus.NeedSecurityPin,
                                AutoPairStatus.InvalidSecurityPin,
                                -> {
                                    _uiState.update {
                                        it.copy(
                                            securityPinPromptDevice = dev,
                                            securityPinPromptHint = pairResult.message,
                                        )
                                    }
                                    showBanner(pairResult.message, RDBadgeTone.WARNING)
                                    return@launch
                                }
                                AutoPairStatus.Failed -> {
                                    showBanner("自动配对失败：${pairResult.message}", RDBadgeTone.DANGER)
                                    return@launch
                                }
                                AutoPairStatus.Succeeded -> {
                                    _uiState.update {
                                        it.copy(securityPinPromptDevice = null, connectSecurityPinInput = "")
                                    }
                                }
                            }
                        }
                    }
                }

                var profile = dev.toDeviceProfile(overrideHost = route.targetHost)
                if (dev.supportsAgentFeatures) {
                    profile = try {
                        DeviceProfile.create(
                            name = dev.displayName,
                            hostAddress = route.targetHost,
                            stream = _uiState.value.activeStreamOptions,
                            streamAppName = dev.streamAppName,
                        )
                    } catch (_: Exception) {
                        profile
                    }
                }

                _uiState.update {
                    it.copy(
                        securityPinPromptDevice = null,
                        connectSecurityPinInput = "",
                        activeSessionLaunch = ActiveMobileSessionLaunch(
                            device = profile,
                            targetHost = route.targetHost,
                            linkHint = route.linkHint,
                            usingEasyTierTunnel = route.usingEasyTierTunnel,
                            isPublicRelay = route.isPublicRelay || dev.isPublicRelay,
                            targetVirtualIp = route.targetVirtualIp,
                            targetSunshinePort = route.sunshinePort,
                            targetAgentPort = route.agentPort,
                            peerContext = peerContext,
                            lockContext = lockContext,
                        ),
                    )
                }
            } finally {
                _uiState.update {
                    it.copy(isConnectingOrPairing = false, connectingStatusMessage = null)
                }
            }
        }
    }

    fun pairDevice(dev: UnifiedDeviceItem) {
        if (_uiState.value.isConnectingOrPairing) return
        viewModelScope.launch {
            _uiState.update {
                it.copy(
                    selectedDeviceKey = dev.uniqueKey,
                    isConnectingOrPairing = true,
                    connectingStatusMessage = "正在准备配对…",
                )
            }
            try {
                val gsClient = makeGameStreamClient()
                val route = resolveRouteForDevice(dev)
                val host = route?.targetHost ?: dev.primaryHost
                val state = _uiState.value
                val synced = dev.syncedDevice
                val autoPairAuthKey = resolveAgentAuthKeyForDevice(state, dev)
                if (dev.supportsAgentFeatures && autoPairAuthKey.isNotEmpty()) {
                    val port = route?.agentPort
                        ?: synced?.agentPort?.takeIf { it > 0 }
                        ?: dev.directP2PDevice?.agentPort?.takeIf { it > 0 }
                        ?: AgentIpcConstants.DEFAULT_AGENT_PORT
                    val result = withContext(Dispatchers.IO) {
                        autoPairOrchestrator.nativeAutoPair(
                            gsClient = gsClient,
                            targetHost = host,
                            agentPort = port,
                            agentAuthKey = autoPairAuthKey,
                            clientName = state.localDisplayName,
                            securityPin = state.connectSecurityPinInput.ifEmpty { null },
                        )
                    }
                    when (result.status) {
                        AutoPairStatus.Succeeded -> {
                            showBanner("「${dev.displayName}」零 PIN 安全配对成功！", RDBadgeTone.READY)
                            return@launch
                        }
                        AutoPairStatus.NeedSecurityPin,
                        AutoPairStatus.InvalidSecurityPin,
                        -> {
                            _uiState.update {
                                it.copy(
                                    securityPinPromptDevice = dev,
                                    securityPinPromptHint = result.message,
                                )
                            }
                            showBanner(result.message, RDBadgeTone.WARNING)
                            return@launch
                        }
                        AutoPairStatus.Failed -> Unit
                    }
                }

                val pin = String.format("%04d", kotlin.random.Random.nextInt(10_000))
                _uiState.update {
                    it.copy(
                        manualPairPin = pin,
                        manualPairDeviceName = dev.displayName,
                        isConnectingOrPairing = false,
                        connectingStatusMessage = null,
                    )
                }
                val outcome = withContext(Dispatchers.IO) {
                    gsClient.pairWithPin(host = host, pin = pin)
                }
                _uiState.update { it.copy(manualPairPin = null, manualPairDeviceName = null) }
                showBanner(outcome.message, if (outcome.success) RDBadgeTone.READY else RDBadgeTone.WARNING)
            } catch (e: Exception) {
                _uiState.update { it.copy(manualPairPin = null, manualPairDeviceName = null) }
                showBanner("配对失败：${e.message ?: "未知错误"}", RDBadgeTone.DANGER)
            } finally {
                _uiState.update { it.copy(isConnectingOrPairing = false, connectingStatusMessage = null) }
            }
        }
    }

    // MARK: - Account Sync & TOFU TLS

    fun submitSyncAuth(trustObservedThumbprint: String? = null) {
        if (_uiState.value.isAuthBusy) return
        viewModelScope.launch {
            val state = _uiState.value
            val serverUrl = state.syncServerUrlInput.trim()
            val username = state.syncUsernameInput.trim()
            val password = state.syncPasswordInput
            val inviteCode = state.syncInviteCodeInput.trim()

            if (serverUrl.isEmpty() || username.isEmpty() || password.isEmpty()) {
                _uiState.update {
                    it.copy(syncAccountFeedback = "请填写同步服务器地址、用户名和密码。", syncAccountFeedbackIsError = true)
                }
                return@launch
            }
            if (state.isRegisterMode && inviteCode.isEmpty()) {
                _uiState.update {
                    it.copy(syncAccountFeedback = "注册账号时请填写管理员提供的邀请码。", syncAccountFeedbackIsError = true)
                }
                return@launch
            }

            _uiState.update {
                it.copy(isAuthBusy = true, syncAccountFeedback = null, syncAccountFeedbackIsError = false)
            }

            try {
                val normalizedUrl = SyncApiClient.normalizeServerUrl(serverUrl)
                val existingThumbprint: String? = when {
                    trustObservedThumbprint != null -> trustObservedThumbprint
                    state.settings.account?.serverUrl?.equals(normalizedUrl, ignoreCase = true) == true ->
                        state.settings.account.serverCertThumbprint
                    else -> null
                }

                val authResult = withContext(Dispatchers.IO) {
                    if (state.isRegisterMode) {
                        syncApi.register(
                            serverUrl = normalizedUrl,
                            username = username,
                            password = password,
                            inviteCode = inviteCode,
                            expectedThumbprint = existingThumbprint,
                            allowTrustOnFirstUse = (existingThumbprint == null),
                        )
                    } else {
                        syncApi.login(
                            serverUrl = normalizedUrl,
                            username = username,
                            password = password,
                            expectedThumbprint = existingThumbprint,
                            allowTrustOnFirstUse = (existingThumbprint == null),
                        )
                    }
                }

                val protectedToken = SecretProtector.protectCurrentUser(authResult.token)
                val thumbprint = authResult.observedCertThumbprint ?: existingThumbprint
                val assignedIp = state.settings.account?.assignedVirtualIpv4
                val updatedAccount = AccountSettings(
                    serverUrl = normalizedUrl,
                    serverCertThumbprint = thumbprint,
                    userId = authResult.user.id,
                    username = authResult.user.username,
                    protectedSessionToken = protectedToken,
                    meshConfig = authResult.meshConfig,
                    assignedVirtualIpv4 = assignedIp,
                    autoSyncEnabled = true,
                )
                val updatedEasyTier = EasyTierConfig(
                    enabled = true,
                    networkName = authResult.meshConfig.networkName,
                    networkSecret = authResult.meshConfig.networkSecret,
                    virtualIpv4 = assignedIp,
                    autoAssignIpv4 = (assignedIp == null),
                    peerUrl = authResult.meshConfig.peerUrl,
                    fallbackPeerUrl = authResult.meshConfig.fallbackWsUrl,
                    enableRelayFallback = true,
                    autoStartWithApp = true,
                    routeMode = state.settings.easyTier?.routeMode ?: state.easyTierRouteMode,
                )
                val updatedSettings = state.settings.copy(
                    account = updatedAccount,
                    easyTier = updatedEasyTier,
                    networkMode = NetworkMode.CLOUD_SYNC,
                )
                settingsStore.save(updatedSettings)

                _uiState.update {
                    it.copy(
                        settings = updatedSettings,
                        syncPasswordInput = "",
                        syncInviteCodeInput = "",
                        showResetTlsTrustButton = !thumbprint.isNullOrEmpty(),
                        manualEasyTierPeerUrl = updatedEasyTier.peerUrl,
                        manualEasyTierNetworkName = updatedEasyTier.networkName,
                        manualEasyTierSecret = updatedEasyTier.networkSecret,
                        manualEasyTierVirtualIpv4 = updatedEasyTier.virtualIpv4.orEmpty(),
                        manualEasyTierAutoAssign = updatedEasyTier.autoAssignIpv4,
                        easyTierRouteMode = updatedEasyTier.routeMode,
                    )
                }

                performCloudCheckin(silent = false)
                startEasyTier(silent = true)

                _uiState.update {
                    it.copy(
                        syncAccountFeedback = "已登录账号「${authResult.user.username}」，自动同步与 EasyTier no-tun 组网已就绪。",
                        syncAccountFeedbackIsError = false,
                    )
                }
                showBanner("账号「${authResult.user.username}」登录并同步成功。", RDBadgeTone.READY)
            } catch (err: SyncApiException.CertificateMismatch) {
                _uiState.update {
                    it.copy(
                        showResetTlsTrustButton = true,
                        pendingTlsMismatchPrompt = TlsFingerprintMismatchPrompt(
                            expectedThumbprint = err.expectedThumbprint,
                            actualThumbprint = err.actualThumbprint,
                        ),
                        syncAccountFeedback = err.message,
                        syncAccountFeedbackIsError = true,
                    )
                }
            } catch (err: Exception) {
                _uiState.update {
                    it.copy(
                        syncAccountFeedback = err.message ?: "认证失败。",
                        syncAccountFeedbackIsError = true,
                    )
                }
            } finally {
                _uiState.update { it.copy(isAuthBusy = false) }
            }
        }
    }

    fun trustPendingTlsFingerprintAndRetry() {
        val prompt = _uiState.value.pendingTlsMismatchPrompt ?: return
        val acct = _uiState.value.settings.account
        val updatedSettings = if (acct != null) {
            _uiState.value.settings.copy(account = acct.copy(serverCertThumbprint = prompt.actualThumbprint))
        } else {
            _uiState.value.settings
        }
        persistSettingsQuietly(updatedSettings)
        _uiState.update { it.copy(pendingTlsMismatchPrompt = null, settings = updatedSettings) }
        submitSyncAuth(trustObservedThumbprint = prompt.actualThumbprint)
    }

    fun resetTlsTrust() {
        val acct = _uiState.value.settings.account
        val updatedSettings = if (acct != null) {
            _uiState.value.settings.copy(account = acct.copy(serverCertThumbprint = null))
        } else {
            _uiState.value.settings
        }
        persistSettingsQuietly(updatedSettings)
        _uiState.update {
            it.copy(
                settings = updatedSettings,
                showResetTlsTrustButton = false,
                pendingTlsMismatchPrompt = null,
                syncAccountFeedback = "已清空本地服务器 TLS 指纹信任，下次登录将重新 TOFU 验证。",
                syncAccountFeedbackIsError = false,
            )
        }
    }

    fun syncNow() {
        viewModelScope.launch {
            performCloudCheckin(silent = false)
            refreshEasyTierStatus()
        }
    }

    suspend fun performCloudCheckin(silent: Boolean) {
        val state = _uiState.value
        val acct = state.settings.account ?: return
        val token = SecretProtector.tryUnprotect(acct.protectedSessionToken)
        if (token.isNullOrEmpty() || state.isSyncingDevices) return

        _uiState.update { it.copy(isSyncingDevices = true) }
        val startMutationVersion = syncMutationVersion
        try {
            val abi = Build.SUPPORTED_ABIS.firstOrNull() ?: "arm64-v8a"
            val osStr = "Android ${Build.VERSION.RELEASE} ($abi)"
            val req = SyncCheckinRequest(
                deviceKey = state.localDeviceKey,
                name = state.localDisplayName,
                hostname = state.localNetworkInfo.hostName,
                lanIpv4 = state.localNetworkInfo.ipv4Addresses.firstOrNull(),
                lanIpv6 = state.localNetworkInfo.ipv6Addresses.firstOrNull(),
                sunshineReady = false,
                sunshinePort = 47989,
                agentPort = AgentIpcConstants.DEFAULT_AGENT_PORT,
                securityPinRequired = false,
                gpuEncoder = null,
                osVersion = osStr,
                controllable = false,
                deviceRole = "controller",
            )

            var assignedVirtualIp: String? = null
            var observedThumbprint: String? = null
            val fetchedDevices: List<SyncedDeviceInfo> = try {
                val result = withContext(Dispatchers.IO) {
                    syncApi.checkinController(
                        serverUrl = acct.serverUrl,
                        sessionToken = token,
                        requestBody = req,
                        expectedThumbprint = acct.serverCertThumbprint,
                        allowTrustOnFirstUse = (acct.serverCertThumbprint == null),
                    )
                }
                assignedVirtualIp = result.device.virtualIpv4.takeIf { it.isNotEmpty() }
                observedThumbprint = result.observedCertThumbprint
                result.devices
            } catch (err: SyncApiException.ApiError) {
                if (err.statusCode != 404) throw err
                // Legacy sync servers do not implement /api/v1/controllers/checkin.
                // Read devices only so Android never registers as a controllable host device.
                withContext(Dispatchers.IO) {
                    syncApi.getDevices(
                        serverUrl = acct.serverUrl,
                        sessionToken = token,
                        expectedThumbprint = acct.serverCertThumbprint,
                        allowTrustOnFirstUse = (acct.serverCertThumbprint == null),
                    )
                }.devices
            }

            var nextSettings = _uiState.value.settings
            var nextAccount = nextSettings.account ?: acct
            if (assignedVirtualIp != null) {
                nextAccount = nextAccount.copy(assignedVirtualIpv4 = assignedVirtualIp)
                val nextEt = nextSettings.easyTier?.copy(
                    virtualIpv4 = "$assignedVirtualIp/24",
                    autoAssignIpv4 = false,
                )
                nextSettings = nextSettings.copy(account = nextAccount, easyTier = nextEt)
            } else {
                nextAccount = nextAccount.copy(assignedVirtualIpv4 = null)
                val nextEt = nextSettings.easyTier?.copy(
                    virtualIpv4 = null,
                    autoAssignIpv4 = true,
                )
                nextSettings = nextSettings.copy(account = nextAccount, easyTier = nextEt)
            }
            if (observedThumbprint != null && nextAccount.serverCertThumbprint == null) {
                nextAccount = nextAccount.copy(serverCertThumbprint = observedThumbprint)
                nextSettings = nextSettings.copy(account = nextAccount)
            }
            persistSettingsQuietly(nextSettings)

            val et = nextSettings.easyTier
            _uiState.update {
                it.copy(
                    settings = nextSettings,
                    syncedDevices = if (syncMutationVersion == startMutationVersion) fetchedDevices else it.syncedDevices,
                    manualEasyTierPeerUrl = et?.peerUrl ?: it.manualEasyTierPeerUrl,
                    manualEasyTierNetworkName = et?.networkName ?: it.manualEasyTierNetworkName,
                    manualEasyTierSecret = et?.networkSecret ?: it.manualEasyTierSecret,
                    manualEasyTierVirtualIpv4 = et?.virtualIpv4.orEmpty(),
                    manualEasyTierAutoAssign = et?.autoAssignIpv4 ?: it.manualEasyTierAutoAssign,
                    easyTierRouteMode = et?.routeMode ?: it.easyTierRouteMode,
                )
            }

            rebuildUnifiedDevices()
            refreshEasyTierStatus()

            if (!silent) {
                val updated = _uiState.value
                val remoteCount = updated.remoteSyncedDevices.size
                val onlineCount = updated.onlineRemoteDeviceCount
                val feedback = if (assignedVirtualIp != null) {
                    "同步成功：控制端虚拟 IP $assignedVirtualIp，共 $remoteCount 台可控设备（$onlineCount 台在线）。"
                } else {
                    "同步成功：共 $remoteCount 台可控设备（$onlineCount 台在线）。"
                }
                _uiState.update {
                    it.copy(
                        syncAccountFeedback = feedback,
                        syncAccountFeedbackIsError = false,
                    )
                }
                showBanner("已同步：$onlineCount 台在线 / 共 $remoteCount 台可控设备。", RDBadgeTone.READY)
            }
        } catch (err: SyncApiException.CertificateMismatch) {
            _uiState.update {
                it.copy(
                    showResetTlsTrustButton = true,
                    pendingTlsMismatchPrompt = TlsFingerprintMismatchPrompt(
                        expectedThumbprint = err.expectedThumbprint,
                        actualThumbprint = err.actualThumbprint,
                    ),
                )
            }
            if (!silent) {
                _uiState.update {
                    it.copy(syncAccountFeedback = "同步失败：${err.message}", syncAccountFeedbackIsError = true)
                }
            }
        } catch (err: SyncApiException.ApiError) {
            if (err.statusCode == 401) {
                val updatedAccount = acct.copy(protectedSessionToken = "")
                val updatedSettings = _uiState.value.settings.copy(account = updatedAccount)
                persistSettingsQuietly(updatedSettings)
                _uiState.update {
                    it.copy(
                        settings = updatedSettings,
                        syncedDevices = emptyList(),
                        syncAccountFeedback = "账号会话已过期，请重新输入密码登录。",
                        syncAccountFeedbackIsError = true,
                    )
                }
                rebuildUnifiedDevices()
                showBanner("账号会话已过期，请前往「网络与账号」重新登录。", RDBadgeTone.WARNING)
                return
            }
            if (!silent) {
                _uiState.update {
                    it.copy(syncAccountFeedback = "同步失败：${err.message}", syncAccountFeedbackIsError = true)
                }
            }
        } catch (err: Exception) {
            if (!silent) {
                _uiState.update {
                    it.copy(syncAccountFeedback = "同步失败：${err.message ?: "网络异常"}", syncAccountFeedbackIsError = true)
                }
            }
        } finally {
            _uiState.update { it.copy(isSyncingDevices = false) }
        }
    }

    fun logoutAccount() {
        viewModelScope.launch {
            val acct = _uiState.value.settings.account
            val token = acct?.let { SecretProtector.tryUnprotect(it.protectedSessionToken) }
            if (acct != null && !token.isNullOrEmpty()) {
                withContext(Dispatchers.IO) {
                    try {
                        syncApi.logout(acct.serverUrl, token, acct.serverCertThumbprint)
                    } catch (_: Exception) {
                    }
                }
            }
            val preservedUrl = acct?.serverUrl.orEmpty()
            val updatedSettings = _uiState.value.settings.copy(account = null)
            persistSettingsQuietly(updatedSettings)
            _uiState.update {
                it.copy(
                    settings = updatedSettings,
                    syncedDevices = emptyList(),
                    syncServerUrlInput = preservedUrl,
                    syncAccountFeedback = "已退出同步账号。",
                    syncAccountFeedbackIsError = false,
                )
            }
            stopEasyTier(silent = true)
            rebuildUnifiedDevices()
            showBanner("已退出同步账号。", RDBadgeTone.NEUTRAL)
        }
    }

    // MARK: - EasyTier No-Tun Control

    private suspend fun ensureEasyTierStartedIfConfigured() {
        val state = _uiState.value
        if (!easyTierBridge.isAvailable || state.easyTierRunning) return
        if (state.isConnectingOrPairing || state.liteConsole.isConnecting) return
        if (state.isDirectP2PMode) {
            val p2p = state.settings.directP2P ?: return
            if (!p2p.enabled || !p2p.hasCredentials || !p2p.autoStartWithApp) return
            startEasyTierInternal(silent = true)
            return
        }
        val et = state.settings.easyTier ?: return
        if (!et.enabled || et.networkName.isEmpty() || et.networkSecret.isEmpty()) return
        startEasyTierInternal(silent = true)
    }

    fun startEasyTier(silent: Boolean = false) {
        viewModelScope.launch {
            startEasyTierInternal(silent = silent)
        }
    }

    private suspend fun startEasyTierInternal(silent: Boolean) {
        if (!easyTierBridge.isAvailable) {
            _uiState.update { it.copy(easyTierDetailMessage = "未链接 libeasytier_ffi.so（等待原生库构建）") }
            if (!silent) {
                showBanner("当前构建未包含 EasyTier FFI 原生库，请使用局域网直连或重新打包。", RDBadgeTone.WARNING)
            }
            return
        }

        val started = easyTierMutex.withLock {
            val state = _uiState.value
            if (silent && (state.isConnectingOrPairing || state.liteConsole.isConnecting)) {
                return@withLock false
            }

            try {
                val rawTargetIp = activeTunnelTargetIp
                    ?: if (state.isDirectP2PMode) {
                        state.directP2PDevices.firstOrNull { it.isOnline && it.virtualIpv4.isNotEmpty() }?.virtualIpv4
                    } else {
                        state.remoteSyncedDevices.firstOrNull { it.isOnline && it.virtualIpv4.isNotEmpty() }?.virtualIpv4
                    }
                val targetIp = rawTargetIp?.let { EasyTierPeerHelpers.stripCidrSuffix(it).trim() }?.ifEmpty { null }
                val noTunCfg = buildActiveNoTunConfig(
                    state = state,
                    targetVirtualIp = targetIp,
                    sunshinePort = activeTunnelSunshinePort,
                    agentPort = activeTunnelAgentPort,
                )
                if (noTunCfg == null) {
                    if (!silent) {
                        val hint = if (state.isDirectP2PMode) {
                            "请先创建或导入 P2P 组网口令。"
                        } else {
                            "请先登录账号或展开填写手动组网参数。"
                        }
                        showBanner(hint, RDBadgeTone.WARNING)
                    }
                    return@withLock false
                }
                withContext(Dispatchers.IO) {
                    if (!easyTierBridge.isRunning || easyTierBridge.currentConfig != noTunCfg) {
                        easyTierBridge.start(noTunCfg)
                    }
                }
                activeTunnelTargetIp = targetIp
                _uiState.update {
                    it.copy(
                        easyTierRunning = true,
                        easyTierDetailMessage = "EasyTier no-tun 隧道运行中（无需 VPN 权限）",
                    )
                }
                true
            } catch (e: Exception) {
                val msg = "EasyTier 启动失败：${e.message ?: "未知错误"}"
                _uiState.update { it.copy(easyTierRunning = false, easyTierDetailMessage = msg) }
                if (!silent) showBanner(msg, RDBadgeTone.DANGER)
                false
            }
        }

        if (started) {
            delay(350L)
            refreshEasyTierStatusNow()
            if (_uiState.value.isDirectP2PMode) {
                discoverDirectP2PPeersNow(silent = true)
            }
            if (!silent) {
                showBanner("EasyTier no-tun 虚拟组网已启动。", RDBadgeTone.READY)
            }
        }
    }

    fun stopEasyTier(silent: Boolean = false) {
        viewModelScope.launch {
            easyTierMutex.withLock {
                withContext(Dispatchers.IO) {
                    try {
                        easyTierBridge.stop()
                    } catch (_: Exception) {
                    }
                }
                activeTunnelTargetIp = null
                _uiState.update {
                    it.copy(
                        easyTierRunning = false,
                        easyTierPeerRows = emptyList(),
                        easyTierDetailMessage = "EasyTier no-tun 隧道已停止",
                    )
                }
            }
            if (!silent) {
                showBanner("已停止 EasyTier 虚拟组网。", RDBadgeTone.NEUTRAL)
            }
        }
    }

    fun saveManualEasyTierConfig() {
        val state = _uiState.value
        val draft = EasyTierConfig(
            enabled = true,
            networkName = state.manualEasyTierNetworkName.trim(),
            networkSecret = state.manualEasyTierSecret.trim(),
            virtualIpv4 = if (state.manualEasyTierAutoAssign) null else state.manualEasyTierVirtualIpv4.trim(),
            autoAssignIpv4 = state.manualEasyTierAutoAssign,
            peerUrl = state.manualEasyTierPeerUrl.trim(),
            fallbackPeerUrl = state.settings.easyTier?.fallbackPeerUrl,
            enableRelayFallback = true,
            autoStartWithApp = true,
            routeMode = state.easyTierRouteMode,
        )
        try {
            val validated = EasyTierConfig.validate(draft)
            val updatedSettings = state.settings.copy(easyTier = validated)
            settingsStore.save(updatedSettings)
            _uiState.update {
                it.copy(
                    settings = updatedSettings,
                    easyTierFeedback = "组网参数已保存。",
                )
            }
            showBanner("EasyTier no-tun 组网参数已保存。", RDBadgeTone.READY)
        } catch (e: Exception) {
            _uiState.update { it.copy(easyTierFeedback = e.message ?: "组网参数无效。") }
        }
    }

    fun refreshEasyTierStatus() {
        viewModelScope.launch {
            refreshEasyTierStatusNow()
        }
    }

    private suspend fun refreshEasyTierStatusNow() {
        val avail = easyTierBridge.isAvailable
        if (!avail) {
            _uiState.update {
                it.copy(easyTierAvailable = false, easyTierDetailMessage = "未链接 EasyTier FFI 原生库")
            }
            return
        }
        val infos = withContext(Dispatchers.IO) {
            try {
                easyTierBridge.collectNetworkInfos()
            } catch (_: Exception) {
                emptyList()
            }
        }
        val primary = infos.firstOrNull()
        val running = easyTierBridge.isRunning || (primary?.running == true)
        val localIp = infos.mapNotNull { it.localVirtualIpv4 }.firstOrNull { it.isNotEmpty() }
        val allPeers = infos.flatMap { it.peers }
        val detail = when {
            running -> "no-tun 运行中 · 已发现 ${allPeers.size} 个节点"
            !primary?.errorMessage.isNullOrEmpty() -> "EasyTier 异常：${primary?.errorMessage}"
            else -> "EasyTier no-tun 未启动"
        }
        val rows = buildEasyTierPeerRows(allPeers)
        _uiState.update {
            it.copy(
                easyTierAvailable = true,
                easyTierRunning = running,
                easyTierVirtualIpv4 = localIp ?: it.easyTierVirtualIpv4,
                easyTierDetailMessage = detail,
                easyTierPeerRows = rows,
            )
        }
        rebuildUnifiedDevices()
    }

    private suspend fun configureAndAwaitNoTunTunnel(
        targetVirtualIp: String,
        sunshinePort: Int,
        agentPort: Int,
        forceRestart: Boolean = false,
    ): Pair<Boolean, String?> {
        val cleanTargetIp = EasyTierPeerHelpers.stripCidrSuffix(targetVirtualIp).trim()
        if (cleanTargetIp.isEmpty()) {
            return false to "目标设备缺少有效的 EasyTier 虚拟 IP。"
        }
        if (!easyTierBridge.isAvailable) {
            return false to "当前构建未包含 EasyTier FFI 原生库，无法建立 no-tun 隧道。"
        }

        var didReconfigure = false
        val configError: String? = easyTierMutex.withLock {
            val state = _uiState.value
            val desiredNoTun = buildActiveNoTunConfig(
                state = state,
                targetVirtualIp = cleanTargetIp,
                sunshinePort = sunshinePort,
                agentPort = agentPort,
            )
            if (desiredNoTun == null) {
                return@withLock if (state.isDirectP2PMode) {
                    "尚未配置 P2P 直连组网，请先创建或导入组网口令。"
                } else {
                    "尚未配置虚拟组网参数，请先登录账号或手动填写组网信息。"
                }
            }

            val routeMode = if (state.isDirectP2PMode) {
                state.settings.directP2P?.routeMode ?: state.easyTierRouteMode
            } else {
                state.settings.easyTier?.routeMode ?: state.easyTierRouteMode
            }
            val activeCfg = easyTierBridge.currentConfig
            val networkIdentityMismatch = activeCfg != null && (
                activeCfg.networkName != desiredNoTun.networkName ||
                    activeCfg.networkSecret != desiredNoTun.networkSecret
                )
            val routeModeMismatch = activeCfg != null && (
                activeCfg.latencyFirst != routeMode.usesLatencyFirst ||
                    activeCfg.disableP2p != routeMode.disablesP2p
                )
            val bridgeHasForward = easyTierBridge.hasActiveTcpPortForward(
                localPort = agentPort,
                targetVirtualIp = cleanTargetIp,
            )
            val needsReconfigure = forceRestart ||
                !state.easyTierRunning ||
                !bridgeHasForward ||
                networkIdentityMismatch ||
                routeModeMismatch ||
                !activeTunnelTargetIp.equals(cleanTargetIp, ignoreCase = true) ||
                activeTunnelSunshinePort != sunshinePort ||
                activeTunnelAgentPort != agentPort

            if (needsReconfigure) {
                try {
                    withContext(Dispatchers.IO) {
                        easyTierBridge.start(desiredNoTun)
                    }
                    activeTunnelTargetIp = cleanTargetIp
                    activeTunnelSunshinePort = sunshinePort
                    activeTunnelAgentPort = agentPort
                    didReconfigure = true
                    _uiState.update { it.copy(easyTierRunning = true) }
                } catch (e: Exception) {
                    return@withLock "EasyTier no-tun 端口转发配置失败：${e.message ?: "未知错误"}"
                }
            }
            null
        }
        if (configError != null) {
            return false to configError
        }

        var lastLocalIp: String? = null
        var lastPeerCount = 0
        repeat(48) { attempt ->
            val infos = withContext(Dispatchers.IO) {
                try {
                    easyTierBridge.collectNetworkInfos()
                } catch (_: Exception) {
                    emptyList()
                }
            }
            val localIpv4 = infos.mapNotNull { it.localVirtualIpv4 }
                .map { EasyTierPeerHelpers.stripCidrSuffix(it).trim() }
                .firstOrNull { it.isNotEmpty() }
            if (localIpv4 != null) {
                lastLocalIp = localIpv4
                _uiState.update { it.copy(easyTierVirtualIpv4 = localIpv4) }
            }
            val peers = infos.flatMap { it.peers }
            lastPeerCount = peers.size
            val hasPeer = peers.any {
                !it.isSelf && EasyTierPeerHelpers.stripCidrSuffix(it.virtualIpv4).equals(cleanTargetIp, ignoreCase = true)
            }
            if (localIpv4 != null && hasPeer) {
                if (didReconfigure) {
                    delay(150L)
                }
                return true to null
            }
            if (attempt >= 2) {
                val msg = if (localIpv4 == null) {
                    "正在等待 EasyTier 分配本机虚拟 IP…"
                } else {
                    "虚拟 IP $localIpv4 已就绪，正在等待发现节点 $cleanTargetIp…"
                }
                _uiState.update { it.copy(connectingStatusMessage = msg) }
            }
            delay(250L)
        }
        val reason = if (lastLocalIp != null) {
            "EasyTier 隧道尚未发现目标节点 $cleanTargetIp 的路由（本机虚拟 IP：$lastLocalIp，已发现 $lastPeerCount 个节点），请确认目标主机在线并重试。"
        } else {
            "EasyTier 尚未分配本机虚拟 IP（DHCP 初始化中，已发现 $lastPeerCount 个节点），请等待数秒后重试连接。"
        }
        return false to reason
    }

    private fun buildActiveNoTunConfig(
        state: MobileAppUiState,
        targetVirtualIp: String?,
        extraPortForwards: List<EasyTierPortForwardRule> = emptyList(),
        sunshinePort: Int = EasyTierNoTunConfigBuilder.DEFAULT_SUNSHINE_PORT,
        agentPort: Int = EasyTierNoTunConfigBuilder.DEFAULT_AGENT_PORT,
        routeModeOverride: EasyTierRouteMode? = null,
    ): EasyTierNoTunConfig? {
        if (state.isDirectP2PMode) {
            val p2p = state.settings.directP2P ?: return null
            val secret = p2p.tryUnprotectNetworkSecret() ?: return null
            val effectiveP2P = if (routeModeOverride != null) p2p.copy(routeMode = routeModeOverride) else p2p
            val cachedRemoteUrls = state.settings.publicRelayCache?.peers
                ?.filter { it.enabledByDefault }
                ?.map { it.url }
            return EasyTierNoTunConfigBuilder.build(
                directP2P = effectiveP2P,
                plaintextNetworkSecret = secret,
                cachedRemotePublicPeerUrls = cachedRemoteUrls,
                targetVirtualIp = targetVirtualIp,
                extraPortForwards = extraPortForwards,
                sunshinePort = sunshinePort,
                agentPort = agentPort,
                hostname = state.localDisplayName,
            )
        }

        val mesh = state.settings.account?.meshConfig?.takeIf {
            it.networkName.trim().isNotEmpty() && it.networkSecret.trim().isNotEmpty()
        }
        if (mesh != null && state.effectiveNetworkMode == NetworkMode.CLOUD_SYNC) {
            val mode = routeModeOverride ?: state.settings.easyTier?.routeMode ?: state.easyTierRouteMode
            return EasyTierNoTunConfigBuilder.build(
                meshConfig = mesh,
                assignedVirtualIp = state.settings.account.assignedVirtualIpv4,
                targetVirtualIp = targetVirtualIp,
                sunshinePort = sunshinePort,
                agentPort = agentPort,
                hostname = state.localDisplayName,
                routeMode = mode,
            )
        }

        val et = state.settings.easyTier?.takeIf {
            it.networkName.trim().isNotEmpty() && it.networkSecret.trim().isNotEmpty()
        } ?: return null
        val effectiveEt = if (routeModeOverride != null) et.copy(routeMode = routeModeOverride) else et
        return buildNoTunConfig(
            config = effectiveEt,
            targetVirtualIp = targetVirtualIp,
            sunshinePort = sunshinePort,
            agentPort = agentPort,
        )
    }

    private fun buildNoTunConfig(
        config: EasyTierConfig,
        targetVirtualIp: String?,
        sunshinePort: Int,
        agentPort: Int,
    ): EasyTierNoTunConfig {
        val state = _uiState.value
        val assignedOrStatic = if (config.autoAssignIpv4) {
            state.settings.account?.assignedVirtualIpv4
        } else {
            config.virtualIpv4 ?: state.settings.account?.assignedVirtualIpv4
        }
        return EasyTierNoTunConfigBuilder.build(
            networkName = config.networkName,
            networkSecret = config.networkSecret,
            peerUrls = config.getEffectivePeerUrls(),
            assignedVirtualIp = assignedOrStatic,
            targetVirtualIp = targetVirtualIp,
            sunshinePort = sunshinePort,
            agentPort = agentPort,
            hostname = state.localDisplayName,
            latencyFirst = config.routeMode.usesLatencyFirst,
            disableP2p = config.routeMode.disablesP2p,
        )
    }

    fun addPeerAsDevice(row: EasyTierPeerRow) {
        val host = row.peer.virtualIpv4.trim()
        if (host.isEmpty()) return
        val name = if (row.peer.hostname.isEmpty()) "节点 $host" else row.peer.hostname.take(40)
        try {
            val state = _uiState.value
            val profile = DeviceProfile.create(
                name = name,
                hostAddress = host,
                stream = state.activeStreamOptions,
            )
            val updatedDevices = state.settings.devices + profile
            val updatedSettings = state.settings.copy(devices = updatedDevices)
            settingsStore.save(updatedSettings)
            _uiState.update { it.copy(settings = updatedSettings) }
            rebuildUnifiedDevices()
            val refreshedRows = buildEasyTierPeerRows(_uiState.value.easyTierPeerRows.map { it.peer })
            _uiState.update { it.copy(easyTierPeerRows = refreshedRows) }
            showBanner("已将节点「$name」($host) 添加至我的设备。", RDBadgeTone.READY)
        } catch (e: Exception) {
            showBanner("添加节点失败：${e.message ?: "未知错误"}", RDBadgeTone.DANGER)
        }
    }

    private fun buildEasyTierPeerRows(peers: List<EasyTierPeerInfo>): List<EasyTierPeerRow> {
        val state = _uiState.value
        val localV4 = state.effectiveLocalVirtualIpv4
        val assignedV4 = state.settings.account?.assignedVirtualIpv4
        val localHost = state.localNetworkInfo.hostName

        return peers.mapIndexed { idx, peer ->
            val isSelf = DeviceIdentityHelper.isLocalPeer(
                peer = peer,
                localVirtualIpv4 = localV4,
                assignedVirtualIpv4 = assignedV4,
                localHostName = localHost,
            )
            val cls = DeviceIdentityHelper.classifyPeer(
                peer = peer,
                isSelf = isSelf,
                syncedDevices = state.syncedDevices,
                localDevices = state.settings.devices,
            )
            val (badgeText, tone) = when {
                isSelf -> EasyTierPeerHelpers.CONNECTION_TYPE_SELF to RDBadgeTone.ACCENT
                peer.connectionType == EasyTierPeerHelpers.CONNECTION_TYPE_P2P ->
                    EasyTierPeerHelpers.CONNECTION_TYPE_P2P to RDBadgeTone.READY
                peer.connectionType == EasyTierPeerHelpers.CONNECTION_TYPE_RELAY ->
                    EasyTierPeerHelpers.CONNECTION_TYPE_RELAY to RDBadgeTone.WARNING
                else -> (peer.connectionType.ifEmpty { EasyTierPeerHelpers.CONNECTION_TYPE_UNKNOWN }) to RDBadgeTone.NEUTRAL
            }
            val latText = peer.latencyMs?.let { String.format("%.1f ms", it) } ?: "--"
            val protoText = peer.protocolName.ifEmpty { if (isSelf) "local" else "--" }
            val displayHost = peer.hostname.ifEmpty { if (isSelf) state.localDisplayName else "未命名节点" }
            val displayIp = peer.virtualIpv4.ifEmpty { "等待分配 IP" }

            EasyTierPeerRow(
                id = "$idx-${peer.hostname}-${peer.virtualIpv4}",
                peer = peer,
                isSelf = isSelf,
                classification = cls,
                displayHostname = displayHost,
                displayVirtualIpv4 = displayIp,
                connectionBadgeText = badgeText,
                connectionBadgeTone = tone,
                latencyText = latText,
                protocolText = protoText,
            )
        }
    }

    // MARK: - Phase 2 (v2.4) Lite Console & Quick Send

    private fun consoleTokenCacheKey(device: UnifiedDeviceItem): String =
        device.deviceKey?.takeIf { it.isNotBlank() } ?: device.uniqueKey

    private fun getCachedConsoleToken(device: UnifiedDeviceItem): String? {
        val key = consoleTokenCacheKey(device)
        val cached = consoleTokens[key] ?: return null
        val now = System.currentTimeMillis() / 1000L
        if (cached.expiresAtUtc > 0L && cached.expiresAtUtc <= now + 30L) {
            consoleTokens.remove(key)
            return null
        }
        return cached.token
    }

    private fun clearCachedConsoleToken(device: UnifiedDeviceItem) {
        consoleTokens.remove(consoleTokenCacheKey(device))
    }

    fun openLiteConsole(device: UnifiedDeviceItem) {
        val authKey = resolveAgentAuthKeyForDevice(_uiState.value, device)
        if (!device.supportsAgentFeatures || authKey.isEmpty()) {
            showBanner("轻控制台需要已登录账号同步或已加入 P2P 直连组网。", RDBadgeTone.WARNING)
            return
        }

        closeLiteConsoleResourcesOnly()
        _uiState.update {
            it.copy(
                liteConsole = LiteConsoleUiState(
                    activeDevice = device,
                    isConnecting = true,
                    liveMetrics = device.hardwareMetrics,
                ),
            )
        }

        liteConsoleOpenJob = viewModelScope.launch {
            try {
                lastRouteFailureReason = null
                lastAgentProbeError = null
                val route = resolveRouteForDevice(device)
                if (route == null) {
                    _uiState.update { s ->
                        s.copy(
                            connectingStatusMessage = null,
                            liteConsole = s.liteConsole.copy(
                                isConnecting = false,
                                connectionError = lastRouteFailureReason ?: "无法连接「${device.displayName}」的控制通道。",
                            ),
                        )
                    }
                    return@launch
                }

                var peerInfo = route.peerInfo
                if (peerInfo == null) {
                    val infoRes = withContext(Dispatchers.IO) {
                        peerClient.getInfo(
                            targetHost = route.targetHost,
                            agentPort = route.agentPort,
                            agentAuthKey = authKey,
                            timeoutOverrideSeconds = 5.0,
                        )
                    }
                    if (infoRes.ok && infoRes.info != null) {
                        peerInfo = infoRes.info
                    } else {
                        val routeDesc = if (route.usingEasyTierTunnel) {
                            "${route.linkHint} (${route.targetHost}:${route.agentPort} → ${route.targetVirtualIp ?: device.primaryHost}:${route.agentPort})"
                        } else {
                            "${route.targetHost}:${route.agentPort}"
                        }
                        val detail = infoRes.error ?: lastAgentProbeError ?: "无法连接「${device.displayName}」的守护端口。"
                        _uiState.update { s ->
                            s.copy(
                                connectingStatusMessage = null,
                                liteConsole = s.liteConsole.copy(
                                    isConnecting = false,
                                    connectionError = "$detail [$routeDesc]",
                                ),
                            )
                        }
                        return@launch
                    }
                }

                if (peerInfo.supportsLiteConsole == false) {
                    _uiState.update { s ->
                        s.copy(
                            connectingStatusMessage = null,
                            liteConsole = s.liteConsole.copy(
                                isConnecting = false,
                                connectionError = "目标设备版本较旧，尚未支持 v2.4 轻控制台。",
                            ),
                        )
                    }
                    return@launch
                }

                val pinRequired = (peerInfo.consolePinRequired == true) ||
                    peerInfo.securityPinRequired ||
                    device.securityPinRequired
                val hasValidToken = getCachedConsoleToken(device) != null
                val needUnlockNow = pinRequired && !hasValidToken

                _uiState.update { s ->
                    s.copy(
                        connectingStatusMessage = null,
                        liteConsole = s.liteConsole.copy(
                            resolvedHost = route.targetHost,
                            resolvedAgentPort = route.agentPort,
                            resolvedAuthKey = authKey,
                            linkHint = route.linkHint,
                            isConnecting = false,
                            connectionError = null,
                            peerInfo = peerInfo,
                            requiresPinUnlock = needUnlockNow,
                            pinPromptMessage = if (needUnlockNow) "目标设备已启用独立安全密码，请输入安全密码解锁轻控制台：" else null,
                            filesFeatureDisabled = peerInfo.liteConsoleFilesEnabled == false,
                            processesFeatureDisabled = peerInfo.liteConsoleProcessesEnabled == false,
                            terminalFeatureDisabled = peerInfo.liteConsoleTerminalEnabled == false,
                            thumbnailBlockedReason = if (peerInfo.liveThumbnailEnabled == false) "disabled" else null,
                            thumbnailBlockedMessage = if (peerInfo.liveThumbnailEnabled == false) {
                                LiteConsolePolicy.describeThumbnailBlockedReason("disabled", null)
                            } else {
                                null
                            },
                        ),
                    )
                }

                if (liteConsoleForegroundActive) {
                    startLiteConsolePolling()
                }
                if (!needUnlockNow) {
                    refreshLiteConsoleActiveTab()
                }
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                _uiState.update { s ->
                    s.copy(
                        connectingStatusMessage = null,
                        liteConsole = s.liteConsole.copy(
                            isConnecting = false,
                            connectionError = "连接轻控制台失败：${e.message ?: "网络异常"}",
                        ),
                    )
                }
            }
        }
    }

    fun closeLiteConsole() {
        closeLiteConsoleResourcesOnly()
        _uiState.update { it.copy(connectingStatusMessage = null, liteConsole = LiteConsoleUiState()) }
    }

    private fun closeLiteConsoleResourcesOnly() {
        liteConsoleOpenJob?.cancel()
        liteConsoleOpenJob = null
        liteConsolePollingJob?.cancel()
        liteConsolePollingJob = null
        liteConsoleTransferJob?.cancel()
        liteConsoleTransferJob = null
        activeTerminalHandle?.closeGracefully()
        activeTerminalHandle = null
    }

    fun setLiteConsoleForegroundActive(active: Boolean) {
        liteConsoleForegroundActive = active
        if (!active) {
            liteConsolePollingJob?.cancel()
            liteConsolePollingJob = null
        } else if (_uiState.value.liteConsole.activeDevice != null && _uiState.value.liteConsole.resolvedHost != null) {
            startLiteConsolePolling()
        }
    }

    private fun startLiteConsolePolling() {
        liteConsolePollingJob?.cancel()
        liteConsolePollingJob = viewModelScope.launch {
            while (isActive) {
                val lc = _uiState.value.liteConsole
                val host = lc.resolvedHost ?: break
                val authKey = lc.resolvedAuthKey ?: break
                val port = lc.resolvedAgentPort

                val metricsRes = withContext(Dispatchers.IO) {
                    peerClient.getMetrics(host, port, authKey)
                }
                if (metricsRes.ok && metricsRes.metrics != null) {
                    _uiState.update { s ->
                        if (s.liteConsole.activeDevice == null) s
                        else s.copy(liteConsole = s.liteConsole.copy(liveMetrics = metricsRes.metrics))
                    }
                }

                if (!_uiState.value.liteConsole.thumbnailUnsupported) {
                    when (val thumb = withContext(Dispatchers.IO) { peerClient.getThumbnail(host, port, authKey) }) {
                        is ThumbnailResult.Success -> {
                            _uiState.update { s ->
                                if (s.liteConsole.activeDevice == null) s
                                else s.copy(
                                    liteConsole = s.liteConsole.copy(
                                        thumbnailBytes = thumb.jpegBytes,
                                        thumbnailWidth = thumb.width,
                                        thumbnailHeight = thumb.height,
                                        thumbnailBlockedReason = null,
                                        thumbnailBlockedMessage = null,
                                        thumbnailLoading = false,
                                    ),
                                )
                            }
                        }
                        is ThumbnailResult.Blocked -> {
                            _uiState.update { s ->
                                if (s.liteConsole.activeDevice == null) s
                                else s.copy(
                                    liteConsole = s.liteConsole.copy(
                                        thumbnailBytes = null,
                                        thumbnailBlockedReason = thumb.reason,
                                        thumbnailBlockedMessage = thumb.message,
                                        thumbnailLoading = false,
                                    ),
                                )
                            }
                        }
                        is ThumbnailResult.Unsupported -> {
                            _uiState.update { s ->
                                if (s.liteConsole.activeDevice == null) s
                                else s.copy(
                                    liteConsole = s.liteConsole.copy(
                                        thumbnailBytes = null,
                                        thumbnailUnsupported = true,
                                        thumbnailBlockedMessage = thumb.message,
                                        thumbnailLoading = false,
                                    ),
                                )
                            }
                        }
                        is ThumbnailResult.Error -> Unit
                    }
                }
                delay(2_000L)
            }
        }
    }

    fun selectLiteConsoleTab(tab: LiteConsoleTab) {
        _uiState.update { s ->
            s.copy(liteConsole = s.liteConsole.copy(selectedTab = tab))
        }
        val lc = _uiState.value.liteConsole
        if (lc.resolvedHost != null && !lc.requiresPinUnlock) {
            when (tab) {
                LiteConsoleTab.FILES -> if (lc.entries.isEmpty() && !lc.filesLoading) loadRemoteFiles(lc.currentPath)
                LiteConsoleTab.PROCESSES -> if (lc.processes.isEmpty() && !lc.processesLoading) refreshRemoteProcesses()
                LiteConsoleTab.TERMINAL -> if (!lc.terminalConnected && !lc.terminalConnecting && !lc.terminalFeatureDisabled) connectLiteTerminal()
            }
        }
    }

    private fun refreshLiteConsoleActiveTab() {
        when (_uiState.value.liteConsole.selectedTab) {
            LiteConsoleTab.FILES -> loadRemoteFiles(_uiState.value.liteConsole.currentPath)
            LiteConsoleTab.PROCESSES -> refreshRemoteProcesses()
            LiteConsoleTab.TERMINAL -> connectLiteTerminal()
        }
    }

    fun submitLiteConsolePin(pin: String) {
        val state = _uiState.value
        val lc = state.liteConsole
        val device = lc.activeDevice ?: return
        val host = lc.resolvedHost ?: return
        val authKey = lc.resolvedAuthKey ?: return
        if (lc.isVerifyingPin) return

        viewModelScope.launch {
            _uiState.update { s ->
                s.copy(liteConsole = s.liteConsole.copy(isVerifyingPin = true, pinPromptMessage = null))
            }
            val resp = withContext(Dispatchers.IO) {
                peerClient.authenticateConsole(
                    targetHost = host,
                    agentPort = lc.resolvedAgentPort,
                    agentAuthKey = authKey,
                    securityPin = pin.trim(),
                    controllerDeviceKey = state.localDeviceKey,
                    controllerDeviceName = state.localDisplayName,
                )
            }
            if (resp.ok) {
                if (!resp.token.isNullOrBlank()) {
                    consoleTokens[consoleTokenCacheKey(device)] = CachedConsoleToken(
                        token = resp.token,
                        expiresAtUtc = resp.expiresAtUtc,
                    )
                }
                _uiState.update { s ->
                    s.copy(
                        liteConsole = s.liteConsole.copy(
                            requiresPinUnlock = false,
                            isVerifyingPin = false,
                            pinPromptMessage = null,
                        ),
                    )
                }
                refreshLiteConsoleActiveTab()
            } else {
                _uiState.update { s ->
                    s.copy(
                        liteConsole = s.liteConsole.copy(
                            isVerifyingPin = false,
                            requiresPinUnlock = true,
                            pinPromptMessage = resp.message ?: "安全密码错误，请重试。",
                        ),
                    )
                }
            }
        }
    }

    fun dismissLiteConsolePinPrompt() {
        _uiState.update { s ->
            s.copy(liteConsole = s.liteConsole.copy(requiresPinUnlock = false, isVerifyingPin = false))
        }
    }

    fun requestLiteConsolePinUnlock(reason: String = "需要验证目标设备的独立安全密码：") {
        _uiState.value.liteConsole.activeDevice?.let { clearCachedConsoleToken(it) }
        _uiState.update { s ->
            s.copy(
                liteConsole = s.liteConsole.copy(
                    requiresPinUnlock = true,
                    pinPromptMessage = reason,
                ),
            )
        }
    }

    fun loadRemoteFiles(path: String? = null) {
        val state = _uiState.value
        val lc = state.liteConsole
        val device = lc.activeDevice ?: return
        val host = lc.resolvedHost ?: return
        val authKey = lc.resolvedAuthKey ?: return
        val token = getCachedConsoleToken(device)

        viewModelScope.launch {
            _uiState.update { s ->
                s.copy(liteConsole = s.liteConsole.copy(filesLoading = true, filesError = null))
            }
            val res = withContext(Dispatchers.IO) {
                peerClient.listFiles(
                    targetHost = host,
                    agentPort = lc.resolvedAgentPort,
                    agentAuthKey = authKey,
                    path = path,
                    consoleToken = token,
                    controllerDeviceKey = state.localDeviceKey,
                )
            }
            if (res.requiresConsolePin) {
                clearCachedConsoleToken(device)
                _uiState.update { s ->
                    s.copy(
                        liteConsole = s.liteConsole.copy(
                            filesLoading = false,
                            requiresPinUnlock = true,
                            pinPromptMessage = res.error ?: "请先验证安全密码以浏览远程文件。",
                        ),
                    )
                }
                return@launch
            }
            if (!res.ok || res.response == null) {
                _uiState.update { s ->
                    s.copy(
                        liteConsole = s.liteConsole.copy(
                            filesLoading = false,
                            filesError = res.error ?: "加载目录失败。",
                            filesFeatureDisabled = res.featureDisabled,
                            filesUnsupported = res.unsupported,
                        ),
                    )
                }
                return@launch
            }
            val body = res.response
            val sortedEntries = body.entries.sortedWith(
                compareByDescending<RemoteFileEntry> { it.isDirectory }
                    .thenBy(String.CASE_INSENSITIVE_ORDER) { it.name },
            )
            _uiState.update { s ->
                s.copy(
                    liteConsole = s.liteConsole.copy(
                        filesLoading = false,
                        filesError = null,
                        filesFeatureDisabled = false,
                        filesUnsupported = false,
                        currentPath = body.currentPath,
                        parentPath = body.parentPath,
                        roots = body.roots,
                        quickLinks = body.quickLinks,
                        entries = sortedEntries,
                    ),
                )
            }
        }
    }

    fun uploadUriInLiteConsole(uri: Uri) {
        val state = _uiState.value
        val lc = state.liteConsole
        val device = lc.activeDevice ?: return
        val host = lc.resolvedHost ?: return
        val authKey = lc.resolvedAuthKey ?: return
        val token = getCachedConsoleToken(device)

        val (queriedName, queriedSize) = LiteConsolePolicy.queryUriMetadata(app.contentResolver, uri)
        val mime = try {
            app.contentResolver.getType(uri)
        } catch (_: Exception) {
            null
        }
        val fileName = LiteConsolePolicy.sanitizeFileName(
            rawName = queriedName,
            fallback = LiteConsolePolicy.inferFallbackFileName(uri.toString(), mime),
        )

        liteConsoleTransferJob?.cancel()
        liteConsoleTransferJob = viewModelScope.launch {
            _uiState.update { s ->
                s.copy(
                    liteConsole = s.liteConsole.copy(
                        activeTransfer = LiteConsoleTransferState(
                            fileName = fileName,
                            isUpload = true,
                            totalBytes = queriedSize ?: 0L,
                            statusText = "正在校验文件摘要…",
                        ),
                    ),
                )
            }
            try {
                val res = peerClient.uploadFileChunked(
                    context = app,
                    uri = uri,
                    fileName = fileName,
                    targetHost = host,
                    agentPort = lc.resolvedAgentPort,
                    agentAuthKey = authKey,
                    destinationDir = lc.currentPath,
                    consoleToken = token,
                    controllerDeviceKey = state.localDeviceKey,
                    onProgress = { p ->
                        val label = when (p.phase) {
                            "hashing" -> "正在计算 SHA-256…"
                            "committing" -> "正在合并校验落盘…"
                            "done" -> "上传完成"
                            else -> "正在上传 (${p.chunkIndex}/${p.totalChunks})"
                        }
                        _uiState.update { s ->
                            s.copy(
                                liteConsole = s.liteConsole.copy(
                                    activeTransfer = LiteConsoleTransferState(
                                        fileName = fileName,
                                        isUpload = true,
                                        bytesTransferred = p.bytesTransferred,
                                        totalBytes = p.totalBytes,
                                        fraction = p.fraction,
                                        statusText = label,
                                    ),
                                ),
                            )
                        }
                    },
                )
                if (res.requiresConsolePin) {
                    clearCachedConsoleToken(device)
                    _uiState.update { s ->
                        s.copy(
                            liteConsole = s.liteConsole.copy(
                                activeTransfer = null,
                                requiresPinUnlock = true,
                                pinPromptMessage = res.error ?: "请验证安全密码后再上传文件。",
                            ),
                        )
                    }
                    return@launch
                }
                if (res.ok) {
                    _uiState.update { s ->
                        s.copy(
                            liteConsole = s.liteConsole.copy(
                                activeTransfer = LiteConsoleTransferState(
                                    fileName = res.fileName ?: fileName,
                                    isUpload = true,
                                    bytesTransferred = res.sizeBytes,
                                    totalBytes = res.sizeBytes,
                                    fraction = 1f,
                                    statusText = "已上传到 ${res.savedPath ?: lc.currentPath ?: "目标主机"}",
                                    isFinished = true,
                                ),
                            ),
                        )
                    }
                    loadRemoteFiles(lc.currentPath)
                } else {
                    _uiState.update { s ->
                        s.copy(
                            liteConsole = s.liteConsole.copy(
                                activeTransfer = LiteConsoleTransferState(
                                    fileName = fileName,
                                    isUpload = true,
                                    statusText = "上传失败",
                                    isFinished = true,
                                    error = res.error ?: "上传失败",
                                ),
                            ),
                        )
                    }
                }
            } catch (_: CancellationException) {
                _uiState.update { s ->
                    s.copy(liteConsole = s.liteConsole.copy(activeTransfer = null))
                }
            }
        }
    }

    fun downloadRemoteFileToDownloads(entry: RemoteFileEntry) {
        if (entry.isDirectory) return
        val state = _uiState.value
        val lc = state.liteConsole
        val device = lc.activeDevice ?: return
        val host = lc.resolvedHost ?: return
        val authKey = lc.resolvedAuthKey ?: return
        val token = getCachedConsoleToken(device)
        val safeName = LiteConsolePolicy.sanitizeFileName(entry.name)

        liteConsoleTransferJob?.cancel()
        liteConsoleTransferJob = viewModelScope.launch {
            val partDir = File(app.cacheDir, "remotedesk_downloads")
            val partHash = CryptoHexHelpers.sha256Hex(entry.path.toByteArray(Charsets.UTF_8)).take(20)
            val partFile = File(partDir, "$partHash.part")
            val existingLen = if (partFile.exists()) partFile.length() else 0L

            _uiState.update { s ->
                s.copy(
                    liteConsole = s.liteConsole.copy(
                        activeTransfer = LiteConsoleTransferState(
                            fileName = safeName,
                            isUpload = false,
                            bytesTransferred = existingLen,
                            totalBytes = entry.sizeBytes,
                            fraction = if (entry.sizeBytes > 0L) (existingLen.toFloat() / entry.sizeBytes).coerceIn(0f, 1f) else 0f,
                            statusText = if (existingLen > 0L) "正在断点续传…" else "正在下载…",
                        ),
                    ),
                )
            }
            try {
                val res = peerClient.downloadFileResumable(
                    targetHost = host,
                    agentPort = lc.resolvedAgentPort,
                    agentAuthKey = authKey,
                    remotePath = entry.path,
                    targetFile = partFile,
                    consoleToken = token,
                    controllerDeviceKey = state.localDeviceKey,
                    onProgress = { p ->
                        val total = if (p.totalBytes > 0L) p.totalBytes else entry.sizeBytes
                        val frac = if (total > 0L) (p.bytesReceived.toDouble() / total.toDouble()).toFloat().coerceIn(0f, 1f) else 0f
                        _uiState.update { s ->
                            s.copy(
                                liteConsole = s.liteConsole.copy(
                                    activeTransfer = LiteConsoleTransferState(
                                        fileName = safeName,
                                        isUpload = false,
                                        bytesTransferred = p.bytesReceived,
                                        totalBytes = total,
                                        fraction = frac,
                                        statusText = "正在下载到手机「下载」目录…",
                                    ),
                                ),
                            )
                        }
                    },
                )
                if (res.requiresConsolePin) {
                    clearCachedConsoleToken(device)
                    _uiState.update { s ->
                        s.copy(
                            liteConsole = s.liteConsole.copy(
                                activeTransfer = null,
                                requiresPinUnlock = true,
                                pinPromptMessage = res.error ?: "请验证安全密码后再下载文件。",
                            ),
                        )
                    }
                    return@launch
                }
                if (!res.ok) {
                    _uiState.update { s ->
                        s.copy(
                            liteConsole = s.liteConsole.copy(
                                activeTransfer = LiteConsoleTransferState(
                                    fileName = safeName,
                                    isUpload = false,
                                    statusText = "下载失败",
                                    isFinished = true,
                                    error = res.error ?: "下载失败",
                                ),
                            ),
                        )
                    }
                    return@launch
                }

                val savedLocation = withContext(Dispatchers.IO) {
                    saveFileToAndroidDownloads(partFile, safeName)
                }
                partFile.delete()
                _uiState.update { s ->
                    s.copy(
                        liteConsole = s.liteConsole.copy(
                            activeTransfer = LiteConsoleTransferState(
                                fileName = safeName,
                                isUpload = false,
                                bytesTransferred = res.totalBytes,
                                totalBytes = res.totalBytes,
                                fraction = 1f,
                                statusText = "已保存到 $savedLocation",
                                isFinished = true,
                            ),
                        ),
                    )
                }
            } catch (_: CancellationException) {
                _uiState.update { s ->
                    s.copy(
                        liteConsole = s.liteConsole.copy(
                            activeTransfer = LiteConsoleTransferState(
                                fileName = safeName,
                                isUpload = false,
                                statusText = "已暂停下载（再次点击该文件可断点续传）",
                                isFinished = true,
                            ),
                        ),
                    )
                }
            } catch (e: Exception) {
                _uiState.update { s ->
                    s.copy(
                        liteConsole = s.liteConsole.copy(
                            activeTransfer = LiteConsoleTransferState(
                                fileName = safeName,
                                isUpload = false,
                                statusText = "保存文件失败",
                                isFinished = true,
                                error = e.message ?: "无法写入下载目录",
                            ),
                        ),
                    )
                }
            }
        }
    }

    private fun saveFileToAndroidDownloads(sourceFile: File, displayName: String): String {
        val resolver = app.contentResolver
        val values = ContentValues().apply {
            put(MediaStore.Downloads.DISPLAY_NAME, displayName)
            put(MediaStore.Downloads.MIME_TYPE, "application/octet-stream")
            put(MediaStore.Downloads.RELATIVE_PATH, "${Environment.DIRECTORY_DOWNLOADS}/RemoteDesk")
            put(MediaStore.Downloads.IS_PENDING, 1)
        }
        val uri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values)
            ?: throw IllegalStateException("无法在系统「下载」目录创建文件。")
        try {
            resolver.openOutputStream(uri)?.use { out ->
                sourceFile.inputStream().use { input ->
                    input.copyTo(out, bufferSize = 64 * 1024)
                }
            } ?: throw IllegalStateException("无法写入系统「下载」目录。")
            val doneValues = ContentValues().apply {
                put(MediaStore.Downloads.IS_PENDING, 0)
            }
            resolver.update(uri, doneValues, null, null)
            return "Download/RemoteDesk/$displayName"
        } catch (e: Exception) {
            try {
                resolver.delete(uri, null, null)
            } catch (_: Throwable) {
            }
            throw e
        }
    }

    fun cancelLiteConsoleTransfer() {
        liteConsoleTransferJob?.cancel()
        liteConsoleTransferJob = null
    }

    fun dismissLiteConsoleTransferBanner() {
        _uiState.update { s ->
            s.copy(liteConsole = s.liteConsole.copy(activeTransfer = null))
        }
    }

    fun refreshRemoteProcesses() {
        val state = _uiState.value
        val lc = state.liteConsole
        val device = lc.activeDevice ?: return
        val host = lc.resolvedHost ?: return
        val authKey = lc.resolvedAuthKey ?: return
        val token = getCachedConsoleToken(device)

        viewModelScope.launch {
            _uiState.update { s ->
                s.copy(liteConsole = s.liteConsole.copy(processesLoading = true, processesError = null))
            }
            val res = withContext(Dispatchers.IO) {
                peerClient.listProcesses(
                    targetHost = host,
                    agentPort = lc.resolvedAgentPort,
                    agentAuthKey = authKey,
                    consoleToken = token,
                    controllerDeviceKey = state.localDeviceKey,
                )
            }
            if (res.requiresConsolePin) {
                clearCachedConsoleToken(device)
                _uiState.update { s ->
                    s.copy(
                        liteConsole = s.liteConsole.copy(
                            processesLoading = false,
                            requiresPinUnlock = true,
                            pinPromptMessage = res.error ?: "请验证安全密码以查看远程进程。",
                        ),
                    )
                }
                return@launch
            }
            if (!res.ok) {
                _uiState.update { s ->
                    s.copy(
                        liteConsole = s.liteConsole.copy(
                            processesLoading = false,
                            processesError = res.error ?: "获取进程列表失败。",
                            processesFeatureDisabled = res.featureDisabled,
                            processesUnsupported = res.unsupported,
                        ),
                    )
                }
                return@launch
            }
            _uiState.update { s ->
                s.copy(
                    liteConsole = s.liteConsole.copy(
                        processesLoading = false,
                        processesError = null,
                        processesFeatureDisabled = false,
                        processesUnsupported = false,
                        processes = res.processes,
                    ),
                )
            }
        }
    }

    fun setProcessSearchQuery(query: String) {
        _uiState.update { s ->
            s.copy(liteConsole = s.liteConsole.copy(processSearchQuery = query))
        }
    }

    fun setProcessSortBy(order: ProcessSortOrder) {
        _uiState.update { s ->
            s.copy(liteConsole = s.liteConsole.copy(processSortBy = order))
        }
    }

    fun killRemoteProcess(process: RemoteProcessInfo, force: Boolean = false) {
        if (process.isProtected || LiteConsolePolicy.isProtectedProcess(process.name, process.pid)) {
            showBanner("「${process.name}」为受保护的系统或核心进程，禁止结束。", RDBadgeTone.WARNING)
            return
        }
        val state = _uiState.value
        val lc = state.liteConsole
        val device = lc.activeDevice ?: return
        val host = lc.resolvedHost ?: return
        val authKey = lc.resolvedAuthKey ?: return
        val token = getCachedConsoleToken(device)

        viewModelScope.launch {
            _uiState.update { s -> s.copy(liteConsole = s.liteConsole.copy(killingPid = process.pid)) }
            val res = withContext(Dispatchers.IO) {
                peerClient.killProcess(
                    targetHost = host,
                    agentPort = lc.resolvedAgentPort,
                    agentAuthKey = authKey,
                    pid = process.pid,
                    force = force,
                    consoleToken = token,
                    controllerDeviceKey = state.localDeviceKey,
                )
            }
            _uiState.update { s -> s.copy(liteConsole = s.liteConsole.copy(killingPid = null)) }
            if (res.requiresConsolePin) {
                clearCachedConsoleToken(device)
                requestLiteConsolePinUnlock(res.error ?: "请验证安全密码后再结束进程。")
                return@launch
            }
            if (res.ok) {
                showBanner("已结束进程 ${process.name} (PID ${process.pid})。", RDBadgeTone.READY)
                refreshRemoteProcesses()
            } else {
                showBanner(res.message ?: res.error ?: "结束进程失败。", RDBadgeTone.DANGER)
            }
        }
    }

    fun connectLiteTerminal() {
        val state = _uiState.value
        val lc = state.liteConsole
        val device = lc.activeDevice ?: return
        val host = lc.resolvedHost ?: return
        val authKey = lc.resolvedAuthKey ?: return
        val token = getCachedConsoleToken(device)

        activeTerminalHandle?.closeGracefully()
        activeTerminalHandle = null

        _uiState.update { s ->
            s.copy(
                liteConsole = s.liteConsole.copy(
                    terminalConnecting = true,
                    terminalConnected = false,
                    terminalError = null,
                    terminalFeatureDisabled = false,
                    terminalUnsupported = false,
                ),
            )
        }

        val handle = peerClient.openTerminalWebSocket(
            targetHost = host,
            agentPort = lc.resolvedAgentPort,
            agentAuthKey = authKey,
            cols = 100,
            rows = 28,
            consoleToken = token,
            controllerDeviceKey = state.localDeviceKey,
            listener = object : TerminalSessionListener {
                override fun onOpen() {
                    viewModelScope.launch {
                        _uiState.update { s ->
                            s.copy(
                                liteConsole = s.liteConsole.copy(
                                    terminalConnecting = false,
                                    terminalConnected = true,
                                    terminalError = null,
                                ),
                            )
                        }
                    }
                }

                override fun onMessage(message: TerminalMessage) {
                    viewModelScope.launch {
                        when (message.type) {
                            TerminalMessageTypes.READY -> {
                                val shell = message.shell ?: "shell"
                                appendTerminalText("[已连接 $shell (${message.cols ?: 100}x${message.rows ?: 28})]\n")
                                _uiState.update { s ->
                                    s.copy(
                                        liteConsole = s.liteConsole.copy(
                                            terminalConnecting = false,
                                            terminalConnected = true,
                                            terminalShell = shell,
                                        ),
                                    )
                                }
                            }
                            TerminalMessageTypes.OUTPUT -> {
                                val chunk = message.data.orEmpty()
                                if (chunk.isNotEmpty()) {
                                    appendTerminalText(stripBasicAnsiControlSequences(chunk))
                                }
                            }
                            TerminalMessageTypes.EXIT -> {
                                appendTerminalText("\n[终端进程已退出，退出码 ${message.exitCode ?: 0}]\n")
                                _uiState.update { s ->
                                    s.copy(
                                        liteConsole = s.liteConsole.copy(
                                            terminalConnected = false,
                                            terminalConnecting = false,
                                        ),
                                    )
                                }
                            }
                            TerminalMessageTypes.ERROR -> {
                                val errText = message.message ?: message.code ?: "终端发生错误"
                                appendTerminalText("\n[错误] $errText\n")
                                _uiState.update { s ->
                                    s.copy(liteConsole = s.liteConsole.copy(terminalError = errText))
                                }
                            }
                        }
                    }
                }

                override fun onClosed(code: Int, reason: String) {
                    viewModelScope.launch {
                        _uiState.update { s ->
                            s.copy(
                                liteConsole = s.liteConsole.copy(
                                    terminalConnected = false,
                                    terminalConnecting = false,
                                ),
                            )
                        }
                    }
                }

                override fun onFailure(statusCode: Int, errorCode: String?, message: String) {
                    viewModelScope.launch {
                        val isDisabled = statusCode == 403 && errorCode == LiteConsoleErrorCodes.FEATURE_DISABLED
                        val isPin = statusCode == 401
                        val isUnsupported = statusCode == 404 || statusCode == 501
                        if (isPin) {
                            clearCachedConsoleToken(device)
                        }
                        _uiState.update { s ->
                            s.copy(
                                liteConsole = s.liteConsole.copy(
                                    terminalConnected = false,
                                    terminalConnecting = false,
                                    terminalFeatureDisabled = isDisabled,
                                    terminalUnsupported = isUnsupported,
                                    terminalError = if (isDisabled || isPin) null else message,
                                    requiresPinUnlock = if (isPin) true else s.liteConsole.requiresPinUnlock,
                                    pinPromptMessage = if (isPin) message else s.liteConsole.pinPromptMessage,
                                ),
                            )
                        }
                    }
                }
            },
        )
        activeTerminalHandle = handle
    }

    fun sendTerminalCommand(command: String) {
        val handle = activeTerminalHandle ?: return
        handle.sendInput("$command\r")
    }

    fun sendTerminalSignal(signal: String) {
        val handle = activeTerminalHandle ?: return
        handle.sendSignal(signal)
    }

    fun clearTerminalOutput() {
        _uiState.update { s ->
            s.copy(liteConsole = s.liteConsole.copy(terminalOutput = ""))
        }
    }

    private fun appendTerminalText(text: String) {
        _uiState.update { s ->
            val combined = s.liteConsole.terminalOutput + text
            val trimmed = if (combined.length > 48_000) combined.takeLast(40_000) else combined
            s.copy(liteConsole = s.liteConsole.copy(terminalOutput = trimmed))
        }
    }

    private fun stripBasicAnsiControlSequences(raw: String): String =
        ANSI_ESCAPE_REGEX.replace(raw, "").replace("\r\n", "\n")

    // MARK: - Android System Share Intent Quick Send

    fun handleIncomingShareIntent(intent: Intent?) {
        val payload = LiteConsolePolicy.extractSharePayloadFromIntent(intent, app.contentResolver) ?: return
        quickSendJob?.cancel()
        _uiState.update {
            it.copy(
                quickSend = QuickSendUiState(
                    payload = payload,
                    totalItems = if (payload.hasFiles) payload.files.size else 1,
                ),
            )
        }
        if (_uiState.value.isLoggedIn && _uiState.value.syncedDevices.isEmpty()) {
            viewModelScope.launch {
                performCloudCheckin(silent = true)
            }
        }
    }

    fun dismissQuickSend() {
        quickSendJob?.cancel()
        quickSendJob = null
        _uiState.update { it.copy(quickSend = QuickSendUiState()) }
    }

    fun cancelQuickSend() {
        quickSendJob?.cancel()
        quickSendJob = null
        _uiState.update { s ->
            s.copy(
                quickSend = s.quickSend.copy(
                    isSending = false,
                    statusMessage = "已取消发送",
                ),
            )
        }
    }

    fun sendSharedPayloadToDevice(device: UnifiedDeviceItem, securityPin: String? = null) {
        val state = _uiState.value
        val payload = state.quickSend.payload ?: return
        val authKey = resolveAgentAuthKeyForDevice(state, device)
        if (!device.supportsAgentFeatures || authKey.isEmpty()) {
            _uiState.update { s ->
                s.copy(quickSend = s.quickSend.copy(errorMessage = "请先登录账号同步或加入 P2P 直连组网，再向在线电脑快传。"))
            }
            return
        }

        quickSendJob?.cancel()
        quickSendJob = viewModelScope.launch {
            _uiState.update { s ->
                s.copy(
                    quickSend = s.quickSend.copy(
                        isSending = true,
                        targetDevice = device,
                        errorMessage = null,
                        requiresPinForDevice = null,
                        pinPromptHint = null,
                        completed = false,
                        progressFraction = 0f,
                        statusMessage = "正在连接「${device.displayName}」…",
                    ),
                )
            }

            try {
                lastRouteFailureReason = null
                val route = resolveRouteForDevice(device)
                if (route == null) {
                    _uiState.update { s ->
                        s.copy(
                            quickSend = s.quickSend.copy(
                                isSending = false,
                                errorMessage = lastRouteFailureReason ?: "无法连接目标电脑「${device.displayName}」。",
                            ),
                        )
                    }
                    return@launch
                }

                // Plain text only -> send directly to remote host clipboard
                if (payload.hasTextOnly) {
                    _uiState.update { s ->
                        s.copy(quickSend = s.quickSend.copy(statusMessage = "正在同步文本到「${device.displayName}」剪贴板…"))
                    }
                    val clipRes = withContext(Dispatchers.IO) {
                        peerClient.setClipboard(
                            targetHost = route.targetHost,
                            agentPort = route.agentPort,
                            agentAuthKey = authKey,
                            payload = AgentClipboardSetRequestDto(kind = "text", text = payload.sharedText),
                        )
                    }
                    if (clipRes.ok) {
                        _uiState.update { s ->
                            s.copy(
                                quickSend = s.quickSend.copy(
                                    isSending = false,
                                    completed = true,
                                    progressFraction = 1f,
                                    statusMessage = "已将文本发送到「${device.displayName}」剪贴板！",
                                ),
                            )
                        }
                    } else {
                        _uiState.update { s ->
                            s.copy(
                                quickSend = s.quickSend.copy(
                                    isSending = false,
                                    errorMessage = clipRes.message ?: "发送文本到剪贴板失败。",
                                ),
                            )
                        }
                    }
                    return@launch
                }

                // Files -> authenticate Console PIN if needed, then chunked upload each URI
                var token = getCachedConsoleToken(device)
                val pinNeeded = (route.peerInfo?.consolePinRequired == true) ||
                    (route.peerInfo?.securityPinRequired == true) ||
                    device.securityPinRequired
                if (pinNeeded && token == null) {
                    if (securityPin.isNullOrBlank()) {
                        _uiState.update { s ->
                            s.copy(
                                quickSend = s.quickSend.copy(
                                    isSending = false,
                                    requiresPinForDevice = device,
                                    pinPromptHint = "「${device.displayName}」已启用独立安全密码，请输入安全密码后发送：",
                                ),
                            )
                        }
                        return@launch
                    }
                    val authResp = withContext(Dispatchers.IO) {
                        peerClient.authenticateConsole(
                            targetHost = route.targetHost,
                            agentPort = route.agentPort,
                            agentAuthKey = authKey,
                            securityPin = securityPin.trim(),
                            controllerDeviceKey = state.localDeviceKey,
                            controllerDeviceName = state.localDisplayName,
                        )
                    }
                    if (!authResp.ok) {
                        _uiState.update { s ->
                            s.copy(
                                quickSend = s.quickSend.copy(
                                    isSending = false,
                                    requiresPinForDevice = device,
                                    pinPromptHint = authResp.message ?: "安全密码错误，请重试。",
                                ),
                            )
                        }
                        return@launch
                    }
                    if (!authResp.token.isNullOrBlank()) {
                        token = authResp.token
                        consoleTokens[consoleTokenCacheKey(device)] = CachedConsoleToken(
                            token = authResp.token,
                            expiresAtUtc = authResp.expiresAtUtc,
                        )
                    }
                }

                val files = payload.files
                for ((idx, item) in files.withIndex()) {
                    _uiState.update { s ->
                        s.copy(
                            quickSend = s.quickSend.copy(
                                currentItemIndex = idx + 1,
                                totalItems = files.size,
                                currentFileName = item.displayName,
                                statusMessage = "正在发送 (${idx + 1}/${files.size})：${item.displayName}",
                            ),
                        )
                    }
                    val res = peerClient.uploadFileChunked(
                        context = app,
                        uri = Uri.parse(item.uriString),
                        fileName = item.displayName,
                        targetHost = route.targetHost,
                        agentPort = route.agentPort,
                        agentAuthKey = authKey,
                        destinationDir = null,
                        consoleToken = token,
                        controllerDeviceKey = state.localDeviceKey,
                        onProgress = { p ->
                            val overall = ((idx.toFloat() + p.fraction) / files.size.coerceAtLeast(1)).coerceIn(0f, 1f)
                            _uiState.update { s ->
                                s.copy(
                                    quickSend = s.quickSend.copy(
                                        progressFraction = overall,
                                        statusMessage = "正在发送 (${idx + 1}/${files.size}) ${item.displayName} · ${(p.fraction * 100).toInt()}%",
                                    ),
                                )
                            }
                        },
                    )
                    if (res.requiresConsolePin) {
                        clearCachedConsoleToken(device)
                        _uiState.update { s ->
                            s.copy(
                                quickSend = s.quickSend.copy(
                                    isSending = false,
                                    requiresPinForDevice = device,
                                    pinPromptHint = res.error ?: "请验证安全密码后再发送文件。",
                                ),
                            )
                        }
                        return@launch
                    }
                    if (!res.ok) {
                        _uiState.update { s ->
                            s.copy(
                                quickSend = s.quickSend.copy(
                                    isSending = false,
                                    errorMessage = res.error ?: "发送「${item.displayName}」失败。",
                                ),
                            )
                        }
                        return@launch
                    }
                }

                _uiState.update { s ->
                    s.copy(
                        quickSend = s.quickSend.copy(
                            isSending = false,
                            completed = true,
                            progressFraction = 1f,
                            statusMessage = "已完成向「${device.displayName}」快传 ${files.size} 个文件！",
                        ),
                    )
                }
            } catch (_: CancellationException) {
                _uiState.update { s ->
                    s.copy(quickSend = s.quickSend.copy(isSending = false))
                }
            } catch (e: Exception) {
                _uiState.update { s ->
                    s.copy(
                        quickSend = s.quickSend.copy(
                            isSending = false,
                            errorMessage = "快传失败：${e.message ?: "网络异常"}",
                        ),
                    )
                }
            }
        }
    }

    // MARK: - DirectP2P Serverless Mesh & Discovery

    fun setDirectP2PInviteUriRevealed(revealed: Boolean) {
        _uiState.update { it.copy(directP2PInviteUriRevealed = revealed) }
    }

    fun setDirectP2PPasteUriInput(value: String) {
        _uiState.update { it.copy(directP2PPasteUriInput = value) }
    }

    fun setDirectP2PAdvancedLabelInput(value: String) {
        _uiState.update { it.copy(directP2PAdvancedLabelInput = value) }
    }

    fun setDirectP2PAdvancedNetworkNameInput(value: String) {
        _uiState.update { it.copy(directP2PAdvancedNetworkNameInput = value) }
    }

    fun setDirectP2PAdvancedNetworkSecretInput(value: String) {
        _uiState.update { it.copy(directP2PAdvancedNetworkSecretInput = value) }
    }

    fun setDirectP2PCustomPeerInput(value: String) {
        _uiState.update { it.copy(directP2PCustomPeerInput = value) }
    }

    fun cancelPendingAutoConnect(silent: Boolean = false) {
        val hadPending = _uiState.value.pendingAutoConnect != null
        autoConnectGeneration += 1L
        autoConnectJob?.cancel()
        autoConnectJob = null
        if (hadPending) {
            _uiState.update { it.copy(pendingAutoConnect = null) }
            if (!silent) {
                showBanner("已取消自动连接。", RDBadgeTone.NEUTRAL)
            }
        }
    }

    fun clearHighlightedDevice() {
        if (_uiState.value.highlightedDeviceUniqueKey != null) {
            _uiState.update { it.copy(highlightedDeviceUniqueKey = null) }
        }
    }

    fun switchNetworkMode(targetMode: NetworkMode) {
        val state = _uiState.value
        val currentMode = state.effectiveNetworkMode
        if (currentMode == targetMode && state.settings.networkMode == targetMode) {
            return
        }

        cancelPendingAutoConnect(silent = true)

        viewModelScope.launch {
            directP2PDiscoveryJob?.cancel()
            easyTierRouteRefreshJob?.cancel()

            val latest = _uiState.value
            val nextRouteMode = when (targetMode) {
                NetworkMode.DIRECT_P2P -> latest.settings.directP2P?.routeMode ?: latest.easyTierRouteMode
                else -> latest.settings.easyTier?.routeMode ?: latest.easyTierRouteMode
            }
            val updatedSettings = latest.settings.copy(networkMode = targetMode)
            persistSettingsQuietly(updatedSettings)

            val initialP2P = if (targetMode == NetworkMode.DIRECT_P2P &&
                latest.directP2PDevices.isEmpty() &&
                !updatedSettings.directP2PCachedDevices.isNullOrEmpty()
            ) {
                DirectP2PPeerDiscovery.mergeDiscoveryResults(
                    onlineProbes = emptyList(),
                    existingCachedDevices = updatedSettings.directP2PCachedDevices,
                    deviceAliases = updatedSettings.deviceAliases,
                    localDeviceKey = latest.localDeviceKey,
                    usingPublicRelay = PublicRelayCatalog.usesPublicRelayPeers(
                        updatedSettings.directP2P,
                        updatedSettings.publicRelayCache,
                    ),
                ).devices
            } else {
                latest.directP2PDevices
            }

            _uiState.update {
                it.copy(
                    settings = updatedSettings,
                    easyTierRouteMode = nextRouteMode,
                    directP2PDevices = initialP2P,
                    directP2PFeedback = null,
                    directP2PFeedbackIsError = false,
                )
            }

            // Stop active tunnel cleanly before switching to the other mode's mesh.
            easyTierMutex.withLock {
                withContext(Dispatchers.IO) {
                    try {
                        easyTierBridge.stop()
                    } catch (_: Exception) {
                    }
                }
                activeTunnelTargetIp = null
                _uiState.update {
                    it.copy(
                        easyTierRunning = false,
                        easyTierPeerRows = emptyList(),
                        easyTierVirtualIpv4 = null,
                    )
                }
            }

            rebuildUnifiedDevices()
            startBackgroundLoop()

            when (targetMode) {
                NetworkMode.DIRECT_P2P -> {
                    if (updatedSettings.directP2P?.hasCredentials == true) {
                        startEasyTierInternal(silent = true)
                    }
                    showBanner("已切换至 P2P 直连组网。", RDBadgeTone.READY)
                }
                NetworkMode.CLOUD_SYNC -> {
                    if (_uiState.value.isLoggedIn) {
                        performCloudCheckin(silent = true)
                    }
                    ensureEasyTierStartedIfConfigured()
                    showBanner("已切换至账号同步。", RDBadgeTone.ACCENT)
                }
                NetworkMode.MANUAL -> {
                    ensureEasyTierStartedIfConfigured()
                    showBanner("已切换至手动 / 局域网模式。", RDBadgeTone.NEUTRAL)
                }
            }
        }
    }

    fun createDirectP2PMesh(label: String? = null) {
        cancelPendingAutoConnect(silent = true)
        viewModelScope.launch {
            try {
                val state = _uiState.value
                val effectiveLabel = (label ?: state.directP2PAdvancedLabelInput).trim().ifEmpty { "我的 P2P 网络" }
                val existingPeers = state.settings.directP2P?.peerUrls
                val generated = DirectP2PInviteUri.generate(
                    label = effectiveLabel,
                    peerUrls = existingPeers,
                )
                val config = DirectP2PConfig.createProtected(
                    networkName = generated.networkName,
                    plaintextNetworkSecret = generated.networkSecret,
                    label = generated.label,
                    peerUrls = generated.peerUrls.takeIf { it.isNotEmpty() },
                    useBuiltinPublicPeers = state.settings.directP2P?.useBuiltinPublicPeers ?: true,
                    routeMode = state.easyTierRouteMode,
                    enabled = true,
                    autoStartWithApp = true,
                )
                val inviteUri = DirectP2PInviteUri.format(config, generated.networkSecret, includeCustomPeers = true)
                val updatedSettings = state.settings.copy(
                    networkMode = NetworkMode.DIRECT_P2P,
                    directP2P = config,
                )
                settingsStore.save(updatedSettings)
                _uiState.update {
                    it.copy(
                        settings = updatedSettings,
                        directP2PInviteUri = inviteUri,
                        directP2PInviteUriRevealed = false,
                        directP2PAdvancedLabelInput = config.label.orEmpty(),
                        directP2PAdvancedNetworkNameInput = config.networkName,
                        directP2PAdvancedNetworkSecretInput = generated.networkSecret,
                        directP2PFeedback = "已创建 P2P 网络，可分享二维码或复制口令给其他设备加入。",
                        directP2PFeedbackIsError = false,
                    )
                }
                restartEasyTierForDirectP2P()
                showBanner("已创建 P2P 直连组网。", RDBadgeTone.READY)
            } catch (e: Exception) {
                val msg = e.message ?: "创建 P2P 网络失败。"
                _uiState.update { it.copy(directP2PFeedback = msg, directP2PFeedbackIsError = true) }
                showBanner(msg, RDBadgeTone.DANGER)
            }
        }
    }

    fun importDirectP2PInviteUri(
        rawUri: String,
        autoConnectTarget: Boolean = false,
    ): String? {
        val parsed = DirectP2PInviteUri.tryParse(rawUri)
        if (!parsed.ok || parsed.payload == null) {
            val err = parsed.error ?: "组网口令无效。"
            _uiState.update { it.copy(directP2PFeedback = err, directP2PFeedbackIsError = true) }
            return err
        }
        val payload = parsed.payload
        return try {
            cancelPendingAutoConnect(silent = true)

            val state = _uiState.value
            val useBuiltin = state.settings.directP2P?.useBuiltinPublicPeers ?: true
            val config = DirectP2PConfig.createProtected(
                networkName = payload.networkName,
                plaintextNetworkSecret = payload.networkSecret,
                label = payload.label,
                peerUrls = payload.peerUrls.takeIf { it.isNotEmpty() },
                useBuiltinPublicPeers = useBuiltin || payload.peerUrls.isEmpty(),
                routeMode = state.settings.directP2P?.routeMode ?: state.easyTierRouteMode,
                enabled = true,
                autoStartWithApp = true,
            )
            val formattedUri = DirectP2PInviteUri.format(config, payload.networkSecret, includeCustomPeers = true)
            val updatedSettings = state.settings.copy(
                networkMode = NetworkMode.DIRECT_P2P,
                directP2P = config,
            )
            settingsStore.save(updatedSettings)

            val shouldAutoConnect = autoConnectTarget || payload.targetHost != null
            val targetDisplayName = payload.targetHost?.displayName
                ?: payload.label?.takeIf { it.isNotBlank() }
                ?: "目标主机"

            val gen = if (shouldAutoConnect) {
                autoConnectGeneration += 1L
                autoConnectGeneration
            } else {
                autoConnectGeneration
            }

            val pending = if (shouldAutoConnect) {
                PendingDirectP2PAutoConnect(
                    generation = gen,
                    targetHost = payload.targetHost,
                    displayName = targetDisplayName,
                    networkName = payload.networkName,
                    statusText = "正在加入 P2P 网络并探测目标主机…",
                )
            } else {
                null
            }

            _uiState.update {
                it.copy(
                    settings = updatedSettings,
                    directP2PInviteUri = formattedUri,
                    directP2PInviteUriRevealed = false,
                    directP2PPasteUriInput = "",
                    directP2PAdvancedLabelInput = config.label.orEmpty(),
                    directP2PAdvancedNetworkNameInput = config.networkName,
                    directP2PAdvancedNetworkSecretInput = payload.networkSecret,
                    directP2PFeedback = "已加入「${config.label ?: config.networkName}」，正在发现设备…",
                    directP2PFeedbackIsError = false,
                    pendingAutoConnect = pending,
                    switchToDevicesTabToken = if (shouldAutoConnect) it.switchToDevicesTabToken + 1L else it.switchToDevicesTabToken,
                )
            }
            rebuildUnifiedDevices()

            if (shouldAutoConnect) {
                launchPendingAutoConnect(
                    generation = gen,
                    targetHost = payload.targetHost,
                    displayName = targetDisplayName,
                )
            } else {
                viewModelScope.launch {
                    restartEasyTierForDirectP2P()
                }
                showBanner("已加入 P2P 直连组网。", RDBadgeTone.READY)
            }
            null
        } catch (e: Exception) {
            val err = e.message ?: "导入组网口令失败。"
            _uiState.update { it.copy(directP2PFeedback = err, directP2PFeedbackIsError = true) }
            err
        }
    }

    private fun launchPendingAutoConnect(
        generation: Long,
        targetHost: DirectP2PInviteTargetHost?,
        displayName: String,
    ) {
        autoConnectJob?.cancel()
        autoConnectJob = viewModelScope.launch {
            fun isCurrentPending(): Boolean {
                val cur = _uiState.value.pendingAutoConnect
                return isActive && cur != null && cur.generation == generation
            }

            try {
                // Step 1: Fast LAN direct probe if targetHost provides a LAN IPv4 (same-LAN instant connect).
                val authKey = resolveDirectP2PAgentAuthKey(_uiState.value)
                val lanIp = targetHost?.lanIpv4?.trim().orEmpty()
                val routeMode = _uiState.value.settings.directP2P?.routeMode ?: _uiState.value.easyTierRouteMode
                if (targetHost != null && lanIp.isNotEmpty() && authKey.isNotEmpty() && routeMode != EasyTierRouteMode.FORCE_RELAY) {
                    _uiState.update { s ->
                        if (s.pendingAutoConnect?.generation == generation) {
                            s.copy(
                                pendingAutoConnect = s.pendingAutoConnect.copy(
                                    statusText = "正在优先尝试局域网直连 ($lanIp)…",
                                ),
                            )
                        } else {
                            s
                        }
                    }
                    val lanDevice = tryProbeTargetHostOverLan(
                        targetHost = targetHost,
                        lanIp = lanIp,
                        authKey = authKey,
                    )
                    if (!isCurrentPending()) return@launch
                    if (lanDevice != null) {
                        val mergedItem = upsertAndPinLanDiscoveredP2PDevice(lanDevice, generation)
                        if (mergedItem != null && isCurrentPending()) {
                            triggerAutoConnectNow(mergedItem, generation)
                            // Still bring EasyTier up in the background for mesh readiness.
                            viewModelScope.launch { restartEasyTierForDirectP2P() }
                            return@launch
                        }
                    }
                }

                if (!isCurrentPending()) return@launch
                _uiState.update { s ->
                    if (s.pendingAutoConnect?.generation == generation) {
                        s.copy(
                            pendingAutoConnect = s.pendingAutoConnect.copy(
                                statusText = "正在加入 P2P 网络并寻找「$displayName」…",
                            ),
                        )
                    } else {
                        s
                    }
                }

                restartEasyTierForDirectP2P()

                // Step 2: Poll P2P discovery (and retry LAN probe periodically) until online or timeout.
                val maxAttempts = 24
                for (attempt in 0 until maxAttempts) {
                    if (!isCurrentPending()) return@launch

                    val currentState = _uiState.value
                    val matched = findAutoConnectCandidate(targetHost, currentState.unifiedDevices)
                    if (matched != null) {
                        val matchedName = matched.displayName
                        _uiState.update { s ->
                            if (s.pendingAutoConnect?.generation == generation) {
                                s.copy(
                                    highlightedDeviceUniqueKey = matched.uniqueKey,
                                    pendingAutoConnect = s.pendingAutoConnect.copy(
                                        displayName = matchedName,
                                        matchedDeviceUniqueKey = matched.uniqueKey,
                                        statusText = if (matched.isOnline) {
                                            "已发现「$matchedName」，正在连接…"
                                        } else {
                                            "已找到「$matchedName」，正在等待对方上线…"
                                        },
                                    ),
                                )
                            } else {
                                s
                            }
                        }
                        rebuildUnifiedDevices()

                        if (matched.isOnline && !matched.isBusy) {
                            triggerAutoConnectNow(matched, generation)
                            return@launch
                        }
                    }

                    // Periodically re-check LAN direct reachability as well.
                    if (targetHost != null && lanIp.isNotEmpty() && authKey.isNotEmpty() &&
                        routeMode != EasyTierRouteMode.FORCE_RELAY &&
                        attempt % 3 == 2
                    ) {
                        val lanDevice = tryProbeTargetHostOverLan(
                            targetHost = targetHost,
                            lanIp = lanIp,
                            authKey = authKey,
                        )
                        if (!isCurrentPending()) return@launch
                        if (lanDevice != null) {
                            val mergedItem = upsertAndPinLanDiscoveredP2PDevice(lanDevice, generation)
                            if (mergedItem != null && isCurrentPending()) {
                                triggerAutoConnectNow(mergedItem, generation)
                                return@launch
                            }
                        }
                    }

                    delay(1_500L)
                    if (!isCurrentPending()) return@launch
                    refreshEasyTierStatusNow()
                    discoverDirectP2PPeersNow(silent = true)
                }

                if (isCurrentPending()) {
                    _uiState.update { it.copy(pendingAutoConnect = null) }
                    showBanner(
                        "已加入 P2P 网络，暂未发现「$displayName」在线，可在设备列表手动连接。",
                        RDBadgeTone.WARNING,
                    )
                }
            } catch (e: CancellationException) {
                throw e
            } catch (_: Exception) {
                if (isCurrentPending()) {
                    _uiState.update { it.copy(pendingAutoConnect = null) }
                }
            }
        }
    }

    private suspend fun tryProbeTargetHostOverLan(
        targetHost: DirectP2PInviteTargetHost,
        lanIp: String,
        authKey: String,
    ): DirectP2PDiscoveredDevice? {
        val agentPort = AgentIpcConstants.DEFAULT_AGENT_PORT
        val res = withContext(Dispatchers.IO) {
            try {
                peerClient.getInfo(
                    targetHost = lanIp,
                    agentPort = agentPort,
                    agentAuthKey = authKey,
                    timeoutOverrideSeconds = 1.6,
                )
            } catch (_: Exception) {
                null
            }
        } ?: return null
        val info = res.info
        if (!res.ok || info == null || info.deviceKey.isBlank()) return null

        val expectedKey = targetHost.deviceKey?.trim()?.takeIf { it.isNotEmpty() }
        if (expectedKey != null && !info.deviceKey.equals(expectedKey, ignoreCase = true)) {
            return null
        }

        val now = System.currentTimeMillis() / 1000L
        val remoteName = info.hostname.trim().ifEmpty { targetHost.displayName }
        val aliases = _uiState.value.settings.deviceAliases
        val displayName = aliases?.entries
            ?.firstOrNull { it.key.equals(info.deviceKey, ignoreCase = true) }
            ?.value?.trim()?.takeIf { it.isNotEmpty() }
            ?: remoteName
        val virtualIp = targetHost.virtualIpv4?.trim().orEmpty()
        return DirectP2PDiscoveredDevice(
            deviceKey = info.deviceKey.trim(),
            displayName = displayName,
            hostname = remoteName,
            virtualIpv4 = virtualIp,
            isOnline = true,
            isPublicRelay = false,
            connectionType = EasyTierPeerHelpers.CONNECTION_TYPE_P2P,
            latencyMs = null,
            protocol = "LAN",
            sunshineReady = info.sunshineReady,
            sunshinePort = if (info.sunshinePort in 1..65535) info.sunshinePort else DirectP2PPeerDiscovery.DEFAULT_SUNSHINE_PORT,
            agentPort = agentPort,
            securityPinRequired = info.securityPinRequired,
            isBeingControlled = info.isBeingControlled,
            isControllingOther = info.isControllingOther,
            controlledByName = info.controlledByName,
            supportsLiteConsole = info.supportsLiteConsole ?: false,
            liteConsoleFilesEnabled = info.liteConsoleFilesEnabled,
            liteConsoleProcessesEnabled = info.liteConsoleProcessesEnabled,
            liteConsoleTerminalEnabled = info.liteConsoleTerminalEnabled,
            liveThumbnailEnabled = info.liveThumbnailEnabled,
            consolePinRequired = info.consolePinRequired,
            agentVersion = info.agentVersion,
            hardwareSummary = null,
            lastSeenUtc = now,
            lanIpv4 = lanIp,
        )
    }

    private fun upsertAndPinLanDiscoveredP2PDevice(
        lanDevice: DirectP2PDiscoveredDevice,
        generation: Long,
    ): UnifiedDeviceItem? {
        val uniqueKey = "p2p:${lanDevice.deviceKey}"
        _uiState.update { s ->
            val updatedList = s.directP2PDevices.filterNot {
                it.deviceKey.equals(lanDevice.deviceKey, ignoreCase = true)
            } + lanDevice
            s.copy(
                directP2PDevices = updatedList,
                highlightedDeviceUniqueKey = uniqueKey,
                pendingAutoConnect = if (s.pendingAutoConnect?.generation == generation) {
                    s.pendingAutoConnect.copy(
                        displayName = lanDevice.displayName,
                        matchedDeviceUniqueKey = uniqueKey,
                        statusText = "已通过局域网发现「${lanDevice.displayName}」，正在连接…",
                    )
                } else {
                    s.pendingAutoConnect
                },
            )
        }
        rebuildUnifiedDevices()
        return _uiState.value.unifiedDevices.firstOrNull { it.uniqueKey == uniqueKey }
    }

    private fun findAutoConnectCandidate(
        targetHost: DirectP2PInviteTargetHost?,
        devices: List<UnifiedDeviceItem>,
    ): UnifiedDeviceItem? {
        val p2pItems = devices.filter { it.isDirectP2P }
        if (targetHost != null && !targetHost.isEmpty) {
            return DirectP2PInviteUri.findBestMatch(
                targetHost = targetHost,
                candidates = p2pItems,
                deviceKeySelector = { it.deviceKey },
                virtualIpv4Selector = { it.directP2PDevice?.virtualIpv4 ?: it.primaryHost },
                lanIpv4Selector = { it.directP2PDevice?.lanIpv4 },
                hostNameSelector = { it.directP2PDevice?.hostname ?: it.displayName },
                displayNameSelector = { it.displayName },
                isOnlineSelector = { it.isOnline },
            )
        }
        val onlineP2P = p2pItems.filter { it.isOnline && !it.isBusy }
        return if (onlineP2P.size == 1) onlineP2P.first() else null
    }

    private fun triggerAutoConnectNow(
        targetItem: UnifiedDeviceItem,
        generation: Long,
    ) {
        val state = _uiState.value
        val cur = state.pendingAutoConnect
        if (cur == null || cur.generation != generation) return
        if (state.isConnectingOrPairing || state.activeSessionLaunch != null) return

        _uiState.update {
            it.copy(
                pendingAutoConnect = null,
                highlightedDeviceUniqueKey = targetItem.uniqueKey,
                selectedDeviceKey = targetItem.uniqueKey,
            )
        }
        rebuildUnifiedDevices()
        connectDevice(targetItem)
    }

    fun resetDirectP2PKeyRotation() {
        cancelPendingAutoConnect(silent = true)
        viewModelScope.launch {
            try {
                val state = _uiState.value
                val existing = state.settings.directP2P
                val generated = DirectP2PInviteUri.generate(
                    label = existing?.label ?: "我的 P2P 网络",
                    peerUrls = existing?.peerUrls,
                )
                val config = DirectP2PConfig.createProtected(
                    networkName = generated.networkName,
                    plaintextNetworkSecret = generated.networkSecret,
                    label = generated.label,
                    peerUrls = generated.peerUrls.takeIf { it.isNotEmpty() },
                    useBuiltinPublicPeers = existing?.useBuiltinPublicPeers ?: true,
                    routeMode = existing?.routeMode ?: state.easyTierRouteMode,
                    enabled = true,
                    autoStartWithApp = existing?.autoStartWithApp ?: true,
                )
                val inviteUri = DirectP2PInviteUri.format(config, generated.networkSecret, includeCustomPeers = true)
                val updatedSettings = state.settings.copy(
                    networkMode = NetworkMode.DIRECT_P2P,
                    directP2P = config,
                    directP2PCachedDevices = null,
                )
                settingsStore.save(updatedSettings)
                _uiState.update {
                    it.copy(
                        settings = updatedSettings,
                        directP2PDevices = emptyList(),
                        directP2PInviteUri = inviteUri,
                        directP2PInviteUriRevealed = false,
                        directP2PAdvancedLabelInput = config.label.orEmpty(),
                        directP2PAdvancedNetworkNameInput = config.networkName,
                        directP2PAdvancedNetworkSecretInput = generated.networkSecret,
                        directP2PFeedback = "已重置组网口令，旧口令上的设备需重新扫码或粘贴导入。",
                        directP2PFeedbackIsError = false,
                        highlightedDeviceUniqueKey = null,
                    )
                }
                rebuildUnifiedDevices()
                restartEasyTierForDirectP2P()
                showBanner("已重置 P2P 组网口令。", RDBadgeTone.READY)
            } catch (e: Exception) {
                val msg = e.message ?: "重置口令失败。"
                _uiState.update { it.copy(directP2PFeedback = msg, directP2PFeedbackIsError = true) }
                showBanner(msg, RDBadgeTone.DANGER)
            }
        }
    }

    fun saveDirectP2PAdvancedConfig() {
        val state = _uiState.value
        val name = state.directP2PAdvancedNetworkNameInput.trim()
        val secret = state.directP2PAdvancedNetworkSecretInput.trim()
        val label = state.directP2PAdvancedLabelInput.trim().ifEmpty { null }
        val existing = state.settings.directP2P

        val strengthErr = DirectP2PInviteUri.validateStrengthError(name, secret)
        if (strengthErr != null) {
            _uiState.update { it.copy(directP2PFeedback = strengthErr, directP2PFeedbackIsError = true) }
            showBanner(strengthErr, RDBadgeTone.WARNING)
            return
        }

        try {
            val config = DirectP2PConfig.createProtected(
                networkName = name,
                plaintextNetworkSecret = secret,
                label = label,
                peerUrls = existing?.peerUrls,
                useBuiltinPublicPeers = existing?.useBuiltinPublicPeers ?: true,
                routeMode = existing?.routeMode ?: state.easyTierRouteMode,
                enabled = true,
                autoStartWithApp = existing?.autoStartWithApp ?: true,
            )
            val inviteUri = DirectP2PInviteUri.format(config, secret, includeCustomPeers = true)
            val updatedSettings = state.settings.copy(
                networkMode = NetworkMode.DIRECT_P2P,
                directP2P = config,
            )
            settingsStore.save(updatedSettings)
            _uiState.update {
                it.copy(
                    settings = updatedSettings,
                    directP2PInviteUri = inviteUri,
                    directP2PFeedback = "已保存高级设置并更新口令。",
                    directP2PFeedbackIsError = false,
                )
            }
            viewModelScope.launch {
                restartEasyTierForDirectP2P()
            }
            showBanner("已保存高级设置。", RDBadgeTone.READY)
        } catch (e: Exception) {
            val msg = e.message ?: "保存参数失败。"
            _uiState.update { it.copy(directP2PFeedback = msg, directP2PFeedbackIsError = true) }
        }
    }

    fun setDirectP2PUseBuiltinPublicPeers(enabled: Boolean) {
        val state = _uiState.value
        val existing = state.settings.directP2P ?: return
        if (!enabled && existing.peerUrls.isNullOrEmpty()) {
            _uiState.update {
                it.copy(
                    directP2PFeedback = "关闭内置公共节点前，请至少添加一个自定义节点。",
                    directP2PFeedbackIsError = true,
                )
            }
            return
        }
        val updatedConfig = existing.copy(useBuiltinPublicPeers = enabled)
        val updatedSettings = state.settings.copy(directP2P = updatedConfig)
        persistSettingsQuietly(updatedSettings)
        _uiState.update {
            it.copy(
                settings = updatedSettings,
                directP2PFeedback = if (enabled) "已开启使用内置公共节点。" else "已切换为仅使用自定义节点。",
                directP2PFeedbackIsError = false,
            )
        }
        if (state.isDirectP2PMode) {
            viewModelScope.launch { restartEasyTierForDirectP2P() }
        }
    }

    fun addDirectP2PCustomPeer() {
        val state = _uiState.value
        val rawUrl = state.directP2PCustomPeerInput.trim()
        if (rawUrl.isEmpty()) return
        val existing = state.settings.directP2P
        if (existing == null) {
            _uiState.update {
                it.copy(directP2PFeedback = "请先创建或加入 P2P 网络。", directP2PFeedbackIsError = true)
            }
            return
        }
        try {
            val validated = EasyTierConfig.validatePeerUrl(rawUrl)
            val currentPeers = existing.peerUrls.orEmpty().toMutableList()
            if (currentPeers.any { it.equals(validated, ignoreCase = true) }) {
                _uiState.update {
                    it.copy(directP2PCustomPeerInput = "", directP2PFeedback = "该节点已存在。", directP2PFeedbackIsError = false)
                }
                return
            }
            if (currentPeers.size >= EasyTierConfig.MAX_EFFECTIVE_PEER_URLS) {
                _uiState.update {
                    it.copy(
                        directP2PFeedback = "最多支持配置 ${EasyTierConfig.MAX_EFFECTIVE_PEER_URLS} 个节点。",
                        directP2PFeedbackIsError = true,
                    )
                }
                return
            }
            currentPeers.add(0, validated)
            val updatedConfig = existing.copy(peerUrls = currentPeers)
            val secret = updatedConfig.tryUnprotectNetworkSecret()
            val updatedUri = if (!secret.isNullOrEmpty()) {
                runCatching { DirectP2PInviteUri.format(updatedConfig, secret, includeCustomPeers = true) }.getOrNull()
            } else {
                state.directP2PInviteUri
            }
            val updatedSettings = state.settings.copy(directP2P = updatedConfig)
            persistSettingsQuietly(updatedSettings)
            _uiState.update {
                it.copy(
                    settings = updatedSettings,
                    directP2PCustomPeerInput = "",
                    directP2PInviteUri = updatedUri,
                    directP2PFeedback = "已添加自定义节点：$validated",
                    directP2PFeedbackIsError = false,
                )
            }
            if (state.isDirectP2PMode) {
                viewModelScope.launch { restartEasyTierForDirectP2P() }
            }
        } catch (e: Exception) {
            _uiState.update {
                it.copy(directP2PFeedback = e.message ?: "节点地址无效。", directP2PFeedbackIsError = true)
            }
        }
    }

    fun removeDirectP2PCustomPeer(url: String) {
        val state = _uiState.value
        val existing = state.settings.directP2P ?: return
        val remaining = existing.peerUrls.orEmpty().filterNot { it.equals(url, ignoreCase = true) }
        val useBuiltin = if (remaining.isEmpty()) true else existing.useBuiltinPublicPeers
        val updatedConfig = existing.copy(
            peerUrls = remaining.takeIf { it.isNotEmpty() },
            useBuiltinPublicPeers = useBuiltin,
        )
        val secret = updatedConfig.tryUnprotectNetworkSecret()
        val updatedUri = if (!secret.isNullOrEmpty()) {
            runCatching { DirectP2PInviteUri.format(updatedConfig, secret, includeCustomPeers = true) }.getOrNull()
        } else {
            state.directP2PInviteUri
        }
        val updatedSettings = state.settings.copy(directP2P = updatedConfig)
        persistSettingsQuietly(updatedSettings)
        _uiState.update {
            it.copy(
                settings = updatedSettings,
                directP2PInviteUri = updatedUri,
                directP2PFeedback = "已移除自定义节点。",
                directP2PFeedbackIsError = false,
            )
        }
        if (state.isDirectP2PMode) {
            viewModelScope.launch { restartEasyTierForDirectP2P() }
        }
    }

    fun refreshPublicRelayCatalog() {
        if (_uiState.value.isRefreshingPublicRelays) return
        viewModelScope.launch {
            _uiState.update { it.copy(isRefreshingPublicRelays = true, directP2PPublicRelayFeedback = null) }
            try {
                val settings = _uiState.value.settings
                val result = PublicRelayCatalog.fetchRemotePeers(
                    updateRepository = settings.updateRepository,
                    downloadMirrorPrefix = settings.downloadMirrorPrefix,
                )
                if (result.succeeded) {
                    val cache = PublicRelayCache(
                        peers = result.peers,
                        fetchedAtUtc = result.fetchedAtUtc,
                        sourceUrl = result.sourceUrl,
                    )
                    val updatedSettings = _uiState.value.settings.copy(publicRelayCache = cache)
                    persistSettingsQuietly(updatedSettings)
                    _uiState.update {
                        it.copy(
                            settings = updatedSettings,
                            directP2PPublicRelayFeedback = "已刷新公共节点（共 ${result.peers.size} 个）。",
                        )
                    }
                    if (_uiState.value.isDirectP2PMode && _uiState.value.easyTierRunning) {
                        restartEasyTierForDirectP2P()
                    }
                    showBanner("公共节点已刷新（${result.peers.size} 个）。", RDBadgeTone.READY)
                } else {
                    val msg = result.errorMessage ?: "远程公共节点获取失败，继续使用内置节点。"
                    _uiState.update { it.copy(directP2PPublicRelayFeedback = msg) }
                    showBanner(msg, RDBadgeTone.WARNING)
                }
            } finally {
                _uiState.update { it.copy(isRefreshingPublicRelays = false) }
            }
        }
    }

    fun refreshDirectP2PNow() {
        directP2PDiscoveryJob?.cancel()
        directP2PDiscoveryJob = viewModelScope.launch {
            ensureEasyTierStartedIfConfigured()
            refreshEasyTierStatusNow()
            discoverDirectP2PPeersNow(silent = false)
        }
    }

    private suspend fun restartEasyTierForDirectP2P() {
        easyTierMutex.withLock {
            withContext(Dispatchers.IO) {
                try {
                    easyTierBridge.stop()
                } catch (_: Exception) {
                }
            }
            activeTunnelTargetIp = null
            _uiState.update { it.copy(easyTierRunning = false) }
        }
        startEasyTierInternal(silent = true)
        delay(600L)
        refreshEasyTierStatusNow()
        discoverDirectP2PPeersNow(silent = true)
    }

    suspend fun discoverDirectP2PPeersNow(silent: Boolean) {
        val state = _uiState.value
        if (!state.isDirectP2PMode) return
        val p2p = state.settings.directP2P ?: return
        val authKey = resolveDirectP2PAgentAuthKey(state)
        if (authKey.isEmpty()) return

        _uiState.update { it.copy(isDiscoveringDirectP2P = true) }
        try {
            val allPeers = if (easyTierBridge.isAvailable) {
                withContext(Dispatchers.IO) {
                    try {
                        easyTierBridge.collectNetworkInfos().flatMap { it.peers }
                    } catch (_: Exception) {
                        emptyList()
                    }
                }
            } else {
                emptyList()
            }

            val candidates = DirectP2PPeerDiscovery.filterProbeCandidates(
                easyTierPeers = allPeers,
                localVirtualIpv4 = state.effectiveLocalVirtualIpv4,
                localHostName = state.localNetworkInfo.hostName,
            )

            // On Android no-tun mode, map candidate peer IPs to local 127.0.0.1 loopback probe ports
            // when not currently streaming/connecting so GET /agent/v1/info reaches each peer.
            val agentPort = AgentIpcConstants.DEFAULT_AGENT_PORT
            var forwardPortByIp = extractTcpAgentForwardPortMap(easyTierBridge.currentConfig, agentPort)
            val missingIps = candidates.map { it.virtualIpv4 }.filter { !forwardPortByIp.containsKey(it.lowercase()) }
            val latest = _uiState.value
            val canAttachProbeForwards = missingIps.isNotEmpty() &&
                easyTierBridge.isAvailable &&
                latest.activeSessionLaunch == null &&
                !latest.isConnectingOrPairing &&
                !latest.liteConsole.isConnecting &&
                !latest.quickSend.isSending

            if (canAttachProbeForwards) {
                val (probeRules, _) = EasyTierNoTunConfigBuilder.discoveryProbeForwards(
                    peerVirtualIps = candidates.map { it.virtualIpv4 },
                    agentPort = agentPort,
                )
                if (probeRules.isNotEmpty()) {
                    var restartedForDiscovery = false
                    easyTierMutex.withLock {
                        val lockedState = _uiState.value
                        if (lockedState.activeSessionLaunch == null &&
                            !lockedState.isConnectingOrPairing &&
                            !lockedState.liteConsole.isConnecting
                        ) {
                            val nextCfg = buildActiveNoTunConfig(
                                state = lockedState,
                                targetVirtualIp = activeTunnelTargetIp,
                                extraPortForwards = probeRules,
                                sunshinePort = activeTunnelSunshinePort,
                                agentPort = activeTunnelAgentPort,
                            )
                            if (nextCfg != null && nextCfg != easyTierBridge.currentConfig) {
                                withContext(Dispatchers.IO) {
                                    try {
                                        easyTierBridge.start(nextCfg)
                                        restartedForDiscovery = true
                                    } catch (_: Exception) {
                                    }
                                }
                            }
                        }
                    }
                    if (restartedForDiscovery) {
                        delay(450L)
                        forwardPortByIp = extractTcpAgentForwardPortMap(easyTierBridge.currentConfig, agentPort)
                    }
                }
            }

            val usingPublicRelay = PublicRelayCatalog.usesPublicRelayPeers(
                config = p2p,
                cache = _uiState.value.settings.publicRelayCache,
            )

            val result = withContext(Dispatchers.IO) {
                DirectP2PPeerDiscovery.discover(
                    easyTierPeers = allPeers,
                    agentAuthKey = authKey,
                    existingCachedDevices = _uiState.value.settings.directP2PCachedDevices,
                    probe = { host, port, key ->
                        val mappedLocalPort = forwardPortByIp[host.lowercase()]
                        if (mappedLocalPort != null) {
                            peerClient.getInfo(
                                targetHost = EasyTierNoTunConfigBuilder.DEFAULT_BIND_HOST,
                                agentPort = mappedLocalPort,
                                agentAuthKey = key,
                                timeoutOverrideSeconds = DirectP2PPeerDiscovery.DEFAULT_PROBE_TIMEOUT_SECONDS,
                            )
                        } else {
                            peerClient.getInfo(
                                targetHost = host,
                                agentPort = port,
                                agentAuthKey = key,
                                timeoutOverrideSeconds = DirectP2PPeerDiscovery.DEFAULT_PROBE_TIMEOUT_SECONDS,
                            )
                        }
                    },
                    deviceAliases = _uiState.value.settings.deviceAliases,
                    localDeviceKey = _uiState.value.localDeviceKey,
                    localVirtualIpv4 = _uiState.value.effectiveLocalVirtualIpv4,
                    localHostName = _uiState.value.localNetworkInfo.hostName,
                    agentPort = agentPort,
                    usingPublicRelay = usingPublicRelay,
                )
            }

            val updatedCache = result.updatedCache.takeIf { it.isNotEmpty() }
            val currentSettings = _uiState.value.settings
            val nextSettings = if (currentSettings.directP2PCachedDevices != updatedCache) {
                currentSettings.copy(directP2PCachedDevices = updatedCache).also {
                    persistSettingsQuietly(it)
                }
            } else {
                currentSettings
            }

            val existingLanByKey = _uiState.value.directP2PDevices
                .mapNotNull { dev -> dev.lanIpv4?.takeIf { it.isNotBlank() }?.let { dev.deviceKey.lowercase() to it } }
                .toMap()
            val mergedDevices = result.devices.map { dev ->
                if (dev.lanIpv4.isNullOrBlank()) {
                    val knownLan = existingLanByKey[dev.deviceKey.lowercase()]
                    if (knownLan != null) dev.copy(lanIpv4 = knownLan) else dev
                } else {
                    dev
                }
            }

            _uiState.update {
                it.copy(
                    settings = nextSettings,
                    directP2PDevices = mergedDevices,
                )
            }
            rebuildUnifiedDevices()

            if (!silent) {
                showBanner(
                    "P2P 设备探测完成：${result.onlineDeviceCount} 台在线 / ${result.offlineCachedCount} 台离线缓存。",
                    if (result.onlineDeviceCount > 0) RDBadgeTone.READY else RDBadgeTone.NEUTRAL,
                )
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            if (!silent) {
                showBanner("P2P 设备探测失败：${e.message ?: "网络异常"}", RDBadgeTone.WARNING)
            }
        } finally {
            _uiState.update { it.copy(isDiscoveringDirectP2P = false) }
        }
    }

    private fun extractTcpAgentForwardPortMap(
        config: EasyTierNoTunConfig?,
        agentPort: Int,
    ): Map<String, Int> {
        if (config == null) return emptyMap()
        val map = LinkedHashMap<String, Int>()
        for (rule in config.portForwards) {
            if (rule.proto != EasyTierPortForwardProto.TCP) continue
            val dstColon = rule.dstAddr.lastIndexOf(':')
            val bindColon = rule.bindAddr.lastIndexOf(':')
            if (dstColon <= 0 || bindColon <= 0) continue
            val dstIp = rule.dstAddr.substring(0, dstColon).trim('[', ']').lowercase()
            val dstPort = rule.dstAddr.substring(dstColon + 1).toIntOrNull() ?: continue
            val bindPort = rule.bindAddr.substring(bindColon + 1).toIntOrNull() ?: continue
            if (dstPort == agentPort && dstIp.isNotEmpty() && !map.containsKey(dstIp)) {
                map[dstIp] = bindPort
            }
        }
        return map
    }

    // MARK: - Helpers

    fun copyToClipboard(text: String) {
        val cm = app.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager ?: return
        cm.setPrimaryClip(ClipData.newPlainText("RemoteDesk", text))
    }

    private fun persistSettingsQuietly(settings: AppSettings) {
        try {
            settingsStore.save(settings)
        } catch (_: Exception) {
        }
    }

    private fun makeGameStreamClient(): GameStreamClient {
        val id = cachedIdentity ?: GameStreamIdentity.loadOrCreate(app).also { cachedIdentity = it }
        return GameStreamClient(identity = id)
    }

    private fun isPrivateMeshIp(host: String): Boolean {
        val parts = host.split('.').mapNotNull { it.toIntOrNull() }
        if (parts.size != 4) return false
        return parts[0] == 10 || (parts[0] == 100 && parts[1] in 64..127)
    }

    private fun queryLocalNetworkInfo(): LocalNetworkInfo {
        val v4 = mutableListOf<String>()
        val v6 = mutableListOf<String>()
        try {
            val interfaces = NetworkInterface.getNetworkInterfaces()
            while (interfaces != null && interfaces.hasMoreElements()) {
                val nif = interfaces.nextElement()
                if (!nif.isUp || nif.isLoopback) continue
                val addrs = nif.inetAddresses
                while (addrs.hasMoreElements()) {
                    val addr = addrs.nextElement()
                    if (addr.isLoopbackAddress || addr.isLinkLocalAddress) continue
                    val hostAddr = addr.hostAddress?.substringBefore('%') ?: continue
                    if (addr is Inet4Address) {
                        if (!hostAddr.startsWith("169.254.") && hostAddr !in v4) {
                            v4.add(hostAddr)
                        }
                    } else if (addr is Inet6Address) {
                        if (!hostAddr.startsWith("fe80", ignoreCase = true) && hostAddr !in v6) {
                            v6.add(hostAddr)
                        }
                    }
                }
            }
        } catch (_: Exception) {
        }
        val modelName = Build.MODEL?.trim().takeIf { !it.isNullOrEmpty() } ?: "Android"
        return LocalNetworkInfo(
            hostName = modelName,
            ipv4Addresses = v4,
            ipv6Addresses = v6,
        )
    }

    private data class BadgeResolution(
        val text: String,
        val tone: RDBadgeTone,
        val isBusy: Boolean,
        val busyDetail: String?,
    )

    companion object {
        private val ANSI_ESCAPE_REGEX = Regex("\\u001B\\[[0-9;?]*[ -/]*[@-~]")
        private const val PREFS_NAME = "remotedesk_ui_prefs"
        private const val KEY_STABLE_DEVICE_KEY = "stable_local_device_key"
        private const val KEY_THEME_MODE = "theme_mode"
        private const val KEY_TOUCH_MODE = "default_touch_mode"
        private const val KEY_HUD_VISIBLE = "hud_visible_by_default"
        private const val KEY_PREFER_LANDSCAPE = "prefer_landscape_session"
        private const val KEY_TRACKPAD_SENSITIVITY = "trackpad_sensitivity"
        private const val KEY_CAPSULE_DOCK_STATE = "capsule_dock_state"

        private fun parseOsBadge(osVersion: String?): String? {
            val raw = osVersion?.trim()?.takeIf { it.isNotEmpty() } ?: return null
            val lower = raw.lowercase()
            return when {
                lower.contains("windows") || lower.contains("win32") -> "Windows"
                lower.contains("darwin") || lower.contains("macos") || lower.contains("os x") -> "macOS"
                lower.contains("android") -> "Android"
                lower.contains("ios") || lower.contains("ipados") -> "iOS"
                lower.contains("ubuntu") || lower.contains("linux") || lower.contains("debian") -> "Linux"
                else -> raw.take(12)
            }
        }

        private fun resolveDirectP2PDeviceBadge(device: DirectP2PDiscoveredDevice): BadgeResolution {
            if (device.isBeingControlled) {
                val byName = device.controlledByName ?: "其他设备"
                return BadgeResolution("被远控中", RDBadgeTone.WARNING, true, "正被「$byName」远控")
            }
            if (device.isControllingOther) {
                return BadgeResolution("正在远控", RDBadgeTone.PURPLE, true, "正在远控其他设备")
            }
            if (!device.isOnline) {
                return BadgeResolution("离线", RDBadgeTone.NEUTRAL, false, null)
            }
            if (device.isPublicRelay) {
                return BadgeResolution("公共中继 · 带宽受限", RDBadgeTone.WARNING, false, null)
            }
            if (device.connectionType == EasyTierPeerHelpers.CONNECTION_TYPE_P2P) {
                return BadgeResolution("直连 P2P", RDBadgeTone.READY, false, null)
            }
            if (DirectP2PPeerDiscovery.isRelayConnection(device.connectionType)) {
                return BadgeResolution("中继 Relay", RDBadgeTone.WARNING, false, null)
            }
            return BadgeResolution(
                text = if (device.sunshineReady) "P2P 就绪" else "在线",
                tone = if (device.sunshineReady) RDBadgeTone.READY else RDBadgeTone.ACCENT,
                isBusy = false,
                busyDetail = null,
            )
        }

        private fun resolveCloudDeviceBadge(
            synced: SyncedDeviceInfo,
            peers: List<EasyTierPeerInfo>,
            lockStatus: DeviceLockStatus,
            isControlledByMe: Boolean,
        ): BadgeResolution {
            if (lockStatus == DeviceLockStatus.BEING_CONTROLLED && !isControlledByMe) {
                val byName = synced.controlledByDeviceName ?: "其他设备"
                return BadgeResolution("被远控中", RDBadgeTone.WARNING, true, "正被「$byName」远控")
            }
            if (lockStatus == DeviceLockStatus.CONTROLLING) {
                val target = synced.controllingTargetDeviceName ?: "其他设备"
                return BadgeResolution("正在远控", RDBadgeTone.PURPLE, true, "正在远控「$target」")
            }
            if (!synced.isOnline) {
                return BadgeResolution("离线", RDBadgeTone.NEUTRAL, false, null)
            }
            val peer = peers.firstOrNull {
                !it.isSelf && it.virtualIpv4.equals(synced.virtualIpv4, ignoreCase = true)
            }
            if (peer != null) {
                if (peer.connectionType == EasyTierPeerHelpers.CONNECTION_TYPE_P2P) {
                    return BadgeResolution("直连 P2P", RDBadgeTone.READY, false, null)
                }
                if (peer.connectionType == EasyTierPeerHelpers.CONNECTION_TYPE_RELAY) {
                    return BadgeResolution("中继 Relay", RDBadgeTone.WARNING, false, null)
                }
            }
            return BadgeResolution(
                text = if (synced.sunshineReady) "在线就绪" else "在线",
                tone = if (synced.sunshineReady) RDBadgeTone.READY else RDBadgeTone.ACCENT,
                isBusy = false,
                busyDetail = null,
            )
        }
    }
}
