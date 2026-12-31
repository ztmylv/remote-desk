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
import com.remotedesk.android.models.EasyTierConfig
import com.remotedesk.android.models.EasyTierPeerHelpers
import com.remotedesk.android.models.EasyTierPeerInfo
import com.remotedesk.android.models.EasyTierRouteMode
import com.remotedesk.android.models.HardwareMetricsSnapshot
import com.remotedesk.android.models.LiteConsoleErrorCodes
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
import com.remotedesk.android.network.EasyTierFfiBridge
import com.remotedesk.android.network.EasyTierNoTunConfig
import com.remotedesk.android.network.EasyTierNoTunConfigBuilder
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

enum class ProcessSortOrder(val label: String) {
    CPU("CPU"),
    MEMORY("内存"),
    NAME("名称"),
}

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
            return when (processSortBy) {
                ProcessSortOrder.CPU -> base.sortedWith(
                    compareByDescending<RemoteProcessInfo> { it.cpuPercent }
                        .thenByDescending { it.memoryMb },
                )
                ProcessSortOrder.MEMORY -> base.sortedWith(
                    compareByDescending<RemoteProcessInfo> { it.memoryMb }
                        .thenByDescending { it.cpuPercent },
                )
                ProcessSortOrder.NAME -> base.sortedWith(
                    compareBy(String.CASE_INSENSITIVE_ORDER) { it.name },
                )
            }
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
    val syncedDevice: SyncedDeviceInfo?,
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
    val liteConsole: LiteConsoleUiState = LiteConsoleUiState(),
    val quickSend: QuickSendUiState = QuickSendUiState(),
) {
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
                easyTierRouteMode = et.routeMode,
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
                delay(25_000L)
            }
        }
    }

    suspend fun refreshAllRuntimeState(includeCloudSync: Boolean) {
        val netInfo = withContext(Dispatchers.IO) { queryLocalNetworkInfo() }
        _uiState.update { it.copy(localNetworkInfo = netInfo) }
        refreshCapabilities()
        if (includeCloudSync && _uiState.value.isLoggedIn) {
            performCloudCheckin(silent = true)
        }
        ensureEasyTierStartedIfConfigured()
        refreshEasyTierStatus()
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
        val previousMode = state.settings.easyTier?.routeMode ?: EasyTierRouteMode.AUTO_DIRECT
        if (previousMode == mode) {
            if (state.easyTierRouteMode != mode) {
                _uiState.update { it.copy(easyTierRouteMode = mode) }
            }
            return
        }

        val currentEt = state.settings.easyTier ?: EasyTierConfig()
        val updatedEt = currentEt.copy(routeMode = mode)
        val updatedSettings = state.settings.copy(easyTier = updatedEt)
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
                val et = refreshedState.settings.easyTier
                val rawTargetIp = activeTunnelTargetIp
                    ?: refreshedState.remoteSyncedDevices.firstOrNull { it.isOnline && it.virtualIpv4.isNotEmpty() }?.virtualIpv4
                val targetIp = rawTargetIp?.let { EasyTierPeerHelpers.stripCidrSuffix(it).trim() }?.ifEmpty { null }
                withContext(Dispatchers.IO) {
                    val mesh = refreshedState.settings.account?.meshConfig
                    if (mesh != null) {
                        easyTierBridge.reconfigure(
                            targetVirtualIp = targetIp,
                            sunshinePort = activeTunnelSunshinePort,
                            agentPort = activeTunnelAgentPort,
                            meshConfig = mesh,
                            assignedVirtualIp = refreshedState.settings.account?.assignedVirtualIpv4,
                            hostname = refreshedState.localDisplayName,
                            routeMode = mode,
                        )
                    } else if (et != null && et.networkName.isNotEmpty() && et.networkSecret.isNotEmpty()) {
                        val noTunCfg = buildNoTunConfig(
                            config = et,
                            targetVirtualIp = targetIp,
                            sunshinePort = activeTunnelSunshinePort,
                            agentPort = activeTunnelAgentPort,
                        )
                        easyTierBridge.start(noTunCfg)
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
                    if (hasRemotePeer) break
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
        val cloudVirtualIps = HashSet<String>()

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
                cloudVirtualIps.add(synced.virtualIpv4.lowercase())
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
                    syncedDevice = synced,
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

        for (profile in state.settings.devices) {
            if (cloudVirtualIps.contains(profile.hostAddress.lowercase()) &&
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
                    syncedDevice = null,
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
        if (item.isCloudSynced || item.manualProfile == null) {
            showBanner("云同步设备请使用「重命名」，地址由同步服务器自动维护。", RDBadgeTone.NEUTRAL)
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
        val targetVirtualIp: String?,
        val sunshinePort: Int,
        val agentPort: Int,
        val peerInfo: AgentPeerInfoDto?,
    )

    private fun hasEasyTierNetworkCredentials(state: MobileAppUiState): Boolean {
        val mesh = state.settings.account?.meshConfig
        if (mesh != null && mesh.networkName.trim().isNotEmpty() && mesh.networkSecret.trim().isNotEmpty()) {
            return true
        }
        val et = state.settings.easyTier
        return et != null && et.networkName.trim().isNotEmpty() && et.networkSecret.trim().isNotEmpty()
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
            val authKey = state.settings.account?.meshConfig?.agentAuthKey?.trim().orEmpty()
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

                    if (peerContext != null) {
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
                if (dev.isCloudSynced) {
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
                val mesh = state.settings.account?.meshConfig
                if (dev.isCloudSynced && synced != null && mesh != null && mesh.agentAuthKey.isNotEmpty()) {
                    val port = route?.agentPort ?: if (synced.agentPort > 0) synced.agentPort else AgentIpcConstants.DEFAULT_AGENT_PORT
                    val result = withContext(Dispatchers.IO) {
                        autoPairOrchestrator.nativeAutoPair(
                            gsClient = gsClient,
                            targetHost = host,
                            agentPort = port,
                            agentAuthKey = mesh.agentAuthKey,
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
            val config = state.settings.easyTier
            if (config == null || config.networkName.isEmpty() || config.networkSecret.isEmpty()) {
                if (!silent) {
                    showBanner("请先登录同步账号或展开填写手动组网参数。", RDBadgeTone.WARNING)
                }
                return@withLock false
            }

            try {
                val rawTargetIp = activeTunnelTargetIp
                    ?: state.remoteSyncedDevices.firstOrNull { it.isOnline && it.virtualIpv4.isNotEmpty() }?.virtualIpv4
                val targetIp = rawTargetIp?.let { EasyTierPeerHelpers.stripCidrSuffix(it).trim() }?.ifEmpty { null }
                val noTunCfg = buildNoTunConfig(
                    config = config,
                    targetVirtualIp = targetIp,
                    sunshinePort = activeTunnelSunshinePort,
                    agentPort = activeTunnelAgentPort,
                )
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
            val validMesh = state.settings.account?.meshConfig?.takeIf {
                it.networkName.trim().isNotEmpty() && it.networkSecret.trim().isNotEmpty()
            }
            val validManualConfig = state.settings.easyTier?.takeIf {
                it.networkName.trim().isNotEmpty() && it.networkSecret.trim().isNotEmpty()
            }

            if (validMesh == null && validManualConfig == null) {
                return@withLock "尚未配置 EasyTier 组网参数，请先登录同步账号或手动填写组网信息。"
            }

            val routeMode = state.settings.easyTier?.routeMode ?: state.easyTierRouteMode
            val activeCfg = easyTierBridge.currentConfig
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
                routeModeMismatch ||
                !activeTunnelTargetIp.equals(cleanTargetIp, ignoreCase = true) ||
                activeTunnelSunshinePort != sunshinePort ||
                activeTunnelAgentPort != agentPort

            if (needsReconfigure) {
                try {
                    withContext(Dispatchers.IO) {
                        if (validMesh != null) {
                            easyTierBridge.reconfigure(
                                targetVirtualIp = cleanTargetIp,
                                sunshinePort = sunshinePort,
                                agentPort = agentPort,
                                meshConfig = validMesh,
                                assignedVirtualIp = state.settings.account?.assignedVirtualIpv4,
                                hostname = state.localDisplayName,
                                routeMode = routeMode,
                                forceRestart = forceRestart,
                            )
                        } else if (validManualConfig != null) {
                            val noTunCfg = buildNoTunConfig(
                                config = validManualConfig,
                                targetVirtualIp = cleanTargetIp,
                                sunshinePort = sunshinePort,
                                agentPort = agentPort,
                            )
                            easyTierBridge.start(noTunCfg)
                        }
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
        val authKey = _uiState.value.settings.account?.meshConfig?.agentAuthKey?.trim().orEmpty()
        if (!device.isCloudSynced || authKey.isEmpty()) {
            showBanner("轻控制台需要已登录同步账号并连接云同步设备。", RDBadgeTone.WARNING)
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
        val authKey = state.settings.account?.meshConfig?.agentAuthKey?.trim().orEmpty()
        if (!device.isCloudSynced || authKey.isEmpty()) {
            _uiState.update { s ->
                s.copy(quickSend = s.quickSend.copy(errorMessage = "请先登录同步账号，再向在线云端电脑快传。"))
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
