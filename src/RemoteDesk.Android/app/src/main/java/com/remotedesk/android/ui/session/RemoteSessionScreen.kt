package com.remotedesk.android.ui.session

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.os.SystemClock
import android.view.KeyEvent
import android.view.Surface
import androidx.activity.compose.BackHandler
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.displayCutout
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.union
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.ChevronLeft
import androidx.compose.material.icons.rounded.ChevronRight
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.ContentPaste
import androidx.compose.material.icons.rounded.ContentPasteGo
import androidx.compose.material.icons.rounded.ExpandLess
import androidx.compose.material.icons.rounded.ExpandMore
import androidx.compose.material.icons.rounded.FiberManualRecord
import androidx.compose.material.icons.rounded.GppBad
import androidx.compose.material.icons.rounded.HelpOutline
import androidx.compose.material.icons.rounded.Keyboard
import androidx.compose.material.icons.rounded.KeyboardCommandKey
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material.icons.rounded.Mouse
import androidx.compose.material.icons.rounded.PhotoCamera
import androidx.compose.material.icons.rounded.PowerSettingsNew
import androidx.compose.material.icons.rounded.Replay
import androidx.compose.material.icons.rounded.RestartAlt
import androidx.compose.material.icons.rounded.Schedule
import androidx.compose.material.icons.rounded.ScreenRotation
import androidx.compose.material.icons.rounded.Speed
import androidx.compose.material.icons.rounded.StopCircle
import androidx.compose.material.icons.rounded.SystemUpdate
import androidx.compose.material.icons.rounded.Terminal
import androidx.compose.material.icons.rounded.Timer
import androidx.compose.material.icons.rounded.TouchApp
import androidx.compose.material.icons.rounded.Tune
import androidx.compose.material.icons.rounded.Visibility
import androidx.compose.material.icons.rounded.VisibilityOff
import androidx.compose.material.icons.rounded.VolumeOff
import androidx.compose.material.icons.rounded.VolumeUp
import androidx.compose.material.icons.rounded.Warning
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.pointer.positionChange
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.remotedesk.android.gamestream.AutoPairOrchestrator
import com.remotedesk.android.gamestream.GameStreamClient
import com.remotedesk.android.gamestream.GameStreamIdentity
import com.remotedesk.android.gamestream.GameStreamLaunchResult
import com.remotedesk.android.models.AgentClipboardSetRequestDto
import com.remotedesk.android.models.PrivacyBackdropMode
import com.remotedesk.android.models.PrivacyBackgroundConstants
import com.remotedesk.android.models.PrivacySecurityUpdateRequestDto
import com.remotedesk.android.models.PrivacyThemeIds
import com.remotedesk.android.models.PrivacyThemeUpdateRequestDto
import com.remotedesk.android.models.RecorderConstants
import com.remotedesk.android.models.RecorderEvent
import com.remotedesk.android.models.ReplaySettingsPolicy
import com.remotedesk.android.models.StreamMetrics
import com.remotedesk.android.models.StreamOptions
import com.remotedesk.android.models.StreamQualityPreset
import com.remotedesk.android.models.VideoCodecPreference
import com.remotedesk.android.network.AgentEventStreamItem
import com.remotedesk.android.network.AgentPeerClient
import com.remotedesk.android.network.SyncApiClient
import com.remotedesk.android.policies.AndroidKeyMapper
import com.remotedesk.android.policies.AndroidStickyModifiers
import com.remotedesk.android.policies.CapsuleDockState
import com.remotedesk.android.policies.CapsuleEdge
import com.remotedesk.android.policies.CapsuleSafeInsets
import com.remotedesk.android.policies.CapsuleVisualState
import com.remotedesk.android.policies.ExpandedPanelLayoutMode
import com.remotedesk.android.policies.MobileCapsuleLayoutPolicy
import com.remotedesk.android.policies.MobileKeyDescriptor
import com.remotedesk.android.policies.MobileKeyboardPanelPolicy
import com.remotedesk.android.policies.MobileKeyboardTab
import com.remotedesk.android.policies.Privacy2ThemeCatalog
import com.remotedesk.android.policies.PrivacyAlertSeverity
import com.remotedesk.android.policies.PrivacyEventSessionGuard
import com.remotedesk.android.policies.PrivacyIntrusionAlert
import com.remotedesk.android.policies.RtspUrlRewriter
import com.remotedesk.android.policies.StreamViewportMapper
import com.remotedesk.android.security.CryptoHexHelpers
import com.remotedesk.android.storage.MediaExportStore
import com.remotedesk.android.streaming.StreamSessionManager
import com.remotedesk.android.ui.theme.RDCapsuleButton
import com.remotedesk.android.ui.theme.RDCapsuleTone
import com.remotedesk.android.ui.viewmodel.ActiveMobileSessionLaunch
import com.remotedesk.android.ui.viewmodel.AndroidTouchMode as VmTouchMode
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.util.UUID
import kotlin.math.hypot
import kotlin.math.roundToInt

enum class SessionSheetKind {
    QUALITY,
    CLIPBOARD,
    PRIVACY,
    HELP,
}

data class PendingPowerAction(
    val action: String,
    val label: String,
)

data class RemoteSessionUiState(
    val currentOptions: StreamOptions,
    val draftOptions: StreamOptions,
    val codecCapabilityHint: String,
    val touchMode: VmTouchMode,
    val trackpadSensitivity: Float,
    val stickyModifiers: AndroidStickyModifiers = AndroidStickyModifiers(),
    val isImeKeyboardActive: Boolean = false,
    val isHotkeyStripVisible: Boolean = false,
    val activeKeyboardTab: MobileKeyboardTab = MobileKeyboardTab.COMBOS,
    val currentZoomScale: Float = 1.0f,
    val isMuted: Boolean = false,
    val isHudVisible: Boolean,
    val autoMatchResolution: Boolean,
    val clipboardSyncEnabled: Boolean,
    val privacyEnabled: Boolean? = null,
    val privacyBusy: Boolean = false,
    val privacyMessage: String? = null,
    val activeIntrusionAlert: PrivacyIntrusionAlert? = null,
    val recentIntrusionAlerts: List<PrivacyIntrusionAlert> = emptyList(),
    val sseConnected: Boolean = false,
    val sseSupported: Boolean = true,
    val privacyThemeSupported: Boolean = true,
    val privacyThemeLoading: Boolean = false,
    val privacyThemeSaving: Boolean = false,
    val privacyThemeStatusMessage: String? = null,
    val privacyBackdropMode: PrivacyBackdropMode = PrivacyBackdropMode.SolidBlack,
    val privacyHasCustomMedia: Boolean = false,
    val privacyThemeId: String = PrivacyThemeIds.CLOCK_BADGE,
    val privacyThemeTitleDraft: String = "",
    val privacyThemeSubtitleDraft: String = "",
    val privacyThemeSubModeDraft: String = "",
    val privacyCountdownMinutesDraft: Int = PrivacyBackgroundConstants.DEFAULT_COUNTDOWN_MINUTES,
    val privacySecuritySupported: Boolean = true,
    val privacySecuritySaving: Boolean = false,
    val privacyAutoLockOnForceDismiss: Boolean = false,
    val privacyIntrusionAlertEnabled: Boolean = true,
    val replayBufferEnabled: Boolean = ReplaySettingsPolicy.DEFAULT_ENABLED,
    val replayDurationSeconds: Int = ReplaySettingsPolicy.DEFAULT_DURATION_SECONDS,
    val replayMaxMemoryMb: Int = ReplaySettingsPolicy.DEFAULT_MAX_MEMORY_MB,
    val replayBufferedMs: Long = 0L,
    val isRecording: Boolean = false,
    val recordingDurationMs: Long = 0L,
    val isRecordingStopping: Boolean = false,
    val isReplayExporting: Boolean = false,
    val isScreenshotExporting: Boolean = false,
    val activeSheet: SessionSheetKind? = null,
    val pendingPowerAction: PendingPowerAction? = null,
    val statusDotColor: Color = Color(0xFFFF9F0A),
    val showStatusCard: Boolean = true,
    val statusCardTitle: String = "正在初始化原生串流引擎…",
    val statusCardDetail: String = "",
    val statusCardShowRetry: Boolean = false,
    val toastMessage: String? = null,
    val latestMetrics: StreamMetrics = StreamMetrics(),
    val activeSession: StreamSessionManager? = null,
) {
    val qualitySummaryLabel: String
        get() {
            val resTag = when (currentOptions.width to currentOptions.height) {
                3840 to 2160 -> "4K"
                2560 to 1440 -> "2K"
                2560 to 1600 -> "2.5K"
                1920 to 1080 -> "1080p"
                1280 to 720 -> "720p"
                else -> "${currentOptions.width}×${currentOptions.height}"
            }
            return "$resTag ${currentOptions.fps}"
        }
}

class RemoteSessionController(
    private val appContext: Context,
    val launch: ActiveMobileSessionLaunch,
    initialTouchMode: VmTouchMode,
    trackpadSensitivity: Float,
    initialHudVisible: Boolean,
    autoMatchResolution: Boolean,
    autoSyncClipboard: Boolean,
    initialReplayEnabled: Boolean = ReplaySettingsPolicy.DEFAULT_ENABLED,
    initialReplayDurationSeconds: Int = ReplaySettingsPolicy.DEFAULT_DURATION_SECONDS,
    initialReplayMaxMemoryMb: Int = ReplaySettingsPolicy.DEFAULT_MAX_MEMORY_MB,
    private val onStreamOptionsChanged: (StreamOptions) -> Unit,
    private val onSessionPrefsChanged: (Boolean, Boolean) -> Unit,
    private val onReplayPrefsChanged: (Boolean, Int, Int) -> Unit = { _, _, _ -> },
    private val onRequestDismiss: () -> Unit,
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val clipboardManager = appContext.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
    private val sessionId = UUID.randomUUID().toString().replace("-", "").lowercase()
    private val privacyEventGuard = PrivacyEventSessionGuard(
        expectedDeviceKey = launch.lockContext?.targetDeviceKey,
    )

    private val peerClient: AgentPeerClient? = if (launch.peerContext != null) AgentPeerClient() else null
    private val syncApiClient: SyncApiClient? = if (
        launch.lockContext != null &&
        !launch.lockContext.syncServerUrl.isNullOrEmpty() &&
        !launch.lockContext.syncSessionToken.isNullOrEmpty() &&
        !launch.lockContext.targetDeviceKey.isNullOrEmpty()
    ) {
        SyncApiClient()
    } else {
        null
    }

    private var identity: GameStreamIdentity? = null
    private var gsClient: GameStreamClient? = null

    private val initialOptions = StreamOptions.normalize(launch.device.stream)
    private val capabilityProbe = StreamSessionManager()

    private val _uiState = MutableStateFlow(
        RemoteSessionUiState(
            currentOptions = initialOptions,
            draftOptions = initialOptions,
            codecCapabilityHint = StreamViewportMapper.formatCapabilitySummary(capabilityProbe.querySupportedCodecs()),
            touchMode = initialTouchMode,
            trackpadSensitivity = trackpadSensitivity,
            isHudVisible = initialHudVisible,
            autoMatchResolution = autoMatchResolution,
            clipboardSyncEnabled = autoSyncClipboard,
            replayBufferEnabled = initialReplayEnabled,
            replayDurationSeconds = ReplaySettingsPolicy.normalizeDurationSeconds(initialReplayDurationSeconds),
            replayMaxMemoryMb = ReplaySettingsPolicy.normalizeMaxMemoryMb(initialReplayMaxMemoryMb),
        ),
    )
    val uiState: StateFlow<RemoteSessionUiState> = _uiState.asStateFlow()

    val hasPeerChannel: Boolean get() = launch.peerContext != null
    val linkHint: String get() = launch.linkHint.ifEmpty { "直连" }

    var hostView: RemoteStreamHostView? = null
    private var currentSurface: Surface? = null
    private var surfaceDeferred = CompletableDeferred<Surface>()

    private var connectionGeneration = 0
    private var connectJob: Job? = null
    private var connectWatchdogJob: Job? = null
    private var firstFrameWatchdogJob: Job? = null
    private var heartbeatJob: Job? = null
    private var clipboardJob: Job? = null
    private var sseEventsJob: Job? = null
    private var alertDismissJob: Job? = null
    private var recordingTimerJob: Job? = null
    private var privacyWrite: Job? = null
    private var needsPrivacyCleanup = false
    private var toastJob: Job? = null

    private var pendingReplayPath: String? = null
    private var pendingRecordingPath: String? = null
    private var pendingScreenshotPath: String? = null
    private var recordingStartedElapsedMs: Long = 0L

    private var isClosing = false
    private var displayOverrideApplied = false
    private var displayApplyAttempted = false
    private var launchedRemoteStream = false
    private var firstFrameReceived = false
    private var syncLockAcquired = false
    private var peerChannelReachable = true
    private var currentConnectStage = "初始化原生串流引擎"
    private var peerLockAcquired = false
    private var lastClipboardSha256: String? = null
    private var lastLocalClipboardText: String? = null

    fun onSurfaceReady(surface: Surface) {
        currentSurface = surface
        if (!surfaceDeferred.isCompleted) {
            surfaceDeferred.complete(surface)
        }
    }

    fun onSurfaceSizeChanged(width: Int, height: Int) {
        _uiState.value.activeSession?.resize(width, height)
    }

    fun onSurfaceDestroyed() {
        hostView?.cancelActiveInteraction()
        currentSurface = null
        surfaceDeferred = CompletableDeferred()
    }

    fun cancelActiveTouchInteraction() {
        hostView?.cancelActiveInteraction()
    }

    fun start() {
        lastLocalClipboardText = readLocalClipboardText()
        scope.launch(Dispatchers.IO) {
            MediaExportStore.cleanupStaleTempCaptures(appContext)
        }
        if (hasPeerChannel && _uiState.value.clipboardSyncEnabled) {
            startClipboardPolling()
        }
        startOrReconnect(cancelExisting = false)
    }

    fun startOrReconnect(cancelExisting: Boolean) {
        connectionGeneration += 1
        val gen = connectionGeneration
        privacyEventGuard.onSessionGenerationStarted(gen)
        sseEventsJob?.cancel()
        sseEventsJob = null
        alertDismissJob?.cancel()
        alertDismissJob = null
        recordingTimerJob?.cancel()
        recordingTimerJob = null
        _uiState.update {
            it.copy(
                privacyEnabled = null,
                privacyBusy = false,
                privacyMessage = null,
                activeIntrusionAlert = null,
                sseConnected = false,
                isRecording = false,
                recordingDurationMs = 0L,
                isRecordingStopping = false,
                isReplayExporting = false,
                isScreenshotExporting = false,
                replayBufferedMs = 0L,
            )
        }
        connectJob?.cancel()
        cancelWatchdogs()
        firstFrameReceived = false
        launchedRemoteStream = false
        resetStickyModifiers()

        val old = _uiState.value.activeSession
        if (old != null) {
            hostView?.cancelActiveInteraction()
            _uiState.update { it.copy(activeSession = null) }
            hostView?.session = null
            scope.launch(Dispatchers.IO) { old.stop() }
        }

        connectJob = scope.launch {
            runConnectFlow(generation = gen, cancelExisting = cancelExisting)
        }
    }

    fun cancelAndDisconnect() {
        cancelWatchdogs()
        connectJob?.cancel()
        cleanupAndClose()
        onRequestDismiss()
    }

    fun cleanupAndClose() {
        if (isClosing) return
        isClosing = true
        connectJob?.cancel()
        cancelWatchdogs()
        clipboardJob?.cancel()
        heartbeatJob?.cancel()
        sseEventsJob?.cancel()
        sseEventsJob = null
        alertDismissJob?.cancel()
        alertDismissJob = null
        recordingTimerJob?.cancel()
        recordingTimerJob = null
        toastJob?.cancel()

        hostView?.cancelActiveInteraction()
        resetStickyModifiers()
        val wasRecording = _uiState.value.isRecording || _uiState.value.isRecordingStopping
        val sess = _uiState.value.activeSession
        _uiState.update { it.copy(activeSession = null, sseConnected = false, isRecording = false) }
        hostView?.session = null

        val pCtx = launch.peerContext
        val pClient = peerClient
        val lCtx = launch.lockContext
        val sClient = syncApiClient
        val gClient = gsClient
        val host = launch.targetHost
        val sid = sessionId
        val restoreNeeded = pCtx != null && (displayOverrideApplied || displayApplyAttempted || _uiState.value.autoMatchResolution)
        val disablePrivacy = needsPrivacyCleanup
        val pendingWrite = privacyWrite
        val hadSync = syncLockAcquired
        val hadPeer = peerLockAcquired
        val cancelRemote = launchedRemoteStream

        syncLockAcquired = false
        peerLockAcquired = false
        displayOverrideApplied = false
        displayApplyAttempted = false
        launchedRemoteStream = false

        CoroutineScope(Dispatchers.IO).launch {
            sess?.stop()
            if (!wasRecording) {
                sess?.clearRecorderCallback()
            }
            if (cancelRemote && gClient != null) {
                gClient.cancelSession(host)
            }
            pendingWrite?.join()
            if (disablePrivacy && pClient != null && pCtx != null) {
                pClient.setPrivacyScreen(host, pCtx.agentPort, pCtx.agentAuthKey, false)
            }
            if (restoreNeeded && pClient != null && pCtx != null) {
                pClient.restoreDisplayMode(host, pCtx.agentPort, pCtx.agentAuthKey)
            }
            if (hadPeer && pClient != null && pCtx != null) {
                pClient.releaseSession(host, pCtx.agentPort, pCtx.agentAuthKey, sid)
            }
            if (hadSync && sClient != null && lCtx != null && lCtx.syncServerUrl != null && lCtx.syncSessionToken != null) {
                try {
                    sClient.releaseRemoteSession(
                        serverUrl = lCtx.syncServerUrl,
                        sessionToken = lCtx.syncSessionToken,
                        sessionId = sid,
                        controllerDeviceKey = lCtx.localDeviceKey,
                        expectedThumbprint = lCtx.syncServerCertThumbprint,
                    )
                } catch (_: Exception) {
                }
            }
        }
        scope.cancel()
    }

    private suspend fun runConnectFlow(generation: Int, cancelExisting: Boolean) {
        peerChannelReachable = true
        val opts = _uiState.value.currentOptions
        setConnecting(
            "正在初始化原生串流引擎…",
            "目标主机 ${diagnosticRouteSummary()} · ${opts.width}×${opts.height} @ ${opts.fps}fps",
        )
        armConnectWatchdog(generation, timeoutSeconds = 25, phaseLabel = "控制通道握手")

        try {
            val id = identity ?: withContext(Dispatchers.IO) {
                GameStreamIdentity.loadOrCreate(appContext)
            }.also { identity = it }
            val client = gsClient ?: GameStreamClient(identity = id).also { gsClient = it }

            if (!cancelExisting || (!syncLockAcquired && !peerLockAcquired)) {
                setConnecting("正在锁定远控独占会话…", "核验 ${launch.device.name} 当前未被其他设备远控")
                val syncCheck = acquireSyncLock()
                if (!syncCheck.first) {
                    cleanupAfterConnectFailure(cancelRemoteStream = false)
                    setError("该设备当前不可被远控", syncCheck.second ?: "目标设备正处于远控会话中。")
                    return
                }
                val peerCheck = acquirePeerLock()
                if (!peerCheck.first) {
                    cleanupAfterConnectFailure(cancelRemoteStream = false)
                    setError("该设备当前不可被远控", peerCheck.second ?: "目标设备正处于远控会话中。")
                    return
                }
                startSessionHeartbeat()
            }

            if (isStale(generation)) return
            if (cancelExisting) {
                withContext(Dispatchers.IO) { client.cancelSession(launch.targetHost) }
            }
            if (isStale(generation)) return

            val pCtx = launch.peerContext
            val pClient = peerClient
            if (pCtx != null && pClient != null && _uiState.value.autoMatchResolution && peerChannelReachable) {
                displayApplyAttempted = true
                setConnecting("正在匹配远程显示器分辨率…", "${opts.width}×${opts.height} @ ${opts.fps}Hz")
                val disp = withContext(Dispatchers.IO) {
                    pClient.applyDisplayMode(
                        targetHost = launch.targetHost,
                        agentPort = pCtx.agentPort,
                        agentAuthKey = pCtx.agentAuthKey,
                        width = opts.width,
                        height = opts.height,
                        refreshRate = opts.fps,
                        sessionId = sessionId,
                    )
                }
                if (disp.ok && (disp.changed || disp.original != null)) {
                    displayOverrideApplied = true
                }
                if (disp.ok && disp.changed) {
                    disp.message?.takeIf { it.isNotEmpty() }?.let { showToast(it) }
                    delay(350L)
                }
            }

            if (isStale(generation)) return

            setConnecting("正在探测 ${launch.device.name}…", "查询主机信息 (${launch.targetHost}:47984/47989)")
            var serverInfo = withContext(Dispatchers.IO) { client.getServerInfo(launch.targetHost) }
            if (isStale(generation)) return

            if (pCtx == null && !syncLockAcquired && !cancelExisting && serverInfo.currentGameId != 0) {
                cleanupAfterConnectFailure(cancelRemoteStream = false)
                setError("目标设备正被远控", "目标主机当前已存在活跃远控会话。")
                return
            }

            if (serverInfo.currentGameId != 0 && !cancelExisting && (pCtx != null || syncLockAcquired)) {
                setConnecting("正在清理残留串流会话…", "重置 ${launch.device.name} 上次未正常结束的 Sunshine 会话")
                withContext(Dispatchers.IO) { client.cancelSession(launch.targetHost) }
                serverInfo = withContext(Dispatchers.IO) { client.getServerInfo(launch.targetHost) }
            }

            if (isStale(generation)) return

            if (serverInfo.pairStatus == 0) {
                if (pCtx != null && pClient != null) {
                    setConnecting("正在自动完成 ${launch.device.name} 安全配对…", "同账号零 PIN 静默授权中")
                    val orchestrator = AutoPairOrchestrator(pClient)
                    val clientName = launch.lockContext?.localDeviceName ?: "Android"
                    val pairRes = withContext(Dispatchers.IO) {
                        orchestrator.nativeAutoPair(
                            gsClient = client,
                            targetHost = launch.targetHost,
                            agentPort = pCtx.agentPort,
                            agentAuthKey = pCtx.agentAuthKey,
                            clientName = clientName,
                            securityPin = null,
                        )
                    }
                    if (isStale(generation)) return
                    if (!pairRes.isSuccess) {
                        cleanupAfterConnectFailure(cancelRemoteStream = false)
                        setError("自动配对失败", pairRes.message)
                        return
                    }
                    serverInfo = withContext(Dispatchers.IO) { client.getServerInfo(launch.targetHost) }
                } else {
                    cleanupAfterConnectFailure(cancelRemoteStream = false)
                    setError("目标主机尚未配对", "请返回设备列表点击「配对」完成首次 PIN 配对。")
                    return
                }
            }

            if (isStale(generation)) return

            setConnecting("正在获取远程桌面会话…", "读取 Sunshine 应用列表")
            val apps = withContext(Dispatchers.IO) { client.getAppList(launch.targetHost) }
            val targetApp = apps.firstOrNull { it.title.equals(launch.device.streamAppName, ignoreCase = true) }
                ?: apps.firstOrNull { it.title.equals("Desktop", ignoreCase = true) }
                ?: apps.firstOrNull()

            if (targetApp == null) {
                cleanupAfterConnectFailure(cancelRemoteStream = false)
                setError("未找到可串流的应用", "请检查目标电脑 Sunshine 配置，确保包含「Desktop」应用。")
                return
            }

            val shouldResume = (serverInfo.currentGameId == targetApp.id)
            setConnecting(
                if (shouldResume) "正在恢复 ${targetApp.title}" else "正在启动 ${targetApp.title}",
                "${opts.width}×${opts.height} @ ${opts.fps}fps · ${opts.bitrateMbps} Mbps",
            )

            val rawLaunch: GameStreamLaunchResult = withContext(Dispatchers.IO) {
                if (shouldResume) {
                    try {
                        client.launchOrResume(launch.targetHost, targetApp.id, opts.width, opts.height, opts.fps, true)
                    } catch (_: Exception) {
                        client.cancelSession(launch.targetHost)
                        client.launchOrResume(launch.targetHost, targetApp.id, opts.width, opts.height, opts.fps, false)
                    }
                } else {
                    client.launchOrResume(launch.targetHost, targetApp.id, opts.width, opts.height, opts.fps, false)
                }
            }
            launchedRemoteStream = true
            if (isStale(generation)) return

            val effectiveLaunch = if (launch.usingEasyTierTunnel) {
                RtspUrlRewriter.rewriteLaunchResult(rawLaunch, "127.0.0.1")
            } else {
                rawLaunch
            }

            val session = StreamSessionManager()
            val mask = withContext(Dispatchers.IO) { session.querySupportedCodecs() }
            val codecSelection = StreamViewportMapper.resolveEffectiveCodec(opts.codec, mask)
            if (codecSelection.fellBackToH264) {
                showToast("本机不支持所选编码，已自动回退至 H.264")
            }

            attachCallbacks(session, generation)
            _uiState.update { it.copy(activeSession = session) }

            val surface = currentSurface ?: surfaceDeferred.await()
            if (isStale(generation)) return

            val (viewW, viewH) = hostView?.currentSurfaceSize() ?: (1920 to 1080)
            val isRemoteNet = launch.usingEasyTierTunnel || !linkHint.contains("局域网")

            armConnectWatchdog(generation, timeoutSeconds = 25, phaseLabel = "加密媒体通道建立")
            setConnecting("正在建立加密音视频通道…", "握手 RTSP / ENet 媒体传输流 (${diagnosticRouteSummary()})")
            withContext(Dispatchers.IO) {
                session.start(
                    surface = surface,
                    viewportWidth = viewW,
                    viewportHeight = viewH,
                    host = launch.targetHost,
                    serverInfo = serverInfo,
                    launch = effectiveLaunch,
                    options = opts,
                    effectiveCodecNativeId = codecSelection.nativeCodecId,
                    isRemoteNetwork = isRemoteNet,
                )
            }

            if (isStale(generation)) {
                withContext(Dispatchers.IO) { session.stop() }
                return
            }

            session.setAudioMuted(_uiState.value.isMuted)
            session.setSharpening(opts.sharpeningPercent)
            hostView?.session = session
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            if (!isStale(generation)) {
                cleanupAfterConnectFailure(cancelRemoteStream = launchedRemoteStream)
                setError("远控连接失败", e.message ?: "未知错误")
            }
        }
    }

    private fun attachCallbacks(session: StreamSessionManager, generation: Int) {
        session.onStageChanged = { stage, name ->
            scope.launch {
                if (!isStale(generation)) {
                    setConnecting("正在连接 ${launch.device.name}", "握手阶段 $stage：$name")
                }
            }
        }
        session.onConnected = {
            scope.launch {
                if (!isStale(generation)) {
                    connectWatchdogJob?.cancel()
                    connectWatchdogJob = null
                    armFirstFrameWatchdog(generation)
                    _uiState.update {
                        it.copy(statusDotColor = Color(0xFF30D158), showStatusCard = false)
                    }
                    val currentReplayState = _uiState.value
                    scope.launch(Dispatchers.IO) {
                        session.configureReplay(
                            enabled = currentReplayState.replayBufferEnabled,
                            durationSec = currentReplayState.replayDurationSeconds,
                            maxMemoryMb = currentReplayState.replayMaxMemoryMb,
                        )
                    }
                    if (hasPeerChannel) {
                        startPrivacyEventStream(generation)
                    }
                    if (needsPrivacyCleanup || _uiState.value.activeSheet == SessionSheetKind.PRIVACY) {
                        refreshPrivacy()
                    }
                    hostView?.requestFocus()
                    showToast("已连接 · ${_uiState.value.touchMode.displayName}模式 · 拖动悬浮胶囊可切换控制")
                }
            }
        }
        session.onRecorderEvent = { event ->
            handleRecorderEvent(session, event, generation)
        }
        session.onDisconnected = { code, message ->
            scope.launch {
                if (!isStale(generation)) {
                    cleanupAfterConnectFailure(cancelRemoteStream = false)
                    _uiState.update { it.copy(statusDotColor = Color(0xFFFF453A)) }
                    val title = if (code == 0) "远控会话已结束" else "远控连接已断开 ($code)"
                    setError(title, message)
                }
            }
        }
        session.onConnectionQualityChanged = { isPoor ->
            scope.launch {
                if (!isStale(generation)) {
                    _uiState.update {
                        it.copy(statusDotColor = if (isPoor) Color(0xFFFF9F0A) else Color(0xFF30D158))
                    }
                    if (isPoor) {
                        showToast("网络波动较大，建议在「画质」中降低码率")
                    }
                }
            }
        }
        session.onStatsUpdated = { metrics ->
            scope.launch {
                if (!isStale(generation)) {
                    if (!firstFrameReceived && (metrics.renderedFps > 0 || metrics.receivedFps > 0)) {
                        firstFrameReceived = true
                        cancelWatchdogs()
                    }
                    val poor = metrics.rttMs > 120 || metrics.droppedFrames > 20
                    _uiState.update {
                        it.copy(
                            latestMetrics = metrics,
                            statusDotColor = if (poor) Color(0xFFFF9F0A) else Color(0xFF30D158),
                        )
                    }
                }
            }
        }
    }

    private fun diagnosticRouteSummary(): String {
        val vip = launch.targetVirtualIp?.trim().orEmpty()
        return if (launch.usingEasyTierTunnel && vip.isNotEmpty()) {
            "${launch.targetHost} → $vip ($linkHint)"
        } else {
            "${launch.targetHost} ($linkHint)"
        }
    }

    private fun armConnectWatchdog(generation: Int, timeoutSeconds: Int = 25, phaseLabel: String = "加密媒体通道建立") {
        connectWatchdogJob?.cancel()
        connectWatchdogJob = scope.launch {
            delay(timeoutSeconds * 1000L)
            handleWatchdogTimeout(
                generation = generation,
                title = "远控连接超时",
                detail = "$timeoutSeconds 秒内未能完成$phaseLabel（卡在：$currentConnectStage，路径：${diagnosticRouteSummary()}），已自动释放远控锁并清理会话，请重试连接。",
            )
        }
    }

    private fun armFirstFrameWatchdog(generation: Int) {
        firstFrameWatchdogJob?.cancel()
        firstFrameWatchdogJob = scope.launch {
            delay(12_000L)
            handleWatchdogTimeout(
                generation = generation,
                title = "等待首帧画面超时",
                detail = "已握手但 12 秒内未收到视频帧（路径：${diagnosticRouteSummary()}），已自动释放远控锁，请检查 UDP 47998-48010 端口后重试。",
            )
        }
    }

    private fun cancelWatchdogs() {
        connectWatchdogJob?.cancel()
        connectWatchdogJob = null
        firstFrameWatchdogJob?.cancel()
        firstFrameWatchdogJob = null
    }

    private suspend fun handleWatchdogTimeout(generation: Int, title: String, detail: String) {
        if (isStale(generation) || firstFrameReceived) return
        connectionGeneration += 1
        connectJob?.cancel()
        cancelWatchdogs()
        val old = _uiState.value.activeSession
        _uiState.update { it.copy(activeSession = null) }
        hostView?.session = null
        if (old != null) {
            withContext(Dispatchers.IO) { old.stop() }
        }
        cleanupAfterConnectFailure(cancelRemoteStream = launchedRemoteStream)
        setError(title, detail)
    }

    private suspend fun cleanupAfterConnectFailure(cancelRemoteStream: Boolean) {
        cancelWatchdogs()
        heartbeatJob?.cancel()
        sseEventsJob?.cancel()
        sseEventsJob = null
        alertDismissJob?.cancel()
        alertDismissJob = null
        recordingTimerJob?.cancel()
        recordingTimerJob = null
        resetStickyModifiers()
        val old = _uiState.value.activeSession
        _uiState.update {
            it.copy(
                activeSession = null,
                privacyEnabled = null,
                privacyBusy = false,
                privacyMessage = null,
                sseConnected = false,
                isRecording = false,
                recordingDurationMs = 0L,
                isRecordingStopping = false,
                isReplayExporting = false,
                isScreenshotExporting = false,
            )
        }
        hostView?.session = null
        if (old != null) {
            withContext(Dispatchers.IO) { old.stop() }
        }
        if (cancelRemoteStream && gsClient != null) {
            launchedRemoteStream = false
            withContext(Dispatchers.IO) { gsClient?.cancelSession(launch.targetHost) }
        }
        val pCtx = launch.peerContext
        val pClient = peerClient
        if (pCtx != null && pClient != null) {
            privacyWrite?.join()
            if (needsPrivacyCleanup) {
                val result = withContext(Dispatchers.IO) {
                    pClient.setPrivacyScreen(launch.targetHost, pCtx.agentPort, pCtx.agentAuthKey, false)
                }
                needsPrivacyCleanup = !result.ok || result.enabled
            }
            if (displayOverrideApplied || displayApplyAttempted) {
                displayOverrideApplied = false
                displayApplyAttempted = false
                withContext(Dispatchers.IO) {
                    pClient.restoreDisplayMode(launch.targetHost, pCtx.agentPort, pCtx.agentAuthKey)
                }
            }
        }
        releasePeerLock()
        releaseSyncLock()
    }

    private fun isStale(generation: Int): Boolean =
        isClosing || generation != connectionGeneration

    // MARK: - Quick Controls Actions

    fun toggleTouchMode() {
        hostView?.cancelActiveInteraction()
        val next = if (_uiState.value.touchMode == VmTouchMode.DIRECT_TOUCH) VmTouchMode.TRACKPAD else VmTouchMode.DIRECT_TOUCH
        _uiState.update { it.copy(touchMode = next) }
        showToast("已切换至「${next.displayName}」模式")
    }

    fun toggleImeKeyboard() {
        hostView?.cancelActiveInteraction()
        val next = !_uiState.value.isImeKeyboardActive
        if (next) {
            resetStickyModifiers()
        }
        _uiState.update {
            it.copy(
                isImeKeyboardActive = next,
                isHotkeyStripVisible = if (next) false else it.isHotkeyStripVisible,
            )
        }
        hostView?.setImeKeyboardVisible(next)
    }

    fun setImeActiveFromHost(active: Boolean) {
        if (active) {
            resetStickyModifiers()
        }
        _uiState.update {
            it.copy(
                isImeKeyboardActive = active,
                isHotkeyStripVisible = if (active) false else it.isHotkeyStripVisible,
            )
        }
    }

    fun setShortcutPanelVisible(visible: Boolean) {
        if (visible) {
            hostView?.cancelActiveInteraction()
            if (_uiState.value.isImeKeyboardActive) {
                hostView?.setImeKeyboardVisible(false)
            }
            _uiState.update {
                it.copy(
                    isImeKeyboardActive = false,
                    isHotkeyStripVisible = true,
                )
            }
        } else {
            resetStickyModifiers()
            _uiState.update { it.copy(isHotkeyStripVisible = false) }
        }
    }

    fun toggleHotkeyStrip() {
        setShortcutPanelVisible(!_uiState.value.isHotkeyStripVisible)
    }

    fun switchToSystemKeyboard() {
        hostView?.cancelActiveInteraction()
        resetStickyModifiers()
        _uiState.update {
            it.copy(
                isHotkeyStripVisible = false,
                isImeKeyboardActive = true,
            )
        }
        hostView?.setImeKeyboardVisible(true)
    }

    fun selectKeyboardTab(tab: MobileKeyboardTab) {
        _uiState.update { it.copy(activeKeyboardTab = tab) }
    }

    fun toggleStickyCtrl() = _uiState.update {
        it.copy(stickyModifiers = it.stickyModifiers.copy(ctrl = !it.stickyModifiers.ctrl))
    }

    fun toggleStickyAlt() = _uiState.update {
        it.copy(stickyModifiers = it.stickyModifiers.copy(alt = !it.stickyModifiers.alt))
    }

    fun toggleStickyShift() = _uiState.update {
        it.copy(stickyModifiers = it.stickyModifiers.copy(shift = !it.stickyModifiers.shift))
    }

    fun toggleStickyWin() = _uiState.update {
        it.copy(stickyModifiers = it.stickyModifiers.copy(win = !it.stickyModifiers.win))
    }

    fun resetStickyModifiers() {
        val cleared = AndroidKeyMapper.resetStickyModifiers(_uiState.value.stickyModifiers.copy())
        hostView?.stickyModifiers = cleared
        if (_uiState.value.stickyModifiers.hasAny) {
            _uiState.update { it.copy(stickyModifiers = cleared) }
        }
    }

    fun updateStickyModifiers(updated: AndroidStickyModifiers) {
        hostView?.stickyModifiers = updated
        _uiState.update { it.copy(stickyModifiers = updated) }
    }

    fun sendVirtualKey(vkCode: Short, isExtended: Boolean = false) {
        val sticky = _uiState.value.stickyModifiers.copy()
        AndroidKeyMapper.sendVirtualKeyWithStickyModifiers(
            session = _uiState.value.activeSession,
            vkCode = vkCode,
            isExtended = isExtended,
            sticky = sticky,
        )
        hostView?.stickyModifiers = sticky
        _uiState.update { it.copy(stickyModifiers = sticky) }
    }

    fun sendKeyCombo(combo: MobileKeyDescriptor) {
        val sent = AndroidKeyMapper.sendKeyCombo(
            session = _uiState.value.activeSession,
            combo = combo,
        )
        if (_uiState.value.stickyModifiers.hasAny) {
            resetStickyModifiers()
        }
        if (sent) {
            showToast("已发送：${combo.label} (${combo.keycapSubtitle})", durationMs = 1500L)
        }
    }

    fun sendFunctionKey(key: MobileKeyDescriptor) {
        sendVirtualKey(vkCode = key.vkCodeShort, isExtended = key.isExtended)
    }

    fun sendHotkey(id: Int, label: String) {
        _uiState.value.activeSession?.sendHotkey(id)
        showToast("已发送组合键：$label")
    }

    fun toggleMute() {
        val next = !_uiState.value.isMuted
        _uiState.update { it.copy(isMuted = next) }
        _uiState.value.activeSession?.setAudioMuted(next)
        showToast(if (next) "已静音" else "已恢复声音")
    }

    fun toggleHud() {
        _uiState.update { it.copy(isHudVisible = !it.isHudVisible) }
    }

    fun setZoomScale(scale: Float) {
        _uiState.update { it.copy(currentZoomScale = scale) }
    }

    fun openSheet(kind: SessionSheetKind) {
        hostView?.cancelActiveInteraction()
        if (kind == SessionSheetKind.QUALITY) {
            _uiState.update { it.copy(draftOptions = it.currentOptions, activeSheet = kind) }
        } else {
            _uiState.update { it.copy(activeSheet = kind) }
            if (kind == SessionSheetKind.PRIVACY) {
                refreshPrivacy()
                loadPrivacy2Config()
            }
        }
    }

    fun closeSheet() {
        _uiState.update { it.copy(activeSheet = null) }
    }

    fun updateDraftOptions(updated: StreamOptions) {
        _uiState.update { it.copy(draftOptions = updated) }
    }

    fun applyLiveSharpening(percent: Int) {
        val clamped = percent.coerceIn(0, 100)
        _uiState.update {
            it.copy(
                draftOptions = it.draftOptions.copy(sharpeningPercent = clamped),
                currentOptions = it.currentOptions.copy(sharpeningPercent = clamped),
            )
        }
        _uiState.value.activeSession?.setSharpening(clamped)
        onStreamOptionsChanged(_uiState.value.currentOptions)
    }

    fun applyDraftQualityAndReconnect() {
        val normalized = StreamOptions.normalize(_uiState.value.draftOptions)
        _uiState.update {
            it.copy(
                currentOptions = normalized,
                draftOptions = normalized,
                activeSheet = null,
            )
        }
        onStreamOptionsChanged(normalized)
        showToast("正在应用画质 ${normalized.width}×${normalized.height} @ ${normalized.fps}fps…")
        startOrReconnect(cancelExisting = true)
    }

    fun applyPublicRelayBandwidthSaver() {
        val current = _uiState.value.currentOptions
        val saver = StreamOptions.normalize(
            current.copy(
                preset = StreamQualityPreset.Custom,
                width = 1920,
                height = 1080,
                fps = 30,
                bitrateMbps = 8,
            ),
        )
        _uiState.update {
            it.copy(
                currentOptions = saver,
                draftOptions = saver,
            )
        }
        onStreamOptionsChanged(saver)
        showToast("已切换公共中继省流预设（1080p 30fps · 8 Mbps）")
        startOrReconnect(cancelExisting = true)
    }

    fun restoreRemoteResolution() {
        val pCtx = launch.peerContext ?: return
        val pClient = peerClient ?: return
        scope.launch {
            val res = withContext(Dispatchers.IO) {
                pClient.restoreDisplayMode(launch.targetHost, pCtx.agentPort, pCtx.agentAuthKey)
            }
            if (res.ok) {
                displayOverrideApplied = false
                showToast(res.message ?: "已恢复远程显示器原分辨率")
            } else {
                showToast(res.message ?: "恢复远程分辨率失败")
            }
        }
    }

    fun setAutoMatchResolution(enabled: Boolean) {
        _uiState.update { it.copy(autoMatchResolution = enabled) }
        onSessionPrefsChanged(enabled, _uiState.value.clipboardSyncEnabled)
    }

    fun refreshPrivacy() = updatePrivacy(null)

    fun setPrivacyScreen(enabled: Boolean) = updatePrivacy(enabled)

    private fun updatePrivacy(target: Boolean?) {
        val pCtx = launch.peerContext ?: return
        val pClient = peerClient ?: return
        val state = _uiState.value
        val session = state.activeSession ?: return
        if (isClosing || state.showStatusCard || state.privacyBusy) return
        val generation = connectionGeneration
        val previousWrite = privacyWrite
        if (target == true) needsPrivacyCleanup = true
        _uiState.update { it.copy(privacyEnabled = null, privacyBusy = true, privacyMessage = null) }
        val job = scope.launch {
            previousWrite?.join()
            fun current() = !isStale(generation) && _uiState.value.activeSession === session
            if (!current()) return@launch

            // Let a submitted write finish before disconnect sends the final disable.
            val result = target?.let { enabled ->
                withContext(NonCancellable + Dispatchers.IO) {
                    pClient.setPrivacyScreen(launch.targetHost, pCtx.agentPort, pCtx.agentAuthKey, enabled)
                }
            }
            if (!current()) return@launch
            var message: String? = null
            val enabled = if (result?.ok == true) {
                result.enabled
            } else {
                // Refresh and recovery after a lost response are both read-only.
                val probe = withContext(Dispatchers.IO) {
                    pClient.getDisplayState(launch.targetHost, pCtx.agentPort, pCtx.agentAuthKey)
                }
                if (!current()) return@launch
                val observed = if (probe.ok) probe.display?.privacyEnabled else null
                message = when {
                    result != null && observed != target -> result.message ?: "切换防窥失败，请刷新状态。"
                    !probe.ok -> probe.error ?: "无法读取防窥状态，请重试。"
                    observed == null -> "电脑未返回防窥状态，请勿假定屏幕已遮挡。"
                    else -> null
                }
                observed
            }
            if (enabled != null) needsPrivacyCleanup = enabled
            _uiState.update { it.copy(privacyEnabled = enabled, privacyBusy = false, privacyMessage = message) }
        }
        if (target != null) privacyWrite = job
    }

    // MARK: - Privacy 2.0 SSE Intrusion Alerts & Remote Theme / Security Controls

    private fun startPrivacyEventStream(generation: Int) {
        val pCtx = launch.peerContext ?: return
        val pClient = peerClient ?: return
        sseEventsJob?.cancel()
        sseEventsJob = scope.launch {
            var backoffMs = 2_000L
            while (isActive && !isStale(generation)) {
                var stopReconnecting = false
                try {
                    pClient.subscribeEventsFlow(
                        targetHost = launch.targetHost,
                        agentPort = pCtx.agentPort,
                        agentAuthKey = pCtx.agentAuthKey,
                    ).collect { item ->
                        if (isStale(generation)) {
                            stopReconnecting = true
                            return@collect
                        }
                        when (item) {
                            AgentEventStreamItem.Connected -> {
                                backoffMs = 2_000L
                                _uiState.update { it.copy(sseConnected = true, sseSupported = true) }
                            }
                            is AgentEventStreamItem.Heartbeat -> Unit
                            is AgentEventStreamItem.Event -> {
                                val evaluation = privacyEventGuard.evaluate(
                                    eventGeneration = generation,
                                    isSessionClosing = isClosing,
                                    hasActiveSession = _uiState.value.activeSession != null,
                                    envelope = item.envelope,
                                )
                                if (!evaluation.accepted) return@collect
                                if (evaluation.syncedPrivacyEnabled == false) {
                                    needsPrivacyCleanup = false
                                } else if (evaluation.syncedPrivacyEnabled == true) {
                                    needsPrivacyCleanup = true
                                }
                                val alert = evaluation.alert
                                _uiState.update { cur ->
                                    val updatedHistory = if (alert != null) {
                                        (listOf(alert) + cur.recentIntrusionAlerts).take(MAX_INTRUSION_HISTORY)
                                    } else {
                                        cur.recentIntrusionAlerts
                                    }
                                    cur.copy(
                                        privacyEnabled = evaluation.syncedPrivacyEnabled ?: cur.privacyEnabled,
                                        privacyMessage = if (alert?.severity == PrivacyAlertSeverity.CRITICAL) {
                                            alert.title
                                        } else {
                                            cur.privacyMessage
                                        },
                                        activeIntrusionAlert = alert ?: cur.activeIntrusionAlert,
                                        recentIntrusionAlerts = updatedHistory,
                                    )
                                }
                                if (alert != null) {
                                    scheduleIntrusionBannerAutoDismiss(alert)
                                }
                            }
                            is AgentEventStreamItem.Unsupported -> {
                                stopReconnecting = true
                                _uiState.update { it.copy(sseConnected = false, sseSupported = false) }
                            }
                            is AgentEventStreamItem.Disconnected -> {
                                _uiState.update { it.copy(sseConnected = false) }
                            }
                        }
                    }
                } catch (e: CancellationException) {
                    throw e
                } catch (_: Exception) {
                    _uiState.update { it.copy(sseConnected = false) }
                }
                if (stopReconnecting || isStale(generation)) break
                delay(backoffMs)
                backoffMs = (backoffMs * 2L).coerceAtMost(15_000L)
            }
        }
    }

    private fun scheduleIntrusionBannerAutoDismiss(alert: PrivacyIntrusionAlert) {
        alertDismissJob?.cancel()
        val autoHideMs = when (alert.severity) {
            PrivacyAlertSeverity.WARNING -> 10_000L
            PrivacyAlertSeverity.CRITICAL -> 25_000L
        }
        alertDismissJob = scope.launch {
            delay(autoHideMs)
            _uiState.update { cur ->
                if (cur.activeIntrusionAlert?.id == alert.id) cur.copy(activeIntrusionAlert = null) else cur
            }
        }
    }

    fun dismissIntrusionAlert() {
        alertDismissJob?.cancel()
        alertDismissJob = null
        _uiState.update { it.copy(activeIntrusionAlert = null) }
    }

    fun loadPrivacy2Config() {
        val pCtx = launch.peerContext ?: return
        val pClient = peerClient ?: return
        val generation = connectionGeneration
        if (isClosing || _uiState.value.privacyThemeLoading) return

        _uiState.update { it.copy(privacyThemeLoading = true, privacyThemeStatusMessage = null) }
        scope.launch {
            val themeDeferred = async(Dispatchers.IO) {
                pClient.getPrivacyTheme(launch.targetHost, pCtx.agentPort, pCtx.agentAuthKey)
            }
            val securityDeferred = async(Dispatchers.IO) {
                pClient.getPrivacySecurity(launch.targetHost, pCtx.agentPort, pCtx.agentAuthKey)
            }
            val themeRes = themeDeferred.await()
            val secRes = securityDeferred.await()
            if (isStale(generation)) return@launch

            _uiState.update { cur ->
                val theme = themeRes.theme
                val sec = secRes.settings
                cur.copy(
                    privacyThemeLoading = false,
                    privacyThemeSupported = !themeRes.unsupported && (theme?.supported != false),
                    privacyBackdropMode = theme?.mode ?: cur.privacyBackdropMode,
                    privacyHasCustomMedia = theme?.hasCustomMedia ?: cur.privacyHasCustomMedia,
                    privacyThemeId = PrivacyThemeIds.normalizeThemeIdOrDefault(theme?.themeId ?: cur.privacyThemeId),
                    privacyThemeTitleDraft = theme?.title ?: "",
                    privacyThemeSubtitleDraft = theme?.subtitle ?: "",
                    privacyThemeSubModeDraft = theme?.subMode.orEmpty(),
                    privacyCountdownMinutesDraft = theme?.countdownMinutes?.let {
                        Privacy2ThemeCatalog.clampCountdownMinutes(it)
                    } ?: cur.privacyCountdownMinutesDraft,
                    privacyThemeStatusMessage = when {
                        themeRes.unsupported -> themeRes.error ?: "目标主机版本较旧，不支持动态伪装皮肤配置。"
                        !themeRes.ok -> themeRes.error
                        else -> null
                    },
                    privacySecuritySupported = !secRes.unsupported && (sec?.supported != false),
                    privacyAutoLockOnForceDismiss = sec?.autoLockOnForceDismiss ?: cur.privacyAutoLockOnForceDismiss,
                    privacyIntrusionAlertEnabled = sec?.intrusionAlertEnabled ?: cur.privacyIntrusionAlertEnabled,
                )
            }
        }
    }

    fun selectPrivacyBackdropMode(mode: PrivacyBackdropMode) {
        _uiState.update { it.copy(privacyBackdropMode = mode, privacyThemeStatusMessage = null) }
    }

    fun selectPrivacyThemeId(themeId: String) {
        val normalized = PrivacyThemeIds.normalizeThemeIdOrDefault(themeId)
        val themeOpt = Privacy2ThemeCatalog.findTheme(normalized)
        _uiState.update { cur ->
            val currentSub = cur.privacyThemeSubModeDraft
            val nextSub = if (themeOpt.subModes.any { it.first == currentSub }) {
                currentSub
            } else {
                themeOpt.subModes.firstOrNull()?.first.orEmpty()
            }
            cur.copy(
                privacyBackdropMode = PrivacyBackdropMode.BuiltInTheme,
                privacyThemeId = normalized,
                privacyThemeSubModeDraft = nextSub,
                privacyThemeStatusMessage = null,
            )
        }
    }

    fun setPrivacyThemeTitleDraft(value: String) {
        _uiState.update {
            it.copy(privacyThemeTitleDraft = value.take(PrivacyBackgroundConstants.MAX_TITLE_LENGTH))
        }
    }

    fun setPrivacyThemeSubtitleDraft(value: String) {
        _uiState.update {
            it.copy(privacyThemeSubtitleDraft = value.take(PrivacyBackgroundConstants.MAX_SUBTITLE_LENGTH))
        }
    }

    fun setPrivacyThemeSubModeDraft(value: String) {
        _uiState.update { it.copy(privacyThemeSubModeDraft = value) }
    }

    fun setPrivacyCountdownMinutesDraft(minutes: Int) {
        _uiState.update {
            it.copy(privacyCountdownMinutesDraft = Privacy2ThemeCatalog.clampCountdownMinutes(minutes))
        }
    }

    fun applyPrivacyTheme(resetCountdown: Boolean = false) {
        val pCtx = launch.peerContext ?: return
        val pClient = peerClient ?: return
        val generation = connectionGeneration
        val state = _uiState.value
        if (isClosing || state.privacyThemeSaving) return

        val isBuiltIn = state.privacyBackdropMode == PrivacyBackdropMode.BuiltInTheme
        val req = PrivacyThemeUpdateRequestDto(
            mode = state.privacyBackdropMode,
            themeId = if (isBuiltIn) state.privacyThemeId else null,
            title = if (isBuiltIn) Privacy2ThemeCatalog.sanitizeTitle(state.privacyThemeTitleDraft) else null,
            subtitle = if (isBuiltIn) Privacy2ThemeCatalog.sanitizeSubtitle(state.privacyThemeSubtitleDraft) else null,
            countdownMinutes = if (isBuiltIn && state.privacyThemeId == PrivacyThemeIds.POMODORO_BOARD) {
                Privacy2ThemeCatalog.clampCountdownMinutes(state.privacyCountdownMinutesDraft)
            } else {
                null
            },
            subMode = if (isBuiltIn) state.privacyThemeSubModeDraft.trim() else null,
            resetCountdown = resetCountdown,
        )

        _uiState.update { it.copy(privacyThemeSaving = true, privacyThemeStatusMessage = null) }
        scope.launch {
            val res = withContext(Dispatchers.IO) {
                pClient.setPrivacyTheme(launch.targetHost, pCtx.agentPort, pCtx.agentAuthKey, req)
            }
            if (isStale(generation)) return@launch

            val updatedTheme = res.theme
            _uiState.update { cur ->
                cur.copy(
                    privacyThemeSaving = false,
                    privacyBackdropMode = updatedTheme?.mode ?: cur.privacyBackdropMode,
                    privacyHasCustomMedia = updatedTheme?.hasCustomMedia ?: cur.privacyHasCustomMedia,
                    privacyThemeId = updatedTheme?.themeId?.let {
                        PrivacyThemeIds.normalizeThemeIdOrDefault(it)
                    } ?: cur.privacyThemeId,
                    privacyThemeTitleDraft = updatedTheme?.title ?: cur.privacyThemeTitleDraft,
                    privacyThemeSubtitleDraft = updatedTheme?.subtitle ?: cur.privacyThemeSubtitleDraft,
                    privacyThemeSubModeDraft = updatedTheme?.subMode ?: cur.privacyThemeSubModeDraft,
                    privacyCountdownMinutesDraft = updatedTheme?.countdownMinutes?.let {
                        Privacy2ThemeCatalog.clampCountdownMinutes(it)
                    } ?: cur.privacyCountdownMinutesDraft,
                    privacyThemeStatusMessage = if (res.ok) {
                        res.message ?: "已热更新远程防窥伪装配置。"
                    } else {
                        res.message ?: "更新防窥主题失败。"
                    },
                )
            }
            showToast(
                if (res.ok) {
                    if (resetCountdown) "已重置远程番茄钟倒计时" else "已更新远程防窥伪装皮肤"
                } else {
                    res.message ?: "更新防窥主题失败"
                },
            )
        }
    }

    fun updatePrivacySecurity(
        autoLockOnForceDismiss: Boolean? = null,
        intrusionAlertEnabled: Boolean? = null,
    ) {
        val pCtx = launch.peerContext ?: return
        val pClient = peerClient ?: return
        val generation = connectionGeneration
        if (isClosing || _uiState.value.privacySecuritySaving) return

        val req = PrivacySecurityUpdateRequestDto(
            autoLockOnForceDismiss = autoLockOnForceDismiss,
            intrusionAlertEnabled = intrusionAlertEnabled,
        )
        _uiState.update { it.copy(privacySecuritySaving = true) }
        scope.launch {
            val res = withContext(Dispatchers.IO) {
                pClient.setPrivacySecurity(launch.targetHost, pCtx.agentPort, pCtx.agentAuthKey, req)
            }
            if (isStale(generation)) return@launch

            val settings = res.settings
            _uiState.update { cur ->
                cur.copy(
                    privacySecuritySaving = false,
                    privacyAutoLockOnForceDismiss = settings?.autoLockOnForceDismiss
                        ?: autoLockOnForceDismiss
                        ?: cur.privacyAutoLockOnForceDismiss,
                    privacyIntrusionAlertEnabled = settings?.intrusionAlertEnabled
                        ?: intrusionAlertEnabled
                        ?: cur.privacyIntrusionAlertEnabled,
                    privacyThemeStatusMessage = if (res.ok) cur.privacyThemeStatusMessage else res.message,
                )
            }
            showToast(
                if (res.ok) {
                    "已同步远程防窥安全设置"
                } else {
                    res.message ?: "更新防窥安全设置失败"
                },
            )
        }
    }

    // MARK: - Instant Replay, Manual Recording & Original Screenshot

    fun setReplayConfig(enabled: Boolean, durationSeconds: Int = _uiState.value.replayDurationSeconds) {
        val normDur = ReplaySettingsPolicy.normalizeDurationSeconds(durationSeconds)
        val maxMem = ReplaySettingsPolicy.normalizeMaxMemoryMb(_uiState.value.replayMaxMemoryMb)
        _uiState.update {
            it.copy(
                replayBufferEnabled = enabled,
                replayDurationSeconds = normDur,
                replayMaxMemoryMb = maxMem,
            )
        }
        onReplayPrefsChanged(enabled, normDur, maxMem)

        val session = _uiState.value.activeSession
        if (session != null) {
            scope.launch(Dispatchers.IO) {
                val rc = session.configureReplay(enabled, normDur, maxMem)
                val buffered = session.refreshRecorderStatus()?.replayBufferedMs ?: 0L
                withContext(Dispatchers.Main.immediate) {
                    if (!isClosing) {
                        _uiState.update { it.copy(replayBufferedMs = buffered) }
                        if (rc != RecorderConstants.OK) {
                            showToast(RecorderConstants.describeError(rc))
                        } else {
                            showToast(
                                if (enabled) "即时回放已开启（缓冲 ${normDur}s）" else "即时回放缓冲已关闭",
                            )
                        }
                    }
                }
            }
        } else {
            showToast(if (enabled) "即时回放配置已保存（${normDur}s）" else "即时回放缓冲已关闭")
        }
    }

    fun saveInstantReplay() {
        val state = _uiState.value
        val session = state.activeSession
        if (session == null || state.showStatusCard) {
            showToast("请等待串流连接建立后再保存回放")
            return
        }
        if (state.isReplayExporting) {
            showToast("回放正在导出中，请稍候…")
            return
        }
        if (!state.replayBufferEnabled) {
            showToast("请先开启即时回放缓冲（30/60/120s）")
            return
        }

        val tempFile = MediaExportStore.createTempCaptureFile(appContext, "RemoteDesk_Replay", "mp4")
        pendingReplayPath = tempFile.absolutePath
        _uiState.update { it.copy(isReplayExporting = true) }
        val generation = connectionGeneration

        scope.launch(Dispatchers.IO) {
            val rc = session.saveReplay(tempFile.absolutePath)
            if (rc != RecorderConstants.OK) {
                MediaExportStore.deleteTempCaptureQuietly(tempFile.absolutePath)
                withContext(Dispatchers.Main.immediate) {
                    if (!isStale(generation)) {
                        pendingReplayPath = null
                        _uiState.update { it.copy(isReplayExporting = false) }
                        showToast(RecorderConstants.describeError(rc))
                    }
                }
            } else {
                withContext(Dispatchers.Main.immediate) {
                    if (!isStale(generation)) {
                        showToast("正在封装最近 ${state.replayDurationSeconds}s 回放…", durationMs = 2000L)
                    }
                }
            }
        }
    }

    fun toggleRecording() {
        val state = _uiState.value
        if (state.isRecording) {
            stopManualRecording()
        } else {
            startManualRecording()
        }
    }

    fun startManualRecording() {
        val state = _uiState.value
        val session = state.activeSession
        if (session == null || state.showStatusCard) {
            showToast("请等待串流连接建立后再开始录制")
            return
        }
        if (state.isRecording || state.isRecordingStopping) {
            return
        }

        val tempFile = MediaExportStore.createTempCaptureFile(appContext, "RemoteDesk_Rec", "mp4")
        val generation = connectionGeneration
        scope.launch(Dispatchers.IO) {
            val rc = session.startRecording(tempFile.absolutePath)
            withContext(Dispatchers.Main.immediate) {
                if (isStale(generation)) {
                    MediaExportStore.deleteTempCaptureQuietly(tempFile.absolutePath)
                    return@withContext
                }
                if (rc == RecorderConstants.OK) {
                    pendingRecordingPath = tempFile.absolutePath
                    recordingStartedElapsedMs = SystemClock.elapsedRealtime()
                    _uiState.update {
                        it.copy(
                            isRecording = true,
                            isRecordingStopping = false,
                            recordingDurationMs = 0L,
                        )
                    }
                    startRecordingTimer(generation)
                    showToast("开始录制远程画面（零重编码）")
                } else {
                    MediaExportStore.deleteTempCaptureQuietly(tempFile.absolutePath)
                    showToast(RecorderConstants.describeError(rc))
                }
            }
        }
    }

    fun stopManualRecording() {
        val state = _uiState.value
        val session = state.activeSession ?: return
        if (!state.isRecording || state.isRecordingStopping) return

        val generation = connectionGeneration
        recordingTimerJob?.cancel()
        recordingTimerJob = null
        _uiState.update { it.copy(isRecordingStopping = true) }

        scope.launch(Dispatchers.IO) {
            val rc = session.stopRecording()
            if (rc != RecorderConstants.OK) {
                withContext(Dispatchers.Main.immediate) {
                    if (!isStale(generation)) {
                        _uiState.update {
                            it.copy(
                                isRecording = false,
                                isRecordingStopping = false,
                                recordingDurationMs = 0L,
                            )
                        }
                        showToast(RecorderConstants.describeError(rc))
                    }
                }
            } else {
                withContext(Dispatchers.Main.immediate) {
                    if (!isStale(generation)) {
                        showToast("正在封装录制 MP4 并写入相册…", durationMs = 2500L)
                    }
                }
            }
        }
    }

    private fun startRecordingTimer(generation: Int) {
        recordingTimerJob?.cancel()
        recordingTimerJob = scope.launch {
            while (isActive && !isStale(generation) && _uiState.value.isRecording) {
                val nativeStatus = withContext(Dispatchers.IO) {
                    _uiState.value.activeSession?.refreshRecorderStatus()
                }
                val elapsed = (SystemClock.elapsedRealtime() - recordingStartedElapsedMs).coerceAtLeast(0L)
                val displayMs = nativeStatus?.recordingDurationMs?.takeIf { it > 0L } ?: elapsed
                _uiState.update {
                    it.copy(
                        recordingDurationMs = displayMs,
                        replayBufferedMs = nativeStatus?.replayBufferedMs ?: it.replayBufferedMs,
                    )
                }
                delay(500L)
            }
        }
    }

    fun captureOriginalScreenshot() {
        val state = _uiState.value
        val session = state.activeSession
        if (session == null || state.showStatusCard) {
            showToast("请等待串流画面就绪后再截图")
            return
        }
        if (state.isScreenshotExporting) {
            showToast("正在保存上一张截图，请稍候…")
            return
        }

        val tempFile = MediaExportStore.createTempCaptureFile(appContext, "RemoteDesk_Shot", "png")
        pendingScreenshotPath = tempFile.absolutePath
        _uiState.update { it.copy(isScreenshotExporting = true) }
        val generation = connectionGeneration

        scope.launch(Dispatchers.IO) {
            val rc = session.captureScreenshot(tempFile.absolutePath)
            if (rc == RecorderConstants.OK) {
                return@launch
            }
            if (rc == RecorderConstants.ERR_NO_FRAME) {
                fallbackCaptureSurfaceScreenshot(tempFile, generation)
            } else {
                MediaExportStore.deleteTempCaptureQuietly(tempFile.absolutePath)
                withContext(Dispatchers.Main.immediate) {
                    if (!isStale(generation)) {
                        pendingScreenshotPath = null
                        _uiState.update { it.copy(isScreenshotExporting = false) }
                        showToast(RecorderConstants.describeError(rc))
                    }
                }
            }
        }
    }

    private fun fallbackCaptureSurfaceScreenshot(tempFile: File, generation: Int) {
        scope.launch {
            val surfaceView = hostView?.surfaceView
            if (surfaceView == null || isStale(generation)) {
                MediaExportStore.deleteTempCaptureQuietly(tempFile.absolutePath)
                if (!isStale(generation)) {
                    pendingScreenshotPath = null
                    _uiState.update { it.copy(isScreenshotExporting = false) }
                    showToast("当前串流画面不可用，无法截图。")
                }
                return@launch
            }
            val metrics = _uiState.value.latestMetrics
            val opts = _uiState.value.currentOptions
            val targetW = if (metrics.videoWidth > 0) metrics.videoWidth else opts.width
            val targetH = if (metrics.videoHeight > 0) metrics.videoHeight else opts.height

            val captureRes = MediaExportStore.captureSurfaceViewToPng(
                surfaceView = surfaceView,
                targetWidth = targetW,
                targetHeight = targetH,
                outputFile = tempFile,
            )
            if (captureRes.isFailure) {
                MediaExportStore.deleteTempCaptureQuietly(tempFile.absolutePath)
                if (!isStale(generation)) {
                    pendingScreenshotPath = null
                    _uiState.update { it.copy(isScreenshotExporting = false) }
                    showToast(captureRes.exceptionOrNull()?.message ?: "原画截图失败。")
                }
                return@launch
            }

            val exportRes = MediaExportStore.exportScreenshotPngToGallery(
                context = appContext,
                tempFile = tempFile,
                deleteTempOnFinish = true,
            )
            if (!isStale(generation)) {
                pendingScreenshotPath = null
                _uiState.update { it.copy(isScreenshotExporting = false) }
                if (exportRes.ok) {
                    val sizeText = MediaExportStore.formatByteSize(exportRes.sizeBytes)
                    showToast("原画截图已保存至 ${exportRes.relativePath}（$sizeText）", durationMs = 4000L)
                } else {
                    showToast(exportRes.error ?: "导出原画截图失败。")
                }
            }
        }
    }

    private fun handleRecorderEvent(session: StreamSessionManager, event: RecorderEvent, generation: Int) {
        // Finalized recordings emitted during teardown should still be persisted to MediaStore.
        if (isClosing) {
            if (event.eventType == RecorderConstants.EVENT_RECORDING_STOPPED &&
                event.isSuccess &&
                event.outputPath.isNotBlank()
            ) {
                val outFile = File(event.outputPath)
                CoroutineScope(Dispatchers.IO).launch {
                    try {
                        MediaExportStore.exportVideoMp4ToGallery(
                            context = appContext,
                            tempFile = outFile,
                            deleteTempOnFinish = true,
                        )
                    } finally {
                        session.clearRecorderCallback()
                    }
                }
            } else {
                if (event.outputPath.isNotBlank()) {
                    MediaExportStore.deleteTempCaptureQuietly(event.outputPath)
                }
                CoroutineScope(Dispatchers.IO).launch {
                    session.clearRecorderCallback()
                }
            }
            return
        }

        scope.launch {
            if (isStale(generation)) {
                if (event.outputPath.isNotBlank()) {
                    withContext(Dispatchers.IO) {
                        MediaExportStore.deleteTempCaptureQuietly(event.outputPath)
                    }
                }
                return@launch
            }

            when (event.eventType) {
                RecorderConstants.EVENT_REPLAY_SAVED -> {
                    val exportRes = MediaExportStore.exportVideoMp4ToGallery(
                        context = appContext,
                        tempFile = File(event.outputPath),
                        deleteTempOnFinish = true,
                    )
                    if (pendingReplayPath == event.outputPath) pendingReplayPath = null
                    _uiState.update { it.copy(isReplayExporting = false) }
                    if (exportRes.ok) {
                        val sizeText = MediaExportStore.formatByteSize(exportRes.sizeBytes)
                        val durText = MediaExportStore.formatDurationClock(event.durationMs)
                        showToast("回放已保存至 ${exportRes.relativePath}（$durText · $sizeText）", durationMs = 4500L)
                    } else {
                        showToast(exportRes.error ?: "保存回放到相册失败。")
                    }
                }

                RecorderConstants.EVENT_RECORDING_STOPPED -> {
                    recordingTimerJob?.cancel()
                    recordingTimerJob = null
                    val exportRes = MediaExportStore.exportVideoMp4ToGallery(
                        context = appContext,
                        tempFile = File(event.outputPath),
                        deleteTempOnFinish = true,
                    )
                    if (pendingRecordingPath == event.outputPath) pendingRecordingPath = null
                    _uiState.update {
                        it.copy(
                            isRecording = false,
                            isRecordingStopping = false,
                            recordingDurationMs = 0L,
                        )
                    }
                    if (exportRes.ok) {
                        val sizeText = MediaExportStore.formatByteSize(exportRes.sizeBytes)
                        val durText = MediaExportStore.formatDurationClock(event.durationMs)
                        showToast("录制已保存至 ${exportRes.relativePath}（$durText · $sizeText）", durationMs = 4500L)
                    } else {
                        showToast(exportRes.error ?: "保存录制视频到相册失败。")
                    }
                }

                RecorderConstants.EVENT_SCREENSHOT_SAVED -> {
                    val exportRes = MediaExportStore.exportScreenshotPngToGallery(
                        context = appContext,
                        tempFile = File(event.outputPath),
                        deleteTempOnFinish = true,
                    )
                    if (pendingScreenshotPath == event.outputPath) pendingScreenshotPath = null
                    _uiState.update { it.copy(isScreenshotExporting = false) }
                    if (exportRes.ok) {
                        val sizeText = MediaExportStore.formatByteSize(exportRes.sizeBytes)
                        showToast("原画截图已保存至 ${exportRes.relativePath}（$sizeText）", durationMs = 4000L)
                    } else {
                        showToast(exportRes.error ?: "保存截图到相册失败。")
                    }
                }

                RecorderConstants.EVENT_ERROR -> {
                    if (event.outputPath.isNotBlank() &&
                        event.outputPath == pendingScreenshotPath &&
                        event.errorCode == RecorderConstants.ERR_NO_FRAME
                    ) {
                        fallbackCaptureSurfaceScreenshot(File(event.outputPath), generation)
                        return@launch
                    }

                    if (event.outputPath.isNotBlank()) {
                        withContext(Dispatchers.IO) {
                            MediaExportStore.deleteTempCaptureQuietly(event.outputPath)
                        }
                    }

                    when (event.outputPath) {
                        pendingReplayPath -> {
                            pendingReplayPath = null
                            _uiState.update { it.copy(isReplayExporting = false) }
                        }
                        pendingRecordingPath -> {
                            pendingRecordingPath = null
                            recordingTimerJob?.cancel()
                            recordingTimerJob = null
                            _uiState.update {
                                it.copy(isRecording = false, isRecordingStopping = false, recordingDurationMs = 0L)
                            }
                        }
                        pendingScreenshotPath -> {
                            pendingScreenshotPath = null
                            _uiState.update { it.copy(isScreenshotExporting = false) }
                        }
                        else -> {
                            _uiState.update {
                                it.copy(
                                    isReplayExporting = false,
                                    isRecordingStopping = false,
                                    isScreenshotExporting = false,
                                )
                            }
                        }
                    }
                    showToast(RecorderConstants.describeError(event.errorCode, event.message), durationMs = 4000L)
                }
            }
        }
    }

    fun requestPowerAction(action: String, label: String) {
        hostView?.cancelActiveInteraction()
        if (action == "lock") {
            executeConfirmedPowerAction(action, label)
        } else {
            _uiState.update { it.copy(pendingPowerAction = PendingPowerAction(action, label)) }
        }
    }

    fun dismissPowerAction() {
        _uiState.update { it.copy(pendingPowerAction = null) }
    }

    fun executeConfirmedPowerAction(action: String, label: String) {
        val pCtx = launch.peerContext ?: return
        val pClient = peerClient ?: return
        _uiState.update { it.copy(pendingPowerAction = null) }
        scope.launch {
            val res = withContext(Dispatchers.IO) {
                pClient.executePowerAction(launch.targetHost, pCtx.agentPort, pCtx.agentAuthKey, action)
            }
            showToast(res.message ?: if (res.ok) "已发送电源指令：$label" else "执行电源指令失败")
        }
    }

    // MARK: - Two-Way Text Clipboard Sync (ClipboardManager + SHA-256 Echo Suppression)

    fun toggleClipboardAutoSync() {
        val next = !_uiState.value.clipboardSyncEnabled
        _uiState.update { it.copy(clipboardSyncEnabled = next) }
        onSessionPrefsChanged(_uiState.value.autoMatchResolution, next)
        if (next && hasPeerChannel) {
            startClipboardPolling()
            showToast("自动双向剪贴板同步已开启")
        } else {
            clipboardJob?.cancel()
            showToast("自动剪贴板同步已暂停")
        }
    }

    fun pushClipboardToRemote() {
        val pCtx = launch.peerContext
        val pClient = peerClient
        if (pCtx == null || pClient == null) {
            showToast("当前会话未启用守护通道，无法推送剪贴板")
            return
        }
        val text = readLocalClipboardText()
        if (text.isNullOrEmpty() || text.length > MAX_CLIPBOARD_LENGTH) {
            showToast("本机剪贴板暂无文本内容")
            return
        }
        val sha = CryptoHexHelpers.sha256Hex(text.toByteArray(Charsets.UTF_8))
        scope.launch {
            val res = withContext(Dispatchers.IO) {
                pClient.setClipboard(
                    targetHost = launch.targetHost,
                    agentPort = pCtx.agentPort,
                    agentAuthKey = pCtx.agentAuthKey,
                    payload = AgentClipboardSetRequestDto(kind = "text", text = text),
                )
            }
            if (res.ok) {
                lastClipboardSha256 = res.sha256 ?: sha
                lastLocalClipboardText = text
                showToast("已推送本机剪贴板文本至远程主机")
            } else {
                showToast(res.message ?: "推送剪贴板失败")
            }
        }
    }

    fun pullClipboardFromRemote() {
        val pCtx = launch.peerContext
        val pClient = peerClient
        if (pCtx == null || pClient == null) {
            showToast("当前会话未启用守护通道，无法拉取剪贴板")
            return
        }
        scope.launch {
            val res = withContext(Dispatchers.IO) {
                pClient.getClipboard(launch.targetHost, pCtx.agentPort, pCtx.agentAuthKey)
            }
            val clip = res.clipboard
            if (!res.ok || clip == null) {
                showToast(res.error ?: "读取远程剪贴板失败")
                return@launch
            }
            val text = clip.text
            if (clip.kind != "text" || text.isNullOrEmpty() || text.length > MAX_CLIPBOARD_LENGTH) {
                showToast("远程主机剪贴板暂无文本内容")
                return@launch
            }
            val sha = clip.sha256 ?: CryptoHexHelpers.sha256Hex(text.toByteArray(Charsets.UTF_8))
            lastClipboardSha256 = sha
            lastLocalClipboardText = text
            writeLocalClipboardText(text)
            showToast("已拉取远程文本至本机剪贴板")
        }
    }

    private fun startClipboardPolling() {
        clipboardJob?.cancel()
        lastLocalClipboardText = readLocalClipboardText()
        clipboardJob = scope.launch {
            while (isActive) {
                delay(1500L)
                clipboardSyncTick()
            }
        }
    }

    private suspend fun clipboardSyncTick() {
        if (!_uiState.value.clipboardSyncEnabled || isClosing) return
        val pCtx = launch.peerContext ?: return
        val pClient = peerClient ?: return

        val localText = readLocalClipboardText()
        if (localText != null && localText != lastLocalClipboardText) {
            lastLocalClipboardText = localText
            if (localText.isNotEmpty() && localText.length <= MAX_CLIPBOARD_LENGTH) {
                val sha = CryptoHexHelpers.sha256Hex(localText.toByteArray(Charsets.UTF_8))
                if (sha != lastClipboardSha256) {
                    val res = withContext(Dispatchers.IO) {
                        pClient.setClipboard(
                            targetHost = launch.targetHost,
                            agentPort = pCtx.agentPort,
                            agentAuthKey = pCtx.agentAuthKey,
                            payload = AgentClipboardSetRequestDto(kind = "text", text = localText),
                        )
                    }
                    if (res.ok) {
                        lastClipboardSha256 = res.sha256 ?: sha
                    }
                }
            }
            return
        }

        val remoteRes = withContext(Dispatchers.IO) {
            pClient.getClipboard(launch.targetHost, pCtx.agentPort, pCtx.agentAuthKey)
        }
        val clip = remoteRes.clipboard ?: return
        if (!remoteRes.ok || clip.kind != "text") return
        val remoteText = clip.text ?: return
        if (remoteText.isEmpty() || remoteText.length > MAX_CLIPBOARD_LENGTH) return
        val sha = clip.sha256 ?: CryptoHexHelpers.sha256Hex(remoteText.toByteArray(Charsets.UTF_8))
        if (sha == lastClipboardSha256) return
        lastClipboardSha256 = sha
        lastLocalClipboardText = remoteText
        writeLocalClipboardText(remoteText)
    }

    private fun readLocalClipboardText(): String? {
        val cm = clipboardManager ?: return null
        if (!cm.hasPrimaryClip()) return null
        val clip = cm.primaryClip ?: return null
        if (clip.itemCount <= 0) return null
        return clip.getItemAt(0).coerceToText(appContext)?.toString()
    }

    private fun writeLocalClipboardText(text: String) {
        clipboardManager?.setPrimaryClip(ClipData.newPlainText("RemoteDesk", text))
    }

    // MARK: - Exclusive Session Lease Heartbeats

    private suspend fun acquireSyncLock(): Pair<Boolean, String?> {
        val sClient = syncApiClient ?: return true to null
        val lCtx = launch.lockContext ?: return true to null
        val url = lCtx.syncServerUrl ?: return true to null
        val tok = lCtx.syncSessionToken ?: return true to null
        val targetKey = lCtx.targetDeviceKey ?: return true to null
        return try {
            val res = withContext(Dispatchers.IO) {
                sClient.acquireRemoteSession(
                    serverUrl = url,
                    sessionToken = tok,
                    sessionId = sessionId,
                    controllerDeviceKey = lCtx.localDeviceKey,
                    targetDeviceKey = targetKey,
                    expectedThumbprint = lCtx.syncServerCertThumbprint,
                )
            }
            res.devices?.let { lCtx.onSyncedDevicesUpdated?.invoke(it) }
            if (res.ok) {
                syncLockAcquired = !res.unsupportedByServer
                true to null
            } else {
                false to res.message
            }
        } catch (_: Exception) {
            true to null
        }
    }

    private suspend fun releaseSyncLock() {
        if (!syncLockAcquired) return
        syncLockAcquired = false
        val sClient = syncApiClient ?: return
        val lCtx = launch.lockContext ?: return
        val url = lCtx.syncServerUrl ?: return
        val tok = lCtx.syncSessionToken ?: return
        withContext(Dispatchers.IO) {
            try {
                sClient.releaseRemoteSession(
                    serverUrl = url,
                    sessionToken = tok,
                    sessionId = sessionId,
                    controllerDeviceKey = lCtx.localDeviceKey,
                    expectedThumbprint = lCtx.syncServerCertThumbprint,
                )
            } catch (_: Exception) {
            }
        }
    }

    private suspend fun acquirePeerLock(): Pair<Boolean, String?> {
        val pClient = peerClient ?: return true to null
        val pCtx = launch.peerContext ?: return true to null
        val res = withContext(Dispatchers.IO) {
            pClient.claimSession(
                targetHost = launch.targetHost,
                agentPort = pCtx.agentPort,
                agentAuthKey = pCtx.agentAuthKey,
                sessionId = sessionId,
                controllerDeviceKey = launch.lockContext?.localDeviceKey.orEmpty(),
                controllerName = launch.lockContext?.localDeviceName ?: "Android",
            )
        }
        if (res.ok) {
            peerLockAcquired = !res.unsupported
            return true to null
        }
        if (res.error == "NETWORK_ERROR") {
            peerChannelReachable = false
            return true to null
        }
        return false to res.message
    }

    private suspend fun releasePeerLock() {
        if (!peerLockAcquired) return
        peerLockAcquired = false
        val pClient = peerClient ?: return
        val pCtx = launch.peerContext ?: return
        withContext(Dispatchers.IO) {
            pClient.releaseSession(launch.targetHost, pCtx.agentPort, pCtx.agentAuthKey, sessionId)
        }
    }

    private fun startSessionHeartbeat() {
        heartbeatJob?.cancel()
        heartbeatJob = scope.launch {
            while (isActive) {
                delay(15_000L)
                if (isClosing) break
                val sClient = syncApiClient
                val lCtx = launch.lockContext
                if (syncLockAcquired && sClient != null && lCtx?.syncServerUrl != null &&
                    lCtx.syncSessionToken != null && lCtx.targetDeviceKey != null
                ) {
                    val res = withContext(Dispatchers.IO) {
                        try {
                            sClient.heartbeatRemoteSession(
                                serverUrl = lCtx.syncServerUrl,
                                sessionToken = lCtx.syncSessionToken,
                                sessionId = sessionId,
                                controllerDeviceKey = lCtx.localDeviceKey,
                                targetDeviceKey = lCtx.targetDeviceKey,
                                expectedThumbprint = lCtx.syncServerCertThumbprint,
                            )
                        } catch (_: Exception) {
                            null
                        }
                    }
                    res?.devices?.let { lCtx.onSyncedDevicesUpdated?.invoke(it) }
                }
                val pClient = peerClient
                val pCtx = launch.peerContext
                if (peerLockAcquired && pClient != null && pCtx != null) {
                    withContext(Dispatchers.IO) {
                        pClient.claimSession(
                            targetHost = launch.targetHost,
                            agentPort = pCtx.agentPort,
                            agentAuthKey = pCtx.agentAuthKey,
                            sessionId = sessionId,
                            controllerDeviceKey = launch.lockContext?.localDeviceKey.orEmpty(),
                            controllerName = launch.lockContext?.localDeviceName ?: "Android",
                        )
                    }
                }
            }
        }
    }

    // MARK: - Status & Toast

    private fun setConnecting(title: String, detail: String) {
        currentConnectStage = if (detail.isEmpty()) title else "$title · $detail"
        _uiState.update {
            it.copy(
                statusDotColor = Color(0xFFFF9F0A),
                statusCardTitle = title,
                statusCardDetail = detail,
                statusCardShowRetry = false,
                showStatusCard = true,
            )
        }
    }

    private fun setError(title: String, detail: String) {
        _uiState.update {
            it.copy(
                statusDotColor = Color(0xFFFF453A),
                statusCardTitle = title,
                statusCardDetail = detail,
                statusCardShowRetry = true,
                showStatusCard = true,
            )
        }
    }

    fun showToast(message: String, durationMs: Long = 3000L) {
        if (message.isEmpty()) return
        _uiState.update { it.copy(toastMessage = message) }
        toastJob?.cancel()
        toastJob = scope.launch {
            delay(durationMs.coerceIn(1000L, 8000L))
            _uiState.update { it.copy(toastMessage = null) }
        }
    }

    fun handleHardwareKeyEvent(event: KeyEvent): Boolean {
        val s = _uiState.value
        if (s.activeSheet != null || s.pendingPowerAction != null) {
            return false
        }
        return hostView?.handleHardwareKeyEvent(event) ?: false
    }

    companion object {
        private const val MAX_CLIPBOARD_LENGTH = 1_000_000
        private const val MAX_INTRUSION_HISTORY = 5
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun RemoteSessionScreen(
    launch: ActiveMobileSessionLaunch,
    initialTouchMode: VmTouchMode,
    trackpadSensitivity: Float,
    initialHudVisible: Boolean,
    isPortraitSessionMode: Boolean,
    autoMatchResolution: Boolean,
    autoSyncClipboard: Boolean,
    initialReplayEnabled: Boolean = ReplaySettingsPolicy.DEFAULT_ENABLED,
    initialReplayDurationSeconds: Int = ReplaySettingsPolicy.DEFAULT_DURATION_SECONDS,
    initialReplayMaxMemoryMb: Int = ReplaySettingsPolicy.DEFAULT_MAX_MEMORY_MB,
    initialCapsuleDockState: CapsuleDockState = CapsuleDockState.Default,
    onCapsuleDockStateChanged: (CapsuleDockState) -> Unit = {},
    onTogglePortraitMode: () -> Unit,
    onStreamOptionsChanged: (StreamOptions) -> Unit,
    onSessionPrefsChanged: (Boolean, Boolean) -> Unit,
    onReplayPrefsChanged: (Boolean, Int, Int) -> Unit = { _, _, _ -> },
    onRegisterKeyForwarder: (((KeyEvent) -> Boolean)?) -> Unit,
    onDismiss: () -> Unit,
) {
    val context = LocalContext.current.applicationContext
    val controller = remember(launch.id) {
        RemoteSessionController(
            appContext = context,
            launch = launch,
            initialTouchMode = initialTouchMode,
            trackpadSensitivity = trackpadSensitivity,
            initialHudVisible = initialHudVisible,
            autoMatchResolution = autoMatchResolution,
            autoSyncClipboard = autoSyncClipboard,
            initialReplayEnabled = initialReplayEnabled,
            initialReplayDurationSeconds = initialReplayDurationSeconds,
            initialReplayMaxMemoryMb = initialReplayMaxMemoryMb,
            onStreamOptionsChanged = onStreamOptionsChanged,
            onSessionPrefsChanged = onSessionPrefsChanged,
            onReplayPrefsChanged = onReplayPrefsChanged,
            onRequestDismiss = onDismiss,
        )
    }

    val state by controller.uiState.collectAsState()
    val lifecycleOwner = LocalLifecycleOwner.current

    var isCapsuleExpanded by remember { mutableStateOf(false) }
    var isCapsuleIdle by remember { mutableStateOf(false) }
    var isCapsuleDragging by remember { mutableStateOf(false) }
    var idleTimerGeneration by remember { mutableIntStateOf(0) }
    var capsuleDockState by remember(launch.id) {
        mutableStateOf(initialCapsuleDockState.normalized())
    }

    fun setCapsuleExpanded(expanded: Boolean) {
        if (expanded) {
            controller.cancelActiveTouchInteraction()
            if (state.privacyEnabled == true) controller.refreshPrivacy()
            isCapsuleIdle = false
            isCapsuleExpanded = true
        } else {
            isCapsuleExpanded = false
            isCapsuleIdle = false
            idleTimerGeneration += 1
        }
    }

    BackHandler {
        when {
            isCapsuleExpanded -> setCapsuleExpanded(false)
            state.isHotkeyStripVisible -> controller.setShortcutPanelVisible(false)
            else -> controller.cancelAndDisconnect()
        }
    }

    DisposableEffect(lifecycleOwner, controller) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE || event == Lifecycle.Event.ON_STOP) {
                controller.cancelActiveTouchInteraction()
                controller.resetStickyModifiers()
            } else if (event == Lifecycle.Event.ON_RESUME) {
                val current = controller.uiState.value
                if (current.activeSheet == SessionSheetKind.PRIVACY || current.privacyEnabled == true) {
                    controller.refreshPrivacy()
                }
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose {
            lifecycleOwner.lifecycle.removeObserver(observer)
        }
    }

    DisposableEffect(controller) {
        controller.start()
        onRegisterKeyForwarder { event -> controller.handleHardwareKeyEvent(event) }
        onDispose {
            onRegisterKeyForwarder(null)
            controller.cleanupAndClose()
        }
    }

    LaunchedEffect(isCapsuleExpanded, state.isHotkeyStripVisible, state.activeSheet, state.pendingPowerAction) {
        if (isCapsuleExpanded || state.isHotkeyStripVisible || state.activeSheet != null || state.pendingPowerAction != null) {
            controller.cancelActiveTouchInteraction()
        }
    }

    LaunchedEffect(isCapsuleExpanded, isCapsuleDragging, idleTimerGeneration) {
        if (isCapsuleExpanded || isCapsuleDragging) {
            isCapsuleIdle = false
            return@LaunchedEffect
        }
        isCapsuleIdle = false
        delay(MobileCapsuleLayoutPolicy.IDLE_TIMEOUT_MS)
        if (!isCapsuleExpanded && !isCapsuleDragging) {
            isCapsuleIdle = true
        }
    }

    val effectiveStreamWidth = if (state.latestMetrics.videoWidth > 0) {
        state.latestMetrics.videoWidth
    } else {
        state.currentOptions.width
    }
    val effectiveStreamHeight = if (state.latestMetrics.videoHeight > 0) {
        state.latestMetrics.videoHeight
    } else {
        state.currentOptions.height
    }

    BoxWithConstraints(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black),
    ) {
        val density = LocalDensity.current
        val layoutDirection = LocalLayoutDirection.current
        val containerW = with(density) { maxWidth.toPx() }
        val containerH = with(density) { maxHeight.toPx() }
        val capsuleEdgeInsets = WindowInsets.displayCutout.union(WindowInsets.navigationBars)
        val capsuleSafeInsets = CapsuleSafeInsets(
            left = capsuleEdgeInsets.getLeft(density, layoutDirection).toFloat(),
            top = capsuleEdgeInsets.getTop(density).toFloat(),
            right = capsuleEdgeInsets.getRight(density, layoutDirection).toFloat(),
            bottom = capsuleEdgeInsets.getBottom(density).toFloat(),
        )

        StreamSurfaceView(
            session = state.activeSession,
            streamWidth = effectiveStreamWidth,
            streamHeight = effectiveStreamHeight,
            touchMode = state.touchMode,
            trackpadSensitivity = state.trackpadSensitivity,
            stickyModifiers = state.stickyModifiers,
            onHostViewCreated = { hv ->
                controller.hostView = hv
                hv.onSurfaceReady = { surface, _, _ -> controller.onSurfaceReady(surface) }
                hv.onSurfaceSizeChanged = { w, h -> controller.onSurfaceSizeChanged(w, h) }
                hv.onSurfaceDestroyed = { controller.onSurfaceDestroyed() }
                hv.onZoomChanged = { scale -> controller.setZoomScale(scale) }
                hv.onImeActiveChanged = { active -> controller.setImeActiveFromHost(active) }
                hv.onStickyModifiersConsumed = { updated -> controller.updateStickyModifiers(updated) }
            },
            modifier = Modifier.fillMaxSize(),
        )

        if (state.isHudVisible) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .safeDrawingPadding()
                    .padding(16.dp),
                contentAlignment = Alignment.TopEnd,
            ) {
                TelemetryHudCard(
                    linkHint = controller.linkHint,
                    isPublicRelay = controller.launch.isPublicRelay,
                    options = state.currentOptions,
                    metrics = state.latestMetrics,
                    onApplyBandwidthSaver = if (controller.launch.isPublicRelay) {
                        { controller.applyPublicRelayBandwidthSaver() }
                    } else {
                        null
                    },
                )
            }
        }

        AnimatedVisibility(
            visible = state.activeIntrusionAlert != null,
            enter = slideInVertically { -it } + fadeIn(),
            exit = slideOutVertically { -it } + fadeOut(),
            modifier = Modifier
                .align(Alignment.TopCenter)
                .safeDrawingPadding()
                .padding(top = 42.dp, start = 14.dp, end = 14.dp),
        ) {
            state.activeIntrusionAlert?.let { alert ->
                IntrusionAlertBanner(
                    alert = alert,
                    onOpenPrivacy = {
                        controller.dismissIntrusionAlert()
                        controller.openSheet(SessionSheetKind.PRIVACY)
                    },
                    onDismiss = { controller.dismissIntrusionAlert() },
                )
            }
        }

        val isLandscapeLayout = maxWidth > maxHeight
        val shortcutPanelMaxHeight = if (isLandscapeLayout) {
            (maxHeight * 0.50f).coerceIn(176.dp, 260.dp)
        } else {
            (maxHeight * 0.46f).coerceIn(248.dp, 368.dp)
        }

        AnimatedVisibility(
            visible = state.isHotkeyStripVisible,
            enter = slideInVertically { it } + fadeIn(),
            exit = slideOutVertically { it } + fadeOut(),
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .safeDrawingPadding()
                .padding(horizontal = 10.dp, vertical = 8.dp),
        ) {
            MobileShortcutKeyboardPanel(
                activeTab = state.activeKeyboardTab,
                sticky = state.stickyModifiers,
                isLandscape = isLandscapeLayout,
                maxPanelHeight = shortcutPanelMaxHeight,
                onSelectTab = { controller.selectKeyboardTab(it) },
                onToggleCtrl = { controller.toggleStickyCtrl() },
                onToggleAlt = { controller.toggleStickyAlt() },
                onToggleShift = { controller.toggleStickyShift() },
                onToggleWin = { controller.toggleStickyWin() },
                onClearSticky = { controller.resetStickyModifiers() },
                onSendCombo = { controller.sendKeyCombo(it) },
                onSendFunctionKey = { controller.sendFunctionKey(it) },
                onSwitchToSystemKeyboard = { controller.switchToSystemKeyboard() },
                onClose = { controller.setShortcutPanelVisible(false) },
            )
        }

        FloatingDynamicCapsule(
            containerWidthPx = containerW,
            containerHeightPx = containerH,
            safeInsets = capsuleSafeInsets,
            dockState = capsuleDockState,
            isExpanded = isCapsuleExpanded,
            isIdle = isCapsuleIdle,
            isDragging = isCapsuleDragging,
            state = state,
            controller = controller,
            isPortraitSessionMode = isPortraitSessionMode,
            onTogglePortraitMode = onTogglePortraitMode,
            onExpandChanged = { exp -> setCapsuleExpanded(exp) },
            onDraggingChanged = { dragging ->
                isCapsuleDragging = dragging
                if (dragging) {
                    isCapsuleIdle = false
                } else {
                    idleTimerGeneration += 1
                }
            },
            onDockCommitted = { committed ->
                val normalized = committed.normalized()
                capsuleDockState = normalized
                onCapsuleDockStateChanged(normalized)
            },
        )

        if (state.showStatusCard) {
            Box(
                modifier = Modifier.fillMaxSize(),
                contentAlignment = Alignment.Center,
            ) {
                CenterStatusCard(
                    title = state.statusCardTitle,
                    detail = state.statusCardDetail,
                    showRetry = state.statusCardShowRetry,
                    onRetry = { controller.startOrReconnect(cancelExisting = false) },
                    onExit = { controller.cancelAndDisconnect() },
                )
            }
        }

        AnimatedVisibility(
            visible = state.toastMessage != null,
            enter = fadeIn(),
            exit = fadeOut(),
            modifier = Modifier
                .align(if (state.isHotkeyStripVisible) Alignment.TopCenter else Alignment.BottomCenter)
                .safeDrawingPadding()
                .padding(
                    top = if (state.isHotkeyStripVisible) 48.dp else 0.dp,
                    bottom = if (state.isHotkeyStripVisible) 0.dp else 24.dp,
                    start = 16.dp,
                    end = 16.dp,
                ),
        ) {
            Surface(
                shape = CircleShape,
                color = Color(0xFF1C1C1E).copy(alpha = 0.92f),
                border = BorderStroke(1.dp, Color.White.copy(alpha = 0.18f)),
            ) {
                Text(
                    text = state.toastMessage.orEmpty(),
                    color = Color(0xFFF5F5F7),
                    fontSize = 13.sp,
                    fontWeight = FontWeight.Medium,
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp),
                )
            }
        }
    }

    when (state.activeSheet) {
        SessionSheetKind.QUALITY -> {
            ModalBottomSheet(
                onDismissRequest = { controller.closeSheet() },
                sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
                containerColor = Color(0xFF1C1C1E),
                contentColor = Color(0xFFF5F5F7),
            ) {
                QualitySheetContent(
                    state = state,
                    hasPeerChannel = controller.hasPeerChannel,
                    onUpdateDraft = { controller.updateDraftOptions(it) },
                    onSharpeningChanged = { controller.applyLiveSharpening(it) },
                    onAutoMatchChanged = { controller.setAutoMatchResolution(it) },
                    onRestoreResolution = { controller.restoreRemoteResolution() },
                    onApplyReconnect = { controller.applyDraftQualityAndReconnect() },
                    onClose = { controller.closeSheet() },
                )
            }
        }
        SessionSheetKind.PRIVACY -> {
            ModalBottomSheet(
                onDismissRequest = { controller.closeSheet() },
                sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
                containerColor = Color(0xFF1C1C1E),
                contentColor = Color(0xFFF5F5F7),
            ) {
                PrivacySheetContent(state, controller)
            }
        }
        SessionSheetKind.CLIPBOARD -> {
            ModalBottomSheet(
                onDismissRequest = { controller.closeSheet() },
                containerColor = Color(0xFF1C1C1E),
                contentColor = Color(0xFFF5F5F7),
            ) {
                ClipboardSheetContent(
                    clipboardSyncEnabled = state.clipboardSyncEnabled,
                    onToggleAutoSync = { controller.toggleClipboardAutoSync() },
                    onPush = {
                        controller.pushClipboardToRemote()
                        controller.closeSheet()
                    },
                    onPull = {
                        controller.pullClipboardFromRemote()
                        controller.closeSheet()
                    },
                )
            }
        }
        SessionSheetKind.HELP -> {
            ModalBottomSheet(
                onDismissRequest = { controller.closeSheet() },
                containerColor = Color(0xFF1C1C1E),
                contentColor = Color(0xFFF5F5F7),
            ) {
                HelpSheetContent(onClose = { controller.closeSheet() })
            }
        }
        null -> Unit
    }

    state.pendingPowerAction?.let { pending ->
        AlertDialog(
            onDismissRequest = { controller.dismissPowerAction() },
            containerColor = Color(0xFF242426),
            titleContentColor = Color(0xFFF5F5F7),
            textContentColor = Color(0xFFD1D1D6),
            title = { Text("确认执行远程电源指令", fontWeight = FontWeight.Bold) },
            text = { Text("确定要对远程主机「${launch.device.name}」执行「${pending.label}」吗？") },
            confirmButton = {
                TextButton(
                    onClick = { controller.executeConfirmedPowerAction(pending.action, pending.label) },
                ) {
                    Text("确认${pending.label}", color = Color(0xFFFF453A), fontWeight = FontWeight.SemiBold)
                }
            },
            dismissButton = {
                TextButton(onClick = { controller.dismissPowerAction() }) {
                    Text("取消", color = Color(0xFF98989D))
                }
            },
        )
    }
}

@Composable
private fun FloatingDynamicCapsule(
    containerWidthPx: Float,
    containerHeightPx: Float,
    safeInsets: CapsuleSafeInsets,
    dockState: CapsuleDockState,
    isExpanded: Boolean,
    isIdle: Boolean,
    isDragging: Boolean,
    state: RemoteSessionUiState,
    controller: RemoteSessionController,
    isPortraitSessionMode: Boolean,
    onTogglePortraitMode: () -> Unit,
    onExpandChanged: (Boolean) -> Unit,
    onDraggingChanged: (Boolean) -> Unit,
    onDockCommitted: (CapsuleDockState) -> Unit,
) {
    val density = LocalDensity.current
    val densityPx = density.density
    val scope = rememberCoroutineScope()
    val hasRtt = state.latestMetrics.rttMs > 0 || state.isRecording
    val visualState = if (isIdle && !isDragging && !isExpanded) {
        CapsuleVisualState.IDLE
    } else {
        CapsuleVisualState.ACTIVE
    }

    val targetVisualRect = MobileCapsuleLayoutPolicy.computeCollapsedRect(
        dock = dockState,
        visualState = visualState,
        hasRtt = hasRtt,
        containerWidth = containerWidthPx,
        containerHeight = containerHeightPx,
        safeInsets = safeInsets,
        density = densityPx,
    )

    val offsetX = remember { Animatable(targetVisualRect.x) }
    val offsetY = remember { Animatable(targetVisualRect.y) }
    var lastLayoutKey by remember {
        mutableStateOf(Triple(containerWidthPx, containerHeightPx, safeInsets))
    }

    LaunchedEffect(
        targetVisualRect.x,
        targetVisualRect.y,
        containerWidthPx,
        containerHeightPx,
        safeInsets,
        isDragging,
    ) {
        if (isDragging) return@LaunchedEffect
        val currentLayoutKey = Triple(containerWidthPx, containerHeightPx, safeInsets)
        if (currentLayoutKey != lastLayoutKey) {
            lastLayoutKey = currentLayoutKey
            offsetX.snapTo(targetVisualRect.x)
            offsetY.snapTo(targetVisualRect.y)
        } else {
            launch {
                offsetX.animateTo(
                    targetValue = targetVisualRect.x,
                    animationSpec = spring(
                        dampingRatio = Spring.DampingRatioNoBouncy,
                        stiffness = Spring.StiffnessMediumLow,
                    ),
                )
            }
            launch {
                offsetY.animateTo(
                    targetValue = targetVisualRect.y,
                    animationSpec = spring(
                        dampingRatio = Spring.DampingRatioNoBouncy,
                        stiffness = Spring.StiffnessMediumLow,
                    ),
                )
            }
        }
    }

    val animatedVisualWidthDp by animateDpAsState(
        targetValue = with(density) { targetVisualRect.width.toDp() },
        animationSpec = spring(
            dampingRatio = Spring.DampingRatioNoBouncy,
            stiffness = Spring.StiffnessMediumLow,
        ),
        label = "capsuleVisualWidth",
    )
    val animatedVisualHeightDp by animateDpAsState(
        targetValue = with(density) { targetVisualRect.height.toDp() },
        animationSpec = spring(
            dampingRatio = Spring.DampingRatioNoBouncy,
            stiffness = Spring.StiffnessMediumLow,
        ),
        label = "capsuleVisualHeight",
    )
    val capsuleAlpha by animateFloatAsState(
        targetValue = when {
            isDragging -> 1.0f
            visualState == CapsuleVisualState.IDLE -> 0.44f
            else -> 0.94f
        },
        animationSpec = tween(durationMillis = 260),
        label = "capsuleAlpha",
    )

    val animatedVisualWidthPx = with(density) { animatedVisualWidthDp.toPx() }
    val animatedVisualHeightPx = with(density) { animatedVisualHeightDp.toPx() }
    val minTouchDp = MobileCapsuleLayoutPolicy.MIN_TOUCH_TARGET_DP.dp
    val touchWidthDp = animatedVisualWidthDp.coerceAtLeast(minTouchDp)
    val touchHeightDp = animatedVisualHeightDp.coerceAtLeast(minTouchDp)
    val touchWidthPx = with(density) { touchWidthDp.toPx() }
    val touchHeightPx = with(density) { touchHeightDp.toPx() }

    val latestContainerW by rememberUpdatedState(containerWidthPx)
    val latestContainerH by rememberUpdatedState(containerHeightPx)
    val latestSafeInsets by rememberUpdatedState(safeInsets)
    val latestHasRtt by rememberUpdatedState(hasRtt)
    val latestDockState by rememberUpdatedState(dockState)
    val latestDensityPx by rememberUpdatedState(densityPx)
    val latestVisualWidthPx by rememberUpdatedState(animatedVisualWidthPx)
    val latestVisualHeightPx by rememberUpdatedState(animatedVisualHeightPx)
    val latestOnExpand by rememberUpdatedState(onExpandChanged)
    val latestOnDragging by rememberUpdatedState(onDraggingChanged)
    val latestOnDockCommitted by rememberUpdatedState(onDockCommitted)

    val estimatedPanelSize = remember(dockState.edge, containerWidthPx, containerHeightPx, safeInsets, densityPx) {
        MobileCapsuleLayoutPolicy.estimateExpandedPanelSize(
            edge = dockState.edge,
            containerWidth = containerWidthPx,
            containerHeight = containerHeightPx,
            safeInsets = safeInsets,
            density = densityPx,
        )
    }
    var measuredPanelSize by remember(dockState.edge, containerWidthPx, containerHeightPx) {
        mutableStateOf(IntSize.Zero)
    }
    val panelWidthPx = if (measuredPanelSize.width > 0) measuredPanelSize.width.toFloat() else estimatedPanelSize.width
    val panelHeightPx = if (measuredPanelSize.height > 0) measuredPanelSize.height.toFloat() else estimatedPanelSize.height

    val placement = MobileCapsuleLayoutPolicy.computeExpandedPanelPlacement(
        dock = dockState,
        hasRtt = hasRtt,
        containerWidth = containerWidthPx,
        containerHeight = containerHeightPx,
        safeInsets = safeInsets,
        panelWidth = panelWidthPx,
        panelHeight = panelHeightPx,
        density = densityPx,
    )
    val maxPanelWidthDp = with(density) { placement.maxWidth.toDp() }
    val maxPanelHeightDp = with(density) { placement.maxHeight.toDp() }
    val panelMarginDp = MobileCapsuleLayoutPolicy.EXPANDED_PANEL_MARGIN_DP.dp
    val bottomPanelPaddingDp = with(density) { safeInsets.bottom.coerceAtLeast(0f).toDp() } + panelMarginDp
    val rightPanelPaddingDp = with(density) { safeInsets.right.coerceAtLeast(0f).toDp() } + panelMarginDp

    val panelAlignment = when (placement.mode) {
        ExpandedPanelLayoutMode.HORIZONTAL_TOP -> Alignment.TopStart
        ExpandedPanelLayoutMode.HORIZONTAL_BOTTOM -> Alignment.BottomStart
        ExpandedPanelLayoutMode.SIDE_DRAWER_LEFT -> Alignment.TopStart
        ExpandedPanelLayoutMode.SIDE_DRAWER_RIGHT -> Alignment.TopEnd
    }
    val enterTransition = when (placement.mode) {
        ExpandedPanelLayoutMode.HORIZONTAL_TOP -> slideInVertically(tween(220)) { -it } + fadeIn(tween(180))
        ExpandedPanelLayoutMode.HORIZONTAL_BOTTOM -> slideInVertically(tween(220)) { it } + fadeIn(tween(180))
        ExpandedPanelLayoutMode.SIDE_DRAWER_LEFT -> slideInHorizontally(tween(220)) { -it } + fadeIn(tween(180))
        ExpandedPanelLayoutMode.SIDE_DRAWER_RIGHT -> slideInHorizontally(tween(220)) { it } + fadeIn(tween(180))
    }
    val exitTransition = when (placement.mode) {
        ExpandedPanelLayoutMode.HORIZONTAL_TOP -> slideOutVertically(tween(180)) { -it } + fadeOut(tween(150))
        ExpandedPanelLayoutMode.HORIZONTAL_BOTTOM -> slideOutVertically(tween(180)) { it } + fadeOut(tween(150))
        ExpandedPanelLayoutMode.SIDE_DRAWER_LEFT -> slideOutHorizontally(tween(180)) { -it } + fadeOut(tween(150))
        ExpandedPanelLayoutMode.SIDE_DRAWER_RIGHT -> slideOutHorizontally(tween(180)) { it } + fadeOut(tween(150))
    }

    Box(modifier = Modifier.fillMaxSize()) {
        // Transparent backdrop to dismiss the expanded panel on outside tap
        AnimatedVisibility(
            visible = isExpanded,
            enter = fadeIn(tween(150)),
            exit = fadeOut(tween(150)),
        ) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .clickable(
                        interactionSource = remember { MutableInteractionSource() },
                        indication = null,
                        onClick = { onExpandChanged(false) },
                    ),
            )
        }

        // Context-aware expanded control panel / 2-column side drawer
        Box(
            modifier = Modifier.fillMaxSize(),
            contentAlignment = panelAlignment,
        ) {
            AnimatedVisibility(
                visible = isExpanded,
                enter = enterTransition,
                exit = exitTransition,
                modifier = when (placement.mode) {
                    ExpandedPanelLayoutMode.HORIZONTAL_TOP -> Modifier.offset {
                        IntOffset(placement.x.roundToInt(), placement.y.roundToInt())
                    }
                    ExpandedPanelLayoutMode.HORIZONTAL_BOTTOM -> Modifier
                        .padding(bottom = bottomPanelPaddingDp)
                        .offset { IntOffset(placement.x.roundToInt(), 0) }
                    ExpandedPanelLayoutMode.SIDE_DRAWER_LEFT -> Modifier.offset {
                        IntOffset(placement.x.roundToInt(), placement.y.roundToInt())
                    }
                    ExpandedPanelLayoutMode.SIDE_DRAWER_RIGHT -> Modifier
                        .padding(end = rightPanelPaddingDp)
                        .offset { IntOffset(0, placement.y.roundToInt()) }
                },
            ) {
                ExpandedCapsulePanel(
                    mode = placement.mode,
                    maxWidthDp = maxPanelWidthDp,
                    maxHeightDp = maxPanelHeightDp,
                    state = state,
                    controller = controller,
                    isPortraitSessionMode = isPortraitSessionMode,
                    onTogglePortraitMode = onTogglePortraitMode,
                    onCollapse = { onExpandChanged(false) },
                    modifier = Modifier.onSizeChanged { measuredPanelSize = it },
                )
            }
        }

        // Collapsed edge-hugging capsule / slim idle handle
        if (!isExpanded) {
            val touchBoxAlignment = when (dockState.edge) {
                CapsuleEdge.TOP -> Alignment.TopCenter
                CapsuleEdge.BOTTOM -> Alignment.BottomCenter
                CapsuleEdge.LEFT -> Alignment.CenterStart
                CapsuleEdge.RIGHT -> Alignment.CenterEnd
            }
            val pillShape = when {
                visualState == CapsuleVisualState.ACTIVE -> CircleShape
                dockState.edge == CapsuleEdge.TOP -> RoundedCornerShape(
                    topStart = 3.dp,
                    topEnd = 3.dp,
                    bottomStart = 8.dp,
                    bottomEnd = 8.dp,
                )
                dockState.edge == CapsuleEdge.BOTTOM -> RoundedCornerShape(
                    topStart = 8.dp,
                    topEnd = 8.dp,
                    bottomStart = 3.dp,
                    bottomEnd = 3.dp,
                )
                dockState.edge == CapsuleEdge.LEFT -> RoundedCornerShape(
                    topStart = 3.dp,
                    bottomStart = 3.dp,
                    topEnd = 8.dp,
                    bottomEnd = 8.dp,
                )
                else -> RoundedCornerShape(
                    topStart = 8.dp,
                    bottomStart = 8.dp,
                    topEnd = 3.dp,
                    bottomEnd = 3.dp,
                )
            }

            Box(
                contentAlignment = touchBoxAlignment,
                modifier = Modifier
                    .offset {
                        val boxX = when (dockState.edge) {
                            CapsuleEdge.LEFT -> offsetX.value
                            CapsuleEdge.RIGHT -> offsetX.value + animatedVisualWidthPx - touchWidthPx
                            CapsuleEdge.TOP, CapsuleEdge.BOTTOM ->
                                offsetX.value + (animatedVisualWidthPx - touchWidthPx) * 0.5f
                        }
                        val boxY = when (dockState.edge) {
                            CapsuleEdge.TOP -> offsetY.value
                            CapsuleEdge.BOTTOM -> offsetY.value + animatedVisualHeightPx - touchHeightPx
                            CapsuleEdge.LEFT, CapsuleEdge.RIGHT ->
                                offsetY.value + (animatedVisualHeightPx - touchHeightPx) * 0.5f
                        }
                        IntOffset(boxX.roundToInt(), boxY.roundToInt())
                    }
                    .size(width = touchWidthDp, height = touchHeightDp)
                    .pointerInput(Unit) {
                        fun commitDrag(x: Float, y: Float, w: Float, h: Float) {
                            val snapped = MobileCapsuleLayoutPolicy.snapToNearestEdge(
                                centerX = x + w * 0.5f,
                                centerY = y + h * 0.5f,
                                hasRtt = latestHasRtt,
                                containerWidth = latestContainerW,
                                containerHeight = latestContainerH,
                                safeInsets = latestSafeInsets,
                                density = latestDensityPx,
                            )
                            latestOnDockCommitted(snapped)
                            latestOnDragging(false)
                        }

                        awaitEachGesture {
                            val down = awaitFirstDown(requireUnconsumed = false)
                            down.consume()
                            val touchSlop = viewConfiguration.touchSlop
                            var dragged = false
                            var finished = false
                            var totalDx = 0f
                            var totalDy = 0f
                            var dragX = offsetX.value
                            var dragY = offsetY.value
                            var dragW = latestVisualWidthPx
                            var dragH = latestVisualHeightPx

                            try {
                                while (true) {
                                    val event = awaitPointerEvent()
                                    val change = event.changes.firstOrNull { it.id == down.id }
                                    if (change == null) {
                                        if (dragged) {
                                            finished = true
                                            commitDrag(dragX, dragY, dragW, dragH)
                                        }
                                        break
                                    }
                                    if (!change.pressed) {
                                        if (dragged) {
                                            change.consume()
                                            finished = true
                                            commitDrag(dragX, dragY, dragW, dragH)
                                        } else if (!change.isConsumed) {
                                            change.consume()
                                            finished = true
                                            latestOnExpand(true)
                                        }
                                        break
                                    }
                                    val delta = change.positionChange()
                                    if (!dragged) {
                                        totalDx += delta.x
                                        totalDy += delta.y
                                        if (hypot(totalDx.toDouble(), totalDy.toDouble()) > touchSlop) {
                                            dragged = true
                                            latestOnDragging(true)
                                            val activeSize = MobileCapsuleLayoutPolicy.collapsedSize(
                                                edge = latestDockState.edge,
                                                visualState = CapsuleVisualState.ACTIVE,
                                                hasRtt = latestHasRtt,
                                                density = latestDensityPx,
                                            )
                                            dragW = activeSize.width
                                            dragH = activeSize.height
                                            val curCenterX = offsetX.value + latestVisualWidthPx * 0.5f
                                            val curCenterY = offsetY.value + latestVisualHeightPx * 0.5f
                                            val clamped = MobileCapsuleLayoutPolicy.clampDragRect(
                                                rawX = curCenterX - dragW * 0.5f + totalDx,
                                                rawY = curCenterY - dragH * 0.5f + totalDy,
                                                width = dragW,
                                                height = dragH,
                                                containerWidth = latestContainerW,
                                                containerHeight = latestContainerH,
                                                safeInsets = latestSafeInsets,
                                            )
                                            dragX = clamped.x
                                            dragY = clamped.y
                                            change.consume()
                                            scope.launch {
                                                offsetX.snapTo(dragX)
                                                offsetY.snapTo(dragY)
                                            }
                                        }
                                    } else if (delta != Offset.Zero) {
                                        val clamped = MobileCapsuleLayoutPolicy.clampDragRect(
                                            rawX = dragX + delta.x,
                                            rawY = dragY + delta.y,
                                            width = dragW,
                                            height = dragH,
                                            containerWidth = latestContainerW,
                                            containerHeight = latestContainerH,
                                            safeInsets = latestSafeInsets,
                                        )
                                        dragX = clamped.x
                                        dragY = clamped.y
                                        change.consume()
                                        scope.launch {
                                            offsetX.snapTo(dragX)
                                            offsetY.snapTo(dragY)
                                        }
                                    }
                                }
                            } finally {
                                if (dragged && !finished) {
                                    latestOnDragging(false)
                                }
                            }
                        }
                    },
            ) {
                Surface(
                    modifier = Modifier
                        .size(width = animatedVisualWidthDp, height = animatedVisualHeightDp)
                        .alpha(capsuleAlpha),
                    shape = pillShape,
                    color = Color(0xFF1C1C1E).copy(
                        alpha = if (visualState == CapsuleVisualState.IDLE) 0.78f else 0.86f,
                    ),
                    border = BorderStroke(
                        width = if (visualState == CapsuleVisualState.IDLE) 0.75.dp else 1.dp,
                        color = Color.White.copy(
                            alpha = if (visualState == CapsuleVisualState.IDLE) 0.24f else 0.22f,
                        ),
                    ),
                    shadowElevation = if (visualState == CapsuleVisualState.IDLE) 2.dp else 6.dp,
                ) {
                    CollapsedCapsuleContent(
                        edge = dockState.edge,
                        visualState = visualState,
                        statusDotColor = if (state.isRecording) Color(0xFFFF453A) else state.statusDotColor,
                        rttMs = state.latestMetrics.rttMs,
                        isRecording = state.isRecording,
                        recordingDurationMs = state.recordingDurationMs,
                    )
                }
            }
        }
    }
}

@Composable
private fun CollapsedCapsuleContent(
    edge: CapsuleEdge,
    visualState: CapsuleVisualState,
    statusDotColor: Color,
    rttMs: Int,
    isRecording: Boolean = false,
    recordingDurationMs: Long = 0L,
) {
    Crossfade(
        targetState = visualState,
        animationSpec = tween(durationMillis = 200),
        label = "collapsedCapsuleContent",
    ) { targetVisual ->
        Box(
            modifier = Modifier.fillMaxSize(),
            contentAlignment = Alignment.Center,
        ) {
            if (targetVisual == CapsuleVisualState.IDLE) {
                if (edge.isHorizontal) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(5.dp),
                    ) {
                        Box(
                            modifier = Modifier
                                .size(if (isRecording) 6.dp else 5.dp)
                                .clip(CircleShape)
                                .background(statusDotColor),
                        )
                        Box(
                            modifier = Modifier
                                .width(20.dp)
                                .height(2.5.dp)
                                .clip(CircleShape)
                                .background(
                                    if (isRecording) Color(0xFFFF453A).copy(alpha = 0.85f)
                                    else Color.White.copy(alpha = 0.65f),
                                ),
                        )
                    }
                } else {
                    Column(
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.spacedBy(5.dp),
                    ) {
                        Box(
                            modifier = Modifier
                                .size(if (isRecording) 6.dp else 5.dp)
                                .clip(CircleShape)
                                .background(statusDotColor),
                        )
                        Box(
                            modifier = Modifier
                                .width(2.5.dp)
                                .height(20.dp)
                                .clip(CircleShape)
                                .background(
                                    if (isRecording) Color(0xFFFF453A).copy(alpha = 0.85f)
                                    else Color.White.copy(alpha = 0.65f),
                                ),
                        )
                    }
                }
            } else {
                if (edge.isHorizontal) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                        modifier = Modifier.padding(horizontal = 8.dp),
                    ) {
                        Box(
                            modifier = Modifier
                                .size(7.dp)
                                .clip(CircleShape)
                                .background(statusDotColor),
                        )
                        if (isRecording) {
                            Text(
                                text = MediaExportStore.formatDurationClock(recordingDurationMs),
                                fontSize = 10.5.sp,
                                fontWeight = FontWeight.Bold,
                                fontFamily = FontFamily.Monospace,
                                color = Color(0xFFFF6961),
                                maxLines = 1,
                                softWrap = false,
                            )
                        } else if (rttMs > 0) {
                            Text(
                                text = "${rttMs}ms",
                                fontSize = 11.sp,
                                fontWeight = FontWeight.SemiBold,
                                fontFamily = FontFamily.Monospace,
                                color = Color(0xFFF5F5F7),
                                maxLines = 1,
                                softWrap = false,
                            )
                        } else {
                            Box(
                                modifier = Modifier
                                    .width(14.dp)
                                    .height(3.dp)
                                    .clip(CircleShape)
                                    .background(Color.White.copy(alpha = 0.45f)),
                            )
                        }
                    }
                } else {
                    Column(
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.spacedBy(2.dp),
                        modifier = Modifier.padding(vertical = 6.dp, horizontal = 2.dp),
                    ) {
                        Box(
                            modifier = Modifier
                                .size(7.dp)
                                .clip(CircleShape)
                                .background(statusDotColor),
                        )
                        if (isRecording) {
                            Text(
                                text = "REC",
                                fontSize = 8.5.sp,
                                fontWeight = FontWeight.Bold,
                                fontFamily = FontFamily.Monospace,
                                color = Color(0xFFFF6961),
                                lineHeight = 10.sp,
                                maxLines = 1,
                                softWrap = false,
                            )
                        } else if (rttMs > 0) {
                            Text(
                                text = "$rttMs",
                                fontSize = 10.sp,
                                fontWeight = FontWeight.SemiBold,
                                fontFamily = FontFamily.Monospace,
                                color = Color(0xFFF5F5F7),
                                lineHeight = 11.sp,
                                maxLines = 1,
                                softWrap = false,
                            )
                            Text(
                                text = "ms",
                                fontSize = 8.sp,
                                fontFamily = FontFamily.Monospace,
                                color = Color(0xFF98989D),
                                lineHeight = 9.sp,
                                maxLines = 1,
                                softWrap = false,
                            )
                        } else {
                            Spacer(Modifier.height(2.dp))
                            Box(
                                modifier = Modifier
                                    .width(3.dp)
                                    .height(14.dp)
                                    .clip(CircleShape)
                                    .background(Color.White.copy(alpha = 0.45f)),
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun ExpandedCapsulePanel(
    mode: ExpandedPanelLayoutMode,
    maxWidthDp: Dp,
    maxHeightDp: Dp,
    state: RemoteSessionUiState,
    controller: RemoteSessionController,
    isPortraitSessionMode: Boolean,
    onTogglePortraitMode: () -> Unit,
    onCollapse: () -> Unit,
    modifier: Modifier = Modifier,
) {
    var powerMenuExpanded by remember { mutableStateOf(false) }
    var replayMenuExpanded by remember { mutableStateOf(false) }

    val collapseIcon = when (mode) {
        ExpandedPanelLayoutMode.HORIZONTAL_TOP -> Icons.Rounded.ExpandLess
        ExpandedPanelLayoutMode.HORIZONTAL_BOTTOM -> Icons.Rounded.ExpandMore
        ExpandedPanelLayoutMode.SIDE_DRAWER_LEFT -> Icons.Rounded.ChevronLeft
        ExpandedPanelLayoutMode.SIDE_DRAWER_RIGHT -> Icons.Rounded.ChevronRight
    }

    val panelModifier = modifier
        .widthIn(max = maxWidthDp)
        .heightIn(max = maxHeightDp)
        .let { base ->
            if (mode.isSideDrawer) {
                base.width(maxWidthDp.coerceAtMost(MobileCapsuleLayoutPolicy.SIDE_DRAWER_MAX_WIDTH_DP.dp))
            } else {
                base
            }
        }
        .clickable(
            interactionSource = remember { MutableInteractionSource() },
            indication = null,
            onClick = {},
        )

    Surface(
        modifier = panelModifier,
        shape = RoundedCornerShape(18.dp),
        color = Color(0xFF1C1C1E).copy(alpha = 0.93f),
        border = BorderStroke(1.dp, Color.White.copy(alpha = 0.20f)),
        shadowElevation = 12.dp,
    ) {
        Column(
            modifier = Modifier
                .padding(horizontal = if (mode.isSideDrawer) 10.dp else 12.dp, vertical = 10.dp)
                .verticalScroll(rememberScrollState()),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                Row(
                    modifier = Modifier.weight(1f),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    Box(
                        modifier = Modifier
                            .size(8.dp)
                            .clip(CircleShape)
                            .background(state.statusDotColor),
                    )
                    Text(
                        text = controller.launch.device.name,
                        fontSize = 13.sp,
                        fontWeight = FontWeight.Bold,
                        color = Color(0xFFF5F5F7),
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f, fill = false),
                    )
                    Box(
                        modifier = Modifier
                            .clip(RoundedCornerShape(6.dp))
                            .background(
                                if (controller.launch.isPublicRelay) {
                                    Color(0xFFFF9F0A).copy(alpha = 0.24f)
                                } else {
                                    Color.White.copy(alpha = 0.12f)
                                },
                            )
                            .padding(horizontal = 6.dp, vertical = 2.dp),
                    ) {
                        Text(
                            text = if (controller.launch.isPublicRelay) "公共中继 · 带宽受限" else controller.linkHint,
                            fontSize = 10.5.sp,
                            fontWeight = if (controller.launch.isPublicRelay) FontWeight.SemiBold else FontWeight.Medium,
                            color = if (controller.launch.isPublicRelay) Color(0xFFFFB340) else Color(0xFFD1D1D6),
                            maxLines = 1,
                            softWrap = false,
                        )
                    }
                }
                Box(
                    contentAlignment = Alignment.Center,
                    modifier = Modifier
                        .size(26.dp)
                        .clip(CircleShape)
                        .clickable { onCollapse() },
                ) {
                    Icon(
                        imageVector = collapseIcon,
                        contentDescription = "收起控制胶囊",
                        tint = Color.White.copy(alpha = 0.80f),
                        modifier = Modifier.size(20.dp),
                    )
                }
            }

            if (mode.isHorizontal) {
                ExpandedHorizontalActionRows(
                    state = state,
                    controller = controller,
                    isPortraitSessionMode = isPortraitSessionMode,
                    powerMenuExpanded = powerMenuExpanded,
                    onPowerMenuExpandedChange = { powerMenuExpanded = it },
                    replayMenuExpanded = replayMenuExpanded,
                    onReplayMenuExpandedChange = { replayMenuExpanded = it },
                    onTogglePortraitMode = onTogglePortraitMode,
                    onCollapse = onCollapse,
                )
            } else {
                ExpandedSideDrawerGrid(
                    state = state,
                    controller = controller,
                    isPortraitSessionMode = isPortraitSessionMode,
                    powerMenuExpanded = powerMenuExpanded,
                    onPowerMenuExpandedChange = { powerMenuExpanded = it },
                    replayMenuExpanded = replayMenuExpanded,
                    onReplayMenuExpandedChange = { replayMenuExpanded = it },
                    onTogglePortraitMode = onTogglePortraitMode,
                    onCollapse = onCollapse,
                )
            }
        }
    }
}

@Composable
private fun ExpandedHorizontalActionRows(
    state: RemoteSessionUiState,
    controller: RemoteSessionController,
    isPortraitSessionMode: Boolean,
    powerMenuExpanded: Boolean,
    onPowerMenuExpandedChange: (Boolean) -> Unit,
    replayMenuExpanded: Boolean,
    onReplayMenuExpandedChange: (Boolean) -> Unit,
    onTogglePortraitMode: () -> Unit,
    onCollapse: () -> Unit,
) {
    // Row 1: Input, Orientation, Keyboard, Hotkeys, Quality, Zoom Reset
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .horizontalScroll(rememberScrollState()),
        horizontalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        RDCapsuleButton(
            onClick = { controller.toggleTouchMode() },
            tone = RDCapsuleTone.ACTIVE,
        ) {
            Icon(
                imageVector = if (state.touchMode == VmTouchMode.TRACKPAD) Icons.Rounded.Mouse else Icons.Rounded.TouchApp,
                contentDescription = null,
                modifier = Modifier.size(14.dp),
            )
            Text(state.touchMode.displayName, fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
        }

        RDCapsuleButton(onClick = onTogglePortraitMode) {
            Icon(Icons.Rounded.ScreenRotation, contentDescription = null, modifier = Modifier.size(14.dp))
            Text(if (isPortraitSessionMode) "切横屏" else "切竖屏", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
        }

        RDCapsuleButton(
            onClick = {
                val willOpen = !state.isImeKeyboardActive
                controller.toggleImeKeyboard()
                if (willOpen) onCollapse()
            },
            tone = if (state.isImeKeyboardActive) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
        ) {
            Icon(Icons.Rounded.Keyboard, contentDescription = null, modifier = Modifier.size(14.dp))
            Text("键盘", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
        }

        RDCapsuleButton(
            onClick = {
                val willOpen = !state.isHotkeyStripVisible
                controller.toggleHotkeyStrip()
                if (willOpen) onCollapse()
            },
            tone = if (state.isHotkeyStripVisible) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
        ) {
            Icon(Icons.Rounded.KeyboardCommandKey, contentDescription = null, modifier = Modifier.size(14.dp))
            Text("快捷键", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
        }

        RDCapsuleButton(onClick = { controller.openSheet(SessionSheetKind.QUALITY) }) {
            Icon(Icons.Rounded.Tune, contentDescription = null, modifier = Modifier.size(14.dp))
            Text(state.qualitySummaryLabel, fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
        }

        if (state.currentZoomScale > 1.03f) {
            RDCapsuleButton(
                onClick = { controller.hostView?.resetZoom() },
                tone = RDCapsuleTone.WARNING,
            ) {
                Text(String.format("重置 %.1fx", state.currentZoomScale), fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
            }
        }
    }

    // Row 2: Privacy, Sound, HUD, Clipboard, Power, Help, Disconnect
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .horizontalScroll(rememberScrollState()),
        horizontalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        RDCapsuleButton(
            onClick = { controller.openSheet(SessionSheetKind.PRIVACY) },
            tone = if (state.privacyEnabled == true) RDCapsuleTone.WARNING else RDCapsuleTone.NORMAL,
        ) {
            Icon(
                imageVector = if (state.privacyEnabled == true) Icons.Rounded.VisibilityOff else Icons.Rounded.Visibility,
                contentDescription = null,
                modifier = Modifier.size(14.dp),
            )
            Text(if (state.privacyEnabled == true) "防窥中" else "防窥", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
        }

        RDCapsuleButton(
            onClick = { controller.toggleMute() },
            tone = if (state.isMuted) RDCapsuleTone.WARNING else RDCapsuleTone.NORMAL,
        ) {
            Icon(
                imageVector = if (state.isMuted) Icons.Rounded.VolumeOff else Icons.Rounded.VolumeUp,
                contentDescription = null,
                modifier = Modifier.size(14.dp),
            )
            Text(if (state.isMuted) "静音" else "声音", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
        }

        RDCapsuleButton(
            onClick = { controller.toggleHud() },
            tone = if (state.isHudVisible) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
        ) {
            Icon(Icons.Rounded.Speed, contentDescription = null, modifier = Modifier.size(14.dp))
            Text("HUD", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
        }

        RDCapsuleButton(
            onClick = { controller.openSheet(SessionSheetKind.CLIPBOARD) },
            enabled = controller.hasPeerChannel,
            tone = if (state.clipboardSyncEnabled && controller.hasPeerChannel) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
        ) {
            Icon(Icons.Rounded.ContentPaste, contentDescription = null, modifier = Modifier.size(14.dp))
            Text("剪贴板", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
        }

        Box {
            RDCapsuleButton(
                onClick = { onPowerMenuExpandedChange(true) },
                enabled = controller.hasPeerChannel,
            ) {
                Icon(Icons.Rounded.PowerSettingsNew, contentDescription = null, modifier = Modifier.size(14.dp))
                Text("电源", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
            }
            PowerDropdownMenu(
                expanded = powerMenuExpanded,
                onDismissRequest = { onPowerMenuExpandedChange(false) },
                controller = controller,
            )
        }

        RDCapsuleButton(onClick = { controller.openSheet(SessionSheetKind.HELP) }) {
            Icon(Icons.Rounded.HelpOutline, contentDescription = "手势指南", modifier = Modifier.size(14.dp))
        }

        RDCapsuleButton(
            onClick = { controller.cancelAndDisconnect() },
            tone = RDCapsuleTone.DANGER,
        ) {
            Icon(Icons.Rounded.Close, contentDescription = null, modifier = Modifier.size(14.dp))
            Text("断开", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
        }
    }

    // Row 3: Original Screenshot, Instant Replay (30/60/120s), Manual MP4 Recording
    val streamConnected = state.activeSession != null && !state.showStatusCard
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .horizontalScroll(rememberScrollState()),
        horizontalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        RDCapsuleButton(
            onClick = {
                controller.captureOriginalScreenshot()
                onCollapse()
            },
            enabled = streamConnected && !state.isScreenshotExporting,
        ) {
            Icon(Icons.Rounded.PhotoCamera, contentDescription = null, modifier = Modifier.size(14.dp))
            Text(
                text = if (state.isScreenshotExporting) "截图中…" else "原画截图",
                fontSize = 12.sp,
                fontWeight = FontWeight.SemiBold,
            )
        }

        Box {
            RDCapsuleButton(
                onClick = { onReplayMenuExpandedChange(true) },
                enabled = streamConnected && !state.isReplayExporting,
                tone = if (state.replayBufferEnabled) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
            ) {
                Icon(Icons.Rounded.Replay, contentDescription = null, modifier = Modifier.size(14.dp))
                Text(
                    text = when {
                        state.isReplayExporting -> "保存回放中…"
                        state.replayBufferEnabled -> "保存回放 ${state.replayDurationSeconds}s"
                        else -> "即时回放"
                    },
                    fontSize = 12.sp,
                    fontWeight = FontWeight.SemiBold,
                )
            }
            ReplayDropdownMenu(
                expanded = replayMenuExpanded,
                onDismissRequest = { onReplayMenuExpandedChange(false) },
                state = state,
                controller = controller,
            )
        }

        RDCapsuleButton(
            onClick = { controller.toggleRecording() },
            enabled = streamConnected && !state.isRecordingStopping,
            tone = if (state.isRecording) RDCapsuleTone.DANGER else RDCapsuleTone.NORMAL,
        ) {
            if (state.isRecording) {
                Box(
                    modifier = Modifier
                        .size(8.dp)
                        .clip(CircleShape)
                        .background(Color.White),
                )
                Text(
                    text = if (state.isRecordingStopping) {
                        "保存中…"
                    } else {
                        "停止 ${MediaExportStore.formatDurationClock(state.recordingDurationMs)}"
                    },
                    fontSize = 12.sp,
                    fontWeight = FontWeight.Bold,
                    fontFamily = FontFamily.Monospace,
                )
            } else {
                Icon(
                    imageVector = Icons.Rounded.FiberManualRecord,
                    contentDescription = null,
                    tint = Color(0xFFFF453A),
                    modifier = Modifier.size(14.dp),
                )
                Text("开始录制", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
            }
        }
    }
}

@Composable
private fun ExpandedSideDrawerGrid(
    state: RemoteSessionUiState,
    controller: RemoteSessionController,
    isPortraitSessionMode: Boolean,
    powerMenuExpanded: Boolean,
    onPowerMenuExpandedChange: (Boolean) -> Unit,
    replayMenuExpanded: Boolean,
    onReplayMenuExpandedChange: (Boolean) -> Unit,
    onTogglePortraitMode: () -> Unit,
    onCollapse: () -> Unit,
) {
    val drawerButtonPadding = PaddingValues(horizontal = 8.dp, vertical = 7.dp)

    Column(
        modifier = Modifier.fillMaxWidth(),
        verticalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        // Row 1: Touch Mode | Orientation
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            RDCapsuleButton(
                onClick = { controller.toggleTouchMode() },
                tone = RDCapsuleTone.ACTIVE,
                contentPadding = drawerButtonPadding,
                modifier = Modifier.weight(1f),
            ) {
                Icon(
                    imageVector = if (state.touchMode == VmTouchMode.TRACKPAD) Icons.Rounded.Mouse else Icons.Rounded.TouchApp,
                    contentDescription = null,
                    modifier = Modifier.size(14.dp),
                )
                Text(
                    text = state.touchMode.displayName,
                    fontSize = 11.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }

            RDCapsuleButton(
                onClick = onTogglePortraitMode,
                contentPadding = drawerButtonPadding,
                modifier = Modifier.weight(1f),
            ) {
                Icon(Icons.Rounded.ScreenRotation, contentDescription = null, modifier = Modifier.size(14.dp))
                Text(
                    text = if (isPortraitSessionMode) "切横屏" else "切竖屏",
                    fontSize = 11.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }

        // Row 2: Privacy | Power
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            RDCapsuleButton(
                onClick = { controller.openSheet(SessionSheetKind.PRIVACY) },
                tone = if (state.privacyEnabled == true) RDCapsuleTone.WARNING else RDCapsuleTone.NORMAL,
                contentPadding = drawerButtonPadding,
                modifier = Modifier.weight(1f),
            ) {
                Icon(
                    imageVector = if (state.privacyEnabled == true) Icons.Rounded.VisibilityOff else Icons.Rounded.Visibility,
                    contentDescription = null,
                    modifier = Modifier.size(14.dp),
                )
                Text(if (state.privacyEnabled == true) "防窥中" else "防窥", fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
            }

            Box(modifier = Modifier.weight(1f)) {
                RDCapsuleButton(
                    onClick = { onPowerMenuExpandedChange(true) },
                    enabled = controller.hasPeerChannel,
                    contentPadding = drawerButtonPadding,
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Icon(Icons.Rounded.PowerSettingsNew, contentDescription = null, modifier = Modifier.size(14.dp))
                    Text("电源", fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
                }
                PowerDropdownMenu(
                    expanded = powerMenuExpanded,
                    onDismissRequest = { onPowerMenuExpandedChange(false) },
                    controller = controller,
                )
            }
        }

        // Row 3: Keyboard | Hotkeys
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            RDCapsuleButton(
                onClick = {
                    val willOpen = !state.isImeKeyboardActive
                    controller.toggleImeKeyboard()
                    if (willOpen) onCollapse()
                },
                tone = if (state.isImeKeyboardActive) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
                contentPadding = drawerButtonPadding,
                modifier = Modifier.weight(1f),
            ) {
                Icon(Icons.Rounded.Keyboard, contentDescription = null, modifier = Modifier.size(14.dp))
                Text("键盘", fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
            }

            RDCapsuleButton(
                onClick = {
                    val willOpen = !state.isHotkeyStripVisible
                    controller.toggleHotkeyStrip()
                    if (willOpen) onCollapse()
                },
                tone = if (state.isHotkeyStripVisible) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
                contentPadding = drawerButtonPadding,
                modifier = Modifier.weight(1f),
            ) {
                Icon(Icons.Rounded.KeyboardCommandKey, contentDescription = null, modifier = Modifier.size(14.dp))
                Text("快捷键", fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
            }
        }

        // Row 4: Quality | Sound/Mute
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            RDCapsuleButton(
                onClick = { controller.openSheet(SessionSheetKind.QUALITY) },
                contentPadding = drawerButtonPadding,
                modifier = Modifier.weight(1f),
            ) {
                Icon(Icons.Rounded.Tune, contentDescription = null, modifier = Modifier.size(14.dp))
                Text(
                    text = state.qualitySummaryLabel,
                    fontSize = 11.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }

            RDCapsuleButton(
                onClick = { controller.toggleMute() },
                tone = if (state.isMuted) RDCapsuleTone.WARNING else RDCapsuleTone.NORMAL,
                contentPadding = drawerButtonPadding,
                modifier = Modifier.weight(1f),
            ) {
                Icon(
                    imageVector = if (state.isMuted) Icons.Rounded.VolumeOff else Icons.Rounded.VolumeUp,
                    contentDescription = null,
                    modifier = Modifier.size(14.dp),
                )
                Text(if (state.isMuted) "静音" else "声音", fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
            }
        }

        // Row 5: HUD | Clipboard
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            RDCapsuleButton(
                onClick = { controller.toggleHud() },
                tone = if (state.isHudVisible) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
                contentPadding = drawerButtonPadding,
                modifier = Modifier.weight(1f),
            ) {
                Icon(Icons.Rounded.Speed, contentDescription = null, modifier = Modifier.size(14.dp))
                Text("HUD", fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
            }

            RDCapsuleButton(
                onClick = { controller.openSheet(SessionSheetKind.CLIPBOARD) },
                enabled = controller.hasPeerChannel,
                tone = if (state.clipboardSyncEnabled && controller.hasPeerChannel) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
                contentPadding = drawerButtonPadding,
                modifier = Modifier.weight(1f),
            ) {
                Icon(Icons.Rounded.ContentPaste, contentDescription = null, modifier = Modifier.size(14.dp))
                Text("剪贴板", fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
            }
        }

        // Row 6: Screenshot | Instant Replay (30/60/120s)
        val streamConnected = state.activeSession != null && !state.showStatusCard
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            RDCapsuleButton(
                onClick = {
                    controller.captureOriginalScreenshot()
                    onCollapse()
                },
                enabled = streamConnected && !state.isScreenshotExporting,
                contentPadding = drawerButtonPadding,
                modifier = Modifier.weight(1f),
            ) {
                Icon(Icons.Rounded.PhotoCamera, contentDescription = null, modifier = Modifier.size(14.dp))
                Text(
                    text = if (state.isScreenshotExporting) "截图中…" else "原画截图",
                    fontSize = 11.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }

            Box(modifier = Modifier.weight(1f)) {
                RDCapsuleButton(
                    onClick = { onReplayMenuExpandedChange(true) },
                    enabled = streamConnected && !state.isReplayExporting,
                    tone = if (state.replayBufferEnabled) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
                    contentPadding = drawerButtonPadding,
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Icon(Icons.Rounded.Replay, contentDescription = null, modifier = Modifier.size(14.dp))
                    Text(
                        text = when {
                            state.isReplayExporting -> "导出中…"
                            state.replayBufferEnabled -> "回放 ${state.replayDurationSeconds}s"
                            else -> "即时回放"
                        },
                        fontSize = 11.5.sp,
                        fontWeight = FontWeight.SemiBold,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
                ReplayDropdownMenu(
                    expanded = replayMenuExpanded,
                    onDismissRequest = { onReplayMenuExpandedChange(false) },
                    state = state,
                    controller = controller,
                )
            }
        }

        // Row 7: Manual MP4 Recording (full width with live red dot timer)
        RDCapsuleButton(
            onClick = { controller.toggleRecording() },
            enabled = streamConnected && !state.isRecordingStopping,
            tone = if (state.isRecording) RDCapsuleTone.DANGER else RDCapsuleTone.NORMAL,
            contentPadding = drawerButtonPadding,
            modifier = Modifier.fillMaxWidth(),
        ) {
            if (state.isRecording) {
                Box(
                    modifier = Modifier
                        .size(8.dp)
                        .clip(CircleShape)
                        .background(Color.White),
                )
                Text(
                    text = if (state.isRecordingStopping) {
                        "正在保存录制 MP4…"
                    } else {
                        "停止录制 · ${MediaExportStore.formatDurationClock(state.recordingDurationMs)}"
                    },
                    fontSize = 11.5.sp,
                    fontWeight = FontWeight.Bold,
                    fontFamily = FontFamily.Monospace,
                    maxLines = 1,
                )
            } else {
                Icon(
                    imageVector = Icons.Rounded.FiberManualRecord,
                    contentDescription = null,
                    tint = Color(0xFFFF453A),
                    modifier = Modifier.size(14.dp),
                )
                Text("开始录制 (MP4)", fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
            }
        }

        // Row 8 (+ Row 9 if Zoom Reset is shown): Zoom Reset, Help, Disconnect
        if (state.currentZoomScale > 1.03f) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                RDCapsuleButton(
                    onClick = { controller.hostView?.resetZoom() },
                    tone = RDCapsuleTone.WARNING,
                    contentPadding = drawerButtonPadding,
                    modifier = Modifier.weight(1f),
                ) {
                    Text(
                        text = String.format("重置 %.1fx", state.currentZoomScale),
                        fontSize = 11.5.sp,
                        fontWeight = FontWeight.SemiBold,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }

                RDCapsuleButton(
                    onClick = { controller.openSheet(SessionSheetKind.HELP) },
                    contentPadding = drawerButtonPadding,
                    modifier = Modifier.weight(1f),
                ) {
                    Icon(Icons.Rounded.HelpOutline, contentDescription = "手势指南", modifier = Modifier.size(14.dp))
                    Text("帮助", fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
                }
            }

            RDCapsuleButton(
                onClick = { controller.cancelAndDisconnect() },
                tone = RDCapsuleTone.DANGER,
                contentPadding = drawerButtonPadding,
                modifier = Modifier.fillMaxWidth(),
            ) {
                Icon(Icons.Rounded.Close, contentDescription = null, modifier = Modifier.size(14.dp))
                Text("断开", fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
            }
        } else {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                RDCapsuleButton(
                    onClick = { controller.openSheet(SessionSheetKind.HELP) },
                    contentPadding = drawerButtonPadding,
                    modifier = Modifier.weight(1f),
                ) {
                    Icon(Icons.Rounded.HelpOutline, contentDescription = "手势指南", modifier = Modifier.size(14.dp))
                    Text("帮助", fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
                }

                RDCapsuleButton(
                    onClick = { controller.cancelAndDisconnect() },
                    tone = RDCapsuleTone.DANGER,
                    contentPadding = drawerButtonPadding,
                    modifier = Modifier.weight(1f),
                ) {
                    Icon(Icons.Rounded.Close, contentDescription = null, modifier = Modifier.size(14.dp))
                    Text("断开", fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
                }
            }
        }
    }
}

@Composable
private fun PowerDropdownMenu(
    expanded: Boolean,
    onDismissRequest: () -> Unit,
    controller: RemoteSessionController,
) {
    DropdownMenu(
        expanded = expanded,
        onDismissRequest = onDismissRequest,
        modifier = Modifier.background(Color(0xFF242426)),
    ) {
        DropdownMenuItem(
            text = { Text("锁定远程屏幕", color = Color(0xFFF5F5F7)) },
            leadingIcon = { Icon(Icons.Rounded.Lock, contentDescription = null, tint = Color(0xFFF5F5F7)) },
            onClick = {
                onDismissRequest()
                controller.requestPowerAction("lock", "锁定远程屏幕")
            },
        )
        DropdownMenuItem(
            text = { Text("重启远程电脑", color = Color(0xFFFF453A)) },
            leadingIcon = { Icon(Icons.Rounded.RestartAlt, contentDescription = null, tint = Color(0xFFFF453A)) },
            onClick = {
                onDismissRequest()
                controller.requestPowerAction("restart", "重启远程电脑")
            },
        )
        DropdownMenuItem(
            text = { Text("关闭远程电脑", color = Color(0xFFFF453A)) },
            leadingIcon = { Icon(Icons.Rounded.PowerSettingsNew, contentDescription = null, tint = Color(0xFFFF453A)) },
            onClick = {
                onDismissRequest()
                controller.requestPowerAction("shutdown", "关闭远程电脑")
            },
        )
    }
}

@Composable
private fun ReplayDropdownMenu(
    expanded: Boolean,
    onDismissRequest: () -> Unit,
    state: RemoteSessionUiState,
    controller: RemoteSessionController,
) {
    DropdownMenu(
        expanded = expanded,
        onDismissRequest = onDismissRequest,
        modifier = Modifier.background(Color(0xFF242426)),
    ) {
        if (state.replayBufferEnabled) {
            DropdownMenuItem(
                text = {
                    Text(
                        text = "立即保存回放（最近 ${state.replayDurationSeconds}s）",
                        color = Color(0xFF4DA3FF),
                        fontWeight = FontWeight.Bold,
                    )
                },
                leadingIcon = {
                    Icon(Icons.Rounded.Replay, contentDescription = null, tint = Color(0xFF4DA3FF))
                },
                onClick = {
                    onDismissRequest()
                    controller.saveInstantReplay()
                },
            )
            HorizontalDivider(color = Color.White.copy(alpha = 0.10f))
        }

        for (seconds in ReplaySettingsPolicy.SUPPORTED_DURATIONS) {
            val selected = state.replayBufferEnabled && state.replayDurationSeconds == seconds
            DropdownMenuItem(
                text = {
                    Text(
                        text = if (state.replayBufferEnabled) {
                            "回放时长：${seconds} 秒"
                        } else {
                            "开启即时回放（${seconds} 秒）"
                        },
                        color = if (selected) Color(0xFF4DA3FF) else Color(0xFFF5F5F7),
                        fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal,
                    )
                },
                trailingIcon = if (selected) {
                    { Icon(Icons.Rounded.Check, contentDescription = null, tint = Color(0xFF4DA3FF), modifier = Modifier.size(16.dp)) }
                } else {
                    null
                },
                onClick = {
                    onDismissRequest()
                    controller.setReplayConfig(enabled = true, durationSeconds = seconds)
                },
            )
        }

        if (state.replayBufferEnabled) {
            HorizontalDivider(color = Color.White.copy(alpha = 0.10f))
            DropdownMenuItem(
                text = { Text("关闭回放缓冲", color = Color(0xFFFF9F0A)) },
                leadingIcon = {
                    Icon(Icons.Rounded.StopCircle, contentDescription = null, tint = Color(0xFFFF9F0A))
                },
                onClick = {
                    onDismissRequest()
                    controller.setReplayConfig(enabled = false)
                },
            )
        }
    }
}

@Composable
private fun IntrusionAlertBanner(
    alert: PrivacyIntrusionAlert,
    onOpenPrivacy: () -> Unit,
    onDismiss: () -> Unit,
) {
    val isCritical = alert.severity == PrivacyAlertSeverity.CRITICAL
    val bgColor = if (isCritical) Color(0xFF3A1014).copy(alpha = 0.96f) else Color(0xFF2D1E08).copy(alpha = 0.95f)
    val borderColor = if (isCritical) Color(0xFFFF453A) else Color(0xFFFF9F0A)
    val accentColor = if (isCritical) Color(0xFFFF6961) else Color(0xFFFFB340)

    Surface(
        modifier = Modifier.widthIn(max = 520.dp),
        shape = RoundedCornerShape(14.dp),
        color = bgColor,
        border = BorderStroke(1.25.dp, borderColor),
        shadowElevation = 10.dp,
    ) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 12.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Icon(
                imageVector = if (isCritical) Icons.Rounded.GppBad else Icons.Rounded.Warning,
                contentDescription = null,
                tint = accentColor,
                modifier = Modifier.size(22.dp),
            )
            Column(
                modifier = Modifier.weight(1f),
                verticalArrangement = Arrangement.spacedBy(2.dp),
            ) {
                Text(
                    text = alert.title,
                    fontSize = 13.sp,
                    fontWeight = FontWeight.Bold,
                    color = Color(0xFFF5F5F7),
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                )
                Text(
                    text = alert.detail,
                    fontSize = 11.5.sp,
                    color = Color(0xFFD1D1D6),
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                RDCapsuleButton(
                    onClick = onOpenPrivacy,
                    tone = if (isCritical) RDCapsuleTone.DANGER else RDCapsuleTone.WARNING,
                    contentPadding = PaddingValues(horizontal = 9.dp, vertical = 5.dp),
                ) {
                    Text("防窥", fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold)
                }
                RDCapsuleButton(
                    onClick = onDismiss,
                    contentPadding = PaddingValues(horizontal = 8.dp, vertical = 5.dp),
                ) {
                    Icon(Icons.Rounded.Close, contentDescription = "关闭告警", modifier = Modifier.size(14.dp))
                }
            }
        }
    }
}

@Composable
private fun MobileShortcutKeyboardPanel(
    activeTab: MobileKeyboardTab,
    sticky: AndroidStickyModifiers,
    isLandscape: Boolean,
    maxPanelHeight: Dp,
    onSelectTab: (MobileKeyboardTab) -> Unit,
    onToggleCtrl: () -> Unit,
    onToggleAlt: () -> Unit,
    onToggleShift: () -> Unit,
    onToggleWin: () -> Unit,
    onClearSticky: () -> Unit,
    onSendCombo: (MobileKeyDescriptor) -> Unit,
    onSendFunctionKey: (MobileKeyDescriptor) -> Unit,
    onSwitchToSystemKeyboard: () -> Unit,
    onClose: () -> Unit,
) {
    val bodyScrollState = rememberScrollState()
    LaunchedEffect(activeTab) {
        bodyScrollState.scrollTo(0)
    }

    Surface(
        modifier = Modifier
            .widthIn(max = 640.dp)
            .fillMaxWidth()
            .heightIn(max = maxPanelHeight)
            .clickable(
                interactionSource = remember { MutableInteractionSource() },
                indication = null,
                onClick = {},
            ),
        shape = RoundedCornerShape(18.dp),
        color = Color(0xFF161618).copy(alpha = 0.94f),
        border = BorderStroke(1.dp, Color.White.copy(alpha = 0.16f)),
        shadowElevation = 14.dp,
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 10.dp, vertical = 8.dp),
            verticalArrangement = Arrangement.spacedBy(7.dp),
        ) {
            KeyboardPanelHeader(
                activeTab = activeTab,
                sticky = sticky,
                isLandscape = isLandscape,
                onSelectTab = onSelectTab,
                onToggleCtrl = onToggleCtrl,
                onToggleAlt = onToggleAlt,
                onToggleShift = onToggleShift,
                onToggleWin = onToggleWin,
                onClearSticky = onClearSticky,
                onSwitchToSystemKeyboard = onSwitchToSystemKeyboard,
                onClose = onClose,
            )

            HorizontalDivider(color = Color.White.copy(alpha = 0.10f))

            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .weight(1f, fill = false)
                    .verticalScroll(bodyScrollState),
            ) {
                when (activeTab) {
                    MobileKeyboardTab.COMBOS -> ShortcutCombosTabContent(
                        isLandscape = isLandscape,
                        onSendCombo = onSendCombo,
                    )
                    MobileKeyboardTab.FUNCTION_KEYS -> FunctionKeysTabContent(
                        isLandscape = isLandscape,
                        sticky = sticky,
                        onSendFunctionKey = onSendFunctionKey,
                    )
                }
            }
        }
    }
}

@Composable
private fun KeyboardPanelHeader(
    activeTab: MobileKeyboardTab,
    sticky: AndroidStickyModifiers,
    isLandscape: Boolean,
    onSelectTab: (MobileKeyboardTab) -> Unit,
    onToggleCtrl: () -> Unit,
    onToggleAlt: () -> Unit,
    onToggleShift: () -> Unit,
    onToggleWin: () -> Unit,
    onClearSticky: () -> Unit,
    onSwitchToSystemKeyboard: () -> Unit,
    onClose: () -> Unit,
) {
    if (isLandscape) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            KeyboardTabSwitcher(
                activeTab = activeTab,
                onSelectTab = onSelectTab,
            )

            Row(
                modifier = Modifier
                    .weight(1f)
                    .horizontalScroll(rememberScrollState()),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(5.dp),
            ) {
                StickyModifierChipRow(
                    sticky = sticky,
                    onToggleCtrl = onToggleCtrl,
                    onToggleAlt = onToggleAlt,
                    onToggleShift = onToggleShift,
                    onToggleWin = onToggleWin,
                    onClearSticky = onClearSticky,
                )
            }

            SystemKeyboardSwitchButton(onClick = onSwitchToSystemKeyboard)
            PanelCloseButton(onClick = onClose)
        }
    } else {
        Column(
            modifier = Modifier.fillMaxWidth(),
            verticalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                KeyboardTabSwitcher(
                    activeTab = activeTab,
                    onSelectTab = onSelectTab,
                )
                Spacer(Modifier.weight(1f))
                SystemKeyboardSwitchButton(onClick = onSwitchToSystemKeyboard)
                PanelCloseButton(onClick = onClose)
            }

            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(5.dp),
            ) {
                Text(
                    text = "修饰键",
                    fontSize = 11.sp,
                    fontWeight = FontWeight.Medium,
                    color = Color(0xFF98989D),
                    modifier = Modifier.padding(end = 2.dp),
                )
                StickyModifierChipRow(
                    sticky = sticky,
                    onToggleCtrl = onToggleCtrl,
                    onToggleAlt = onToggleAlt,
                    onToggleShift = onToggleShift,
                    onToggleWin = onToggleWin,
                    onClearSticky = onClearSticky,
                )
            }
        }
    }
}

@Composable
private fun KeyboardTabSwitcher(
    activeTab: MobileKeyboardTab,
    onSelectTab: (MobileKeyboardTab) -> Unit,
) {
    Surface(
        shape = RoundedCornerShape(10.dp),
        color = Color.White.copy(alpha = 0.07f),
        border = BorderStroke(1.dp, Color.White.copy(alpha = 0.10f)),
    ) {
        Row(
            modifier = Modifier.padding(2.dp),
            horizontalArrangement = Arrangement.spacedBy(2.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            for (tab in MobileKeyboardTab.entries) {
                val selected = tab == activeTab
                Surface(
                    onClick = { onSelectTab(tab) },
                    shape = RoundedCornerShape(8.dp),
                    color = if (selected) Color(0xFF0A84FF).copy(alpha = 0.92f) else Color.Transparent,
                    contentColor = if (selected) Color.White else Color(0xFFD1D1D6),
                ) {
                    Text(
                        text = tab.title,
                        fontSize = 11.5.sp,
                        fontWeight = FontWeight.SemiBold,
                        maxLines = 1,
                        softWrap = false,
                        modifier = Modifier.padding(horizontal = 10.dp, vertical = 5.dp),
                    )
                }
            }
        }
    }
}

@Composable
private fun StickyModifierChipRow(
    sticky: AndroidStickyModifiers,
    onToggleCtrl: () -> Unit,
    onToggleAlt: () -> Unit,
    onToggleShift: () -> Unit,
    onToggleWin: () -> Unit,
    onClearSticky: () -> Unit,
) {
    StickyModifierChip("Ctrl", sticky.ctrl, onToggleCtrl)
    StickyModifierChip("Alt", sticky.alt, onToggleAlt)
    StickyModifierChip("Shift", sticky.shift, onToggleShift)
    StickyModifierChip("Win", sticky.win, onToggleWin)
    if (sticky.hasAny) {
        Surface(
            onClick = onClearSticky,
            shape = RoundedCornerShape(8.dp),
            color = Color(0xFFFF9F0A).copy(alpha = 0.18f),
            contentColor = Color(0xFFFF9F0A),
            border = BorderStroke(1.dp, Color(0xFFFF9F0A).copy(alpha = 0.40f)),
        ) {
            Row(
                modifier = Modifier.padding(horizontal = 7.dp, vertical = 4.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(3.dp),
            ) {
                Icon(
                    imageVector = Icons.Rounded.Close,
                    contentDescription = "清除修饰键",
                    modifier = Modifier.size(12.dp),
                )
                Text(
                    text = "清除",
                    fontSize = 11.sp,
                    fontWeight = FontWeight.SemiBold,
                    maxLines = 1,
                    softWrap = false,
                )
            }
        }
    }
}

@Composable
private fun StickyModifierChip(
    title: String,
    active: Boolean,
    onClick: () -> Unit,
) {
    RDCapsuleButton(
        onClick = onClick,
        tone = if (active) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
        contentPadding = PaddingValues(horizontal = 8.dp, vertical = 4.dp),
    ) {
        Text(
            text = title,
            fontSize = 11.sp,
            fontWeight = FontWeight.SemiBold,
            fontFamily = FontFamily.Monospace,
            maxLines = 1,
            softWrap = false,
        )
    }
}

@Composable
private fun SystemKeyboardSwitchButton(onClick: () -> Unit) {
    RDCapsuleButton(
        onClick = onClick,
        contentPadding = PaddingValues(horizontal = 8.dp, vertical = 5.dp),
    ) {
        Icon(
            imageVector = Icons.Rounded.Keyboard,
            contentDescription = null,
            modifier = Modifier.size(13.dp),
        )
        Text(
            text = "系统键盘",
            fontSize = 11.sp,
            fontWeight = FontWeight.SemiBold,
            maxLines = 1,
            softWrap = false,
        )
    }
}

@Composable
private fun PanelCloseButton(onClick: () -> Unit) {
    Surface(
        onClick = onClick,
        shape = CircleShape,
        color = Color.White.copy(alpha = 0.10f),
        contentColor = Color(0xFFD1D1D6),
        border = BorderStroke(1.dp, Color.White.copy(alpha = 0.14f)),
    ) {
        Box(
            contentAlignment = Alignment.Center,
            modifier = Modifier.size(28.dp),
        ) {
            Icon(
                imageVector = Icons.Rounded.ExpandMore,
                contentDescription = "收起快捷键盘",
                modifier = Modifier.size(18.dp),
            )
        }
    }
}

@Composable
private fun ShortcutCombosTabContent(
    isLandscape: Boolean,
    onSendCombo: (MobileKeyDescriptor) -> Unit,
) {
    val columns = MobileKeyboardPanelPolicy.comboColumns(isLandscape)

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(bottom = 2.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        for (group in MobileKeyboardPanelPolicy.shortcutSections) {
            Column(
                modifier = Modifier.fillMaxWidth(),
                verticalArrangement = Arrangement.spacedBy(5.dp),
            ) {
                Text(
                    text = group.section.title,
                    fontSize = 11.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = Color(0xFF98989D),
                    modifier = Modifier.padding(horizontal = 2.dp),
                )

                val rows = group.items.chunked(columns)
                for (rowItems in rows) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                    ) {
                        for (item in rowItems) {
                            ShortcutComboCard(
                                descriptor = item,
                                compact = isLandscape,
                                onClick = { onSendCombo(item) },
                                modifier = Modifier.weight(1f),
                            )
                        }
                        repeat(columns - rowItems.size) {
                            Spacer(Modifier.weight(1f))
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun ShortcutComboCard(
    descriptor: MobileKeyDescriptor,
    compact: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val isSecurityCombo = descriptor.nativeHotkeyId == MobileKeyboardPanelPolicy.NATIVE_HOTKEY_CTRL_ALT_DEL
    val cardBg = if (isSecurityCombo) {
        Color(0xFFFF9F0A).copy(alpha = 0.12f)
    } else {
        Color.White.copy(alpha = 0.08f)
    }
    val cardBorder = if (isSecurityCombo) {
        Color(0xFFFF9F0A).copy(alpha = 0.30f)
    } else {
        Color.White.copy(alpha = 0.12f)
    }

    Surface(
        onClick = onClick,
        modifier = modifier.height(if (compact) 44.dp else 48.dp),
        shape = RoundedCornerShape(10.dp),
        color = cardBg,
        border = BorderStroke(1.dp, cardBorder),
    ) {
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(horizontal = 6.dp, vertical = 4.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.Center,
        ) {
            Text(
                text = descriptor.label,
                fontSize = if (compact) 11.5.sp else 12.sp,
                fontWeight = FontWeight.SemiBold,
                color = Color(0xFFF5F5F7),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Text(
                text = descriptor.keycapSubtitle,
                fontSize = 9.5.sp,
                fontWeight = FontWeight.Medium,
                fontFamily = FontFamily.Monospace,
                color = if (isSecurityCombo) Color(0xFFFFB340) else Color(0xFF98989D),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
}

@Composable
private fun FunctionKeysTabContent(
    isLandscape: Boolean,
    sticky: AndroidStickyModifiers,
    onSendFunctionKey: (MobileKeyDescriptor) -> Unit,
) {
    val fColumns = MobileKeyboardPanelPolicy.functionKeyColumns(isLandscape)

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(bottom = 2.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        if (isLandscape) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(
                    modifier = Modifier.weight(1f),
                    verticalArrangement = Arrangement.spacedBy(5.dp),
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(5.dp),
                    ) {
                        for (key in MobileKeyboardPanelPolicy.primarySystemKeys) {
                            FunctionKeyCap(
                                label = key.label,
                                compact = true,
                                onClick = { onSendFunctionKey(key) },
                                modifier = Modifier.weight(1f),
                            )
                        }
                    }

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(5.dp),
                    ) {
                        for (key in MobileKeyboardPanelPolicy.navigationKeys) {
                            FunctionKeyCap(
                                label = key.label,
                                compact = true,
                                onClick = { onSendFunctionKey(key) },
                                modifier = Modifier.weight(1f),
                            )
                        }
                    }

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(5.dp),
                    ) {
                        FunctionKeyCap(
                            label = MobileKeyboardPanelPolicy.spaceKey.label,
                            subtitle = MobileKeyboardPanelPolicy.spaceKey.keycapSubtitle,
                            compact = true,
                            onClick = { onSendFunctionKey(MobileKeyboardPanelPolicy.spaceKey) },
                            modifier = Modifier.weight(1.35f),
                        )
                        FunctionKeyCap(
                            label = MobileKeyboardPanelPolicy.backspaceKey.label,
                            subtitle = "⌫",
                            compact = true,
                            onClick = { onSendFunctionKey(MobileKeyboardPanelPolicy.backspaceKey) },
                            modifier = Modifier.weight(1f),
                        )
                        FunctionKeyCap(
                            label = MobileKeyboardPanelPolicy.enterKey.label,
                            subtitle = "↵",
                            compact = true,
                            accent = true,
                            onClick = { onSendFunctionKey(MobileKeyboardPanelPolicy.enterKey) },
                            modifier = Modifier.weight(1.1f),
                        )
                    }
                }

                InvertedTArrowCluster(
                    compact = true,
                    onSendFunctionKey = onSendFunctionKey,
                    modifier = Modifier.width(156.dp),
                )
            }
        } else {
            val topSystemRow = MobileKeyboardPanelPolicy.primarySystemKeys.take(5)
            val secondNavRow = listOf(MobileKeyboardPanelPolicy.primarySystemKeys.last()) +
                MobileKeyboardPanelPolicy.navigationKeys

            Column(
                modifier = Modifier.fillMaxWidth(),
                verticalArrangement = Arrangement.spacedBy(5.dp),
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(5.dp),
                ) {
                    for (key in topSystemRow) {
                        FunctionKeyCap(
                            label = key.label,
                            compact = false,
                            onClick = { onSendFunctionKey(key) },
                            modifier = Modifier.weight(1f),
                        )
                    }
                }

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(5.dp),
                ) {
                    for (key in secondNavRow) {
                        FunctionKeyCap(
                            label = key.label,
                            compact = false,
                            onClick = { onSendFunctionKey(key) },
                            modifier = Modifier.weight(1f),
                        )
                    }
                }
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(
                    modifier = Modifier.weight(1f),
                    verticalArrangement = Arrangement.spacedBy(5.dp),
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(5.dp),
                    ) {
                        FunctionKeyCap(
                            label = MobileKeyboardPanelPolicy.backspaceKey.label,
                            subtitle = "⌫",
                            compact = false,
                            onClick = { onSendFunctionKey(MobileKeyboardPanelPolicy.backspaceKey) },
                            modifier = Modifier.weight(1f),
                        )
                        FunctionKeyCap(
                            label = MobileKeyboardPanelPolicy.enterKey.label,
                            subtitle = "↵",
                            compact = false,
                            accent = true,
                            onClick = { onSendFunctionKey(MobileKeyboardPanelPolicy.enterKey) },
                            modifier = Modifier.weight(1f),
                        )
                    }
                    FunctionKeyCap(
                        label = MobileKeyboardPanelPolicy.spaceKey.label,
                        subtitle = MobileKeyboardPanelPolicy.spaceKey.keycapSubtitle,
                        compact = false,
                        onClick = { onSendFunctionKey(MobileKeyboardPanelPolicy.spaceKey) },
                        modifier = Modifier.fillMaxWidth(),
                    )
                }

                InvertedTArrowCluster(
                    compact = false,
                    onSendFunctionKey = onSendFunctionKey,
                    modifier = Modifier.width(156.dp),
                )
            }
        }

        Column(
            modifier = Modifier.fillMaxWidth(),
            verticalArrangement = Arrangement.spacedBy(5.dp),
        ) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 2.dp),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = "功能键 F1–F12",
                    fontSize = 11.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = Color(0xFF98989D),
                )
                if (sticky.hasAny) {
                    Text(
                        text = "修饰键已启用，点击功能键组合发送",
                        fontSize = 10.sp,
                        fontWeight = FontWeight.Medium,
                        color = Color(0xFF4DA3FF),
                    )
                }
            }

            val fRows = MobileKeyboardPanelPolicy.functionKeysF1ToF12.chunked(fColumns)
            for (rowKeys in fRows) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(5.dp),
                ) {
                    for (fKey in rowKeys) {
                        FunctionKeyCap(
                            label = fKey.label,
                            compact = isLandscape,
                            monospace = true,
                            onClick = { onSendFunctionKey(fKey) },
                            modifier = Modifier.weight(1f),
                        )
                    }
                    repeat(fColumns - rowKeys.size) {
                        Spacer(Modifier.weight(1f))
                    }
                }
            }
        }
    }
}

@Composable
private fun InvertedTArrowCluster(
    compact: Boolean,
    onSendFunctionKey: (MobileKeyDescriptor) -> Unit,
    modifier: Modifier = Modifier,
) {
    Surface(
        modifier = modifier,
        shape = RoundedCornerShape(12.dp),
        color = Color.White.copy(alpha = 0.04f),
        border = BorderStroke(1.dp, Color.White.copy(alpha = 0.09f)),
    ) {
        Column(
            modifier = Modifier.padding(5.dp),
            verticalArrangement = Arrangement.spacedBy(5.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(5.dp),
            ) {
                Spacer(Modifier.weight(1f))
                FunctionKeyCap(
                    label = MobileKeyboardPanelPolicy.arrowUp.label,
                    compact = compact,
                    largeSymbol = true,
                    onClick = { onSendFunctionKey(MobileKeyboardPanelPolicy.arrowUp) },
                    modifier = Modifier.weight(1f),
                )
                Spacer(Modifier.weight(1f))
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(5.dp),
            ) {
                FunctionKeyCap(
                    label = MobileKeyboardPanelPolicy.arrowLeft.label,
                    compact = compact,
                    largeSymbol = true,
                    onClick = { onSendFunctionKey(MobileKeyboardPanelPolicy.arrowLeft) },
                    modifier = Modifier.weight(1f),
                )
                FunctionKeyCap(
                    label = MobileKeyboardPanelPolicy.arrowDown.label,
                    compact = compact,
                    largeSymbol = true,
                    onClick = { onSendFunctionKey(MobileKeyboardPanelPolicy.arrowDown) },
                    modifier = Modifier.weight(1f),
                )
                FunctionKeyCap(
                    label = MobileKeyboardPanelPolicy.arrowRight.label,
                    compact = compact,
                    largeSymbol = true,
                    onClick = { onSendFunctionKey(MobileKeyboardPanelPolicy.arrowRight) },
                    modifier = Modifier.weight(1f),
                )
            }
        }
    }
}

@Composable
private fun FunctionKeyCap(
    label: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    subtitle: String? = null,
    compact: Boolean = false,
    accent: Boolean = false,
    monospace: Boolean = false,
    largeSymbol: Boolean = false,
) {
    val bgColor = if (accent) {
        Color(0xFF0A84FF).copy(alpha = 0.24f)
    } else {
        Color.White.copy(alpha = 0.09f)
    }
    val borderColor = if (accent) {
        Color(0xFF4DA3FF).copy(alpha = 0.45f)
    } else {
        Color.White.copy(alpha = 0.13f)
    }
    val textColor = if (accent) Color(0xFF66B2FF) else Color(0xFFF5F5F7)

    Surface(
        onClick = onClick,
        modifier = modifier.height(if (compact) 34.dp else 38.dp),
        shape = RoundedCornerShape(8.dp),
        color = bgColor,
        border = BorderStroke(1.dp, borderColor),
    ) {
        Row(
            modifier = Modifier
                .fillMaxSize()
                .padding(horizontal = 4.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(3.dp, Alignment.CenterHorizontally),
        ) {
            Text(
                text = label,
                fontSize = when {
                    largeSymbol -> 15.sp
                    compact -> 11.sp
                    else -> 11.5.sp
                },
                fontWeight = FontWeight.SemiBold,
                fontFamily = if (monospace) FontFamily.Monospace else FontFamily.Default,
                color = textColor,
                maxLines = 1,
                softWrap = false,
                overflow = TextOverflow.Ellipsis,
            )
            if (subtitle != null) {
                Text(
                    text = subtitle,
                    fontSize = 9.5.sp,
                    fontFamily = FontFamily.Monospace,
                    color = if (accent) Color(0xFF66B2FF).copy(alpha = 0.85f) else Color(0xFF98989D),
                    maxLines = 1,
                    softWrap = false,
                )
            }
        }
    }
}

@Composable
private fun TelemetryHudCard(
    linkHint: String,
    isPublicRelay: Boolean,
    options: StreamOptions,
    metrics: StreamMetrics,
    onApplyBandwidthSaver: (() -> Unit)? = null,
) {
    val mbps = if (metrics.bitrateKbps > 0) metrics.bitrateKbps / 1000.0 else options.bitrateMbps.toDouble()
    val resText = if (metrics.videoWidth > 0 && metrics.videoHeight > 0) {
        "${metrics.videoWidth}×${metrics.videoHeight}"
    } else {
        "${options.width}×${options.height}"
    }
    Surface(
        shape = RoundedCornerShape(12.dp),
        color = Color(0xFF1C1C1E).copy(alpha = 0.84f),
        border = BorderStroke(
            1.dp,
            if (isPublicRelay) Color(0xFFFF9F0A).copy(alpha = 0.45f) else Color.White.copy(alpha = 0.16f),
        ),
    ) {
        Column(
            modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp),
            verticalArrangement = Arrangement.spacedBy(3.dp),
        ) {
            if (isPublicRelay) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    Box(
                        modifier = Modifier
                            .clip(RoundedCornerShape(5.dp))
                            .background(Color(0xFFFF9F0A).copy(alpha = 0.22f))
                            .padding(horizontal = 6.dp, vertical = 2.dp),
                    ) {
                        Text(
                            text = "公共中继 · 带宽受限",
                            fontSize = 10.sp,
                            fontWeight = FontWeight.Bold,
                            color = Color(0xFFFFB340),
                        )
                    }
                    if (onApplyBandwidthSaver != null) {
                        Box(
                            modifier = Modifier
                                .clip(RoundedCornerShape(5.dp))
                                .background(Color.White.copy(alpha = 0.14f))
                                .clickable(onClick = onApplyBandwidthSaver)
                                .padding(horizontal = 6.dp, vertical = 2.dp),
                        ) {
                            Text(
                                text = "省流预设",
                                fontSize = 10.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = Color(0xFFF5F5F7),
                            )
                        }
                    }
                }
            }
            Text(
                text = "$linkHint · $resText",
                fontSize = 11.sp,
                fontWeight = FontWeight.Bold,
                color = Color(0xFFF5F5F7),
            )
            Text(
                text = String.format("FPS: %.1f (收 %.1f) · 丢帧 %d", metrics.renderedFps, metrics.receivedFps, metrics.droppedFrames),
                fontSize = 11.sp,
                fontWeight = FontWeight.SemiBold,
                fontFamily = FontFamily.Monospace,
                color = Color(0xFF30D158),
            )
            Text(
                text = String.format("Decode: %.1f ms · RTT: %s", metrics.decodeTimeMs, if (metrics.rttMs > 0) "${metrics.rttMs}ms" else "--"),
                fontSize = 10.5.sp,
                fontFamily = FontFamily.Monospace,
                color = Color(0xFFD1D1D6),
            )
            Text(
                text = String.format("%s · %.1f Mbps", metrics.codecDisplayName, mbps),
                fontSize = 10.5.sp,
                fontFamily = FontFamily.Monospace,
                color = Color(0xFF98989D),
            )
        }
    }
}

@Composable
private fun CenterStatusCard(
    title: String,
    detail: String,
    showRetry: Boolean,
    onRetry: () -> Unit,
    onExit: () -> Unit,
) {
    Surface(
        modifier = Modifier
            .padding(24.dp)
            .widthIn(max = 380.dp),
        shape = RoundedCornerShape(18.dp),
        color = Color(0xFF1C1C1E).copy(alpha = 0.92f),
        border = BorderStroke(1.dp, Color.White.copy(alpha = 0.18f)),
    ) {
        Column(
            modifier = Modifier.padding(horizontal = 24.dp, vertical = 20.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            if (!showRetry) {
                CircularProgressIndicator(color = Color(0xFF0A84FF))
            }
            Text(
                text = title,
                fontSize = 17.sp,
                fontWeight = FontWeight.Bold,
                color = Color(0xFFF5F5F7),
                textAlign = TextAlign.Center,
            )
            if (detail.isNotEmpty()) {
                Text(
                    text = detail,
                    fontSize = 13.sp,
                    color = Color(0xFF98989D),
                    textAlign = TextAlign.Center,
                )
            }
            Row(
                horizontalArrangement = Arrangement.spacedBy(10.dp),
                modifier = Modifier.padding(top = 4.dp),
            ) {
                if (showRetry) {
                    RDCapsuleButton(
                        onClick = onRetry,
                        tone = RDCapsuleTone.ACTIVE,
                        contentPadding = PaddingValues(horizontal = 14.dp, vertical = 8.dp),
                    ) {
                        Text("重试连接", fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
                    }
                }
                RDCapsuleButton(
                    onClick = onExit,
                    contentPadding = PaddingValues(horizontal = 14.dp, vertical = 8.dp),
                ) {
                    Text(if (showRetry) "退出" else "取消连接", fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
                }
            }
        }
    }
}

@Composable
private fun QualitySheetContent(
    state: RemoteSessionUiState,
    hasPeerChannel: Boolean,
    onUpdateDraft: (StreamOptions) -> Unit,
    onSharpeningChanged: (Int) -> Unit,
    onAutoMatchChanged: (Boolean) -> Unit,
    onRestoreResolution: () -> Unit,
    onApplyReconnect: () -> Unit,
    onClose: () -> Unit,
) {
    val draft = state.draftOptions
    val resChoices = listOf(
        Triple("1280 × 720", 1280, 720),
        Triple("1920 × 1080", 1920, 1080),
        Triple("2560 × 1440", 2560, 1440),
        Triple("2560 × 1600", 2560, 1600),
        Triple("3840 × 2160", 3840, 2160),
    )
    val fpsList = listOf(30, 60, 90, 120)

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 20.dp, vertical = 12.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp),
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            TextButton(onClick = onClose) { Text("关闭", color = Color(0xFF98989D)) }
            Text("实时画质与编码", fontSize = 16.sp, fontWeight = FontWeight.Bold, color = Color(0xFFF5F5F7))
            TextButton(onClick = onApplyReconnect) { Text("应用并重连", color = Color(0xFF0A84FF), fontWeight = FontWeight.SemiBold) }
        }

        Row(
            modifier = Modifier
                .fillMaxWidth()
                .horizontalScroll(rememberScrollState()),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            RDCapsuleButton(onClick = {
                onUpdateDraft(draft.copy(preset = StreamQualityPreset.Custom, width = 1920, height = 1080, fps = 60, bitrateMbps = 22))
            }) { Text("1080p60", fontSize = 12.5.sp) }
            RDCapsuleButton(onClick = { onUpdateDraft(StreamOptions.fromPreset(StreamQualityPreset.Ultra120)) }) {
                Text("1080p120", fontSize = 12.5.sp)
            }
            RDCapsuleButton(onClick = { onUpdateDraft(StreamOptions.fromPreset(StreamQualityPreset.High2K)) }) {
                Text("2K60", fontSize = 12.5.sp)
            }
            RDCapsuleButton(onClick = { onUpdateDraft(StreamOptions.fromPreset(StreamQualityPreset.Saver)) }) {
                Text("省流", fontSize = 12.5.sp)
            }
        }

        Text(state.codecCapabilityHint, fontSize = 12.sp, color = Color(0xFF98989D))

        Text("分辨率", fontSize = 13.sp, color = Color(0xFF98989D))
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .horizontalScroll(rememberScrollState()),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            for ((label, w, h) in resChoices) {
                val sel = draft.width == w && draft.height == h
                RDCapsuleButton(
                    onClick = { onUpdateDraft(draft.copy(preset = StreamQualityPreset.Custom, width = w, height = h)) },
                    tone = if (sel) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
                ) { Text(label, fontSize = 12.sp) }
            }
        }

        Text("帧率", fontSize = 13.sp, color = Color(0xFF98989D))
        Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            for (fps in fpsList) {
                RDCapsuleButton(
                    onClick = { onUpdateDraft(draft.copy(preset = StreamQualityPreset.Custom, fps = fps)) },
                    tone = if (draft.fps == fps) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
                ) { Text("$fps FPS", fontSize = 12.sp) }
            }
        }

        Text("视频编码", fontSize = 13.sp, color = Color(0xFF98989D))
        Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            val codecs = listOf(
                VideoCodecPreference.Auto to "自动",
                VideoCodecPreference.H264 to "H.264",
                VideoCodecPreference.H265 to "HEVC",
                VideoCodecPreference.Av1 to "AV1",
            )
            for ((codec, label) in codecs) {
                RDCapsuleButton(
                    onClick = { onUpdateDraft(draft.copy(preset = StreamQualityPreset.Custom, codec = codec)) },
                    tone = if (draft.codec == codec) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
                ) { Text(label, fontSize = 12.sp) }
            }
        }

        Column {
            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                Text("码率", fontSize = 13.5.sp, color = Color(0xFFF5F5F7))
                Text("${draft.bitrateMbps} Mbps", fontFamily = FontFamily.Monospace, color = Color(0xFF0A84FF))
            }
            Slider(
                value = draft.bitrateMbps.toFloat(),
                onValueChange = { onUpdateDraft(draft.copy(preset = StreamQualityPreset.Custom, bitrateMbps = it.roundToInt())) },
                valueRange = 2f..150f,
                colors = SliderDefaults.colors(thumbColor = Color(0xFF0A84FF), activeTrackColor = Color(0xFF0A84FF)),
            )
        }

        Column {
            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                Text("实时锐化强度（立即生效）", fontSize = 13.5.sp, color = Color(0xFFF5F5F7))
                Text("${draft.sharpeningPercent}%", fontFamily = FontFamily.Monospace, color = Color(0xFF0A84FF))
            }
            Slider(
                value = draft.sharpeningPercent.toFloat(),
                onValueChange = { onSharpeningChanged(it.roundToInt()) },
                valueRange = 0f..100f,
                colors = SliderDefaults.colors(thumbColor = Color(0xFF0A84FF), activeTrackColor = Color(0xFF0A84FF)),
            )
        }

        SheetToggleRow("硬件解码 (MediaCodec)", draft.hardwareDecoding) {
            onUpdateDraft(draft.copy(hardwareDecoding = it))
        }
        SheetToggleRow("Full Range (0-255)", draft.fullColorRange) {
            onUpdateDraft(draft.copy(fullColorRange = it))
        }
        SheetToggleRow("10-bit 色彩", draft.enable10Bit) {
            onUpdateDraft(draft.copy(enable10Bit = it))
        }
        SheetToggleRow("YUV 4:4:4", draft.enableYuv444) {
            onUpdateDraft(draft.copy(enableYuv444 = it))
        }
        if (hasPeerChannel) {
            SheetToggleRow("自动匹配远程分辨率", state.autoMatchResolution, onAutoMatchChanged)
            RDCapsuleButton(onClick = onRestoreResolution) {
                Text("恢复远程主机原分辨率", fontSize = 13.sp)
            }
        }

        Spacer(Modifier.height(16.dp))
    }
}

@Composable
private fun SheetToggleRow(title: String, checked: Boolean, onCheckedChange: (Boolean) -> Unit) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween,
    ) {
        Text(title, fontSize = 13.5.sp, color = Color(0xFFF5F5F7))
        Switch(
            checked = checked,
            onCheckedChange = onCheckedChange,
            colors = SwitchDefaults.colors(checkedTrackColor = Color(0xFF0A84FF)),
        )
    }
}

@Composable
private fun PrivacySheetContent(state: RemoteSessionUiState, controller: RemoteSessionController) {
    val connected = state.activeSession != null && !state.showStatusCard
    val ready = connected && !state.privacyBusy
    val status = when {
        !connected -> "未连接"
        state.privacyBusy -> "处理中…"
        state.privacyEnabled == true -> "已开启"
        state.privacyEnabled == false -> "已关闭"
        else -> "待确认"
    }
    val selectedThemeOption = Privacy2ThemeCatalog.findTheme(state.privacyThemeId)

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 20.dp, vertical = 14.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween,
        ) {
            Text("防窥 2.0 与动态伪装", fontSize = 17.sp, fontWeight = FontWeight.Bold, color = Color(0xFFF5F5F7))
            if (controller.hasPeerChannel) {
                val sseBadgeText = when {
                    !state.sseSupported -> "旧版主机（轮询）"
                    state.sseConnected -> "实时预警在线"
                    else -> "预警通道重连中"
                }
                val sseBadgeColor = when {
                    !state.sseSupported -> Color(0xFF98989D)
                    state.sseConnected -> Color(0xFF30D158)
                    else -> Color(0xFFFF9F0A)
                }
                Box(
                    modifier = Modifier
                        .clip(CircleShape)
                        .background(sseBadgeColor.copy(alpha = 0.16f))
                        .padding(horizontal = 9.dp, vertical = 3.dp),
                ) {
                    Text(
                        text = sseBadgeText,
                        fontSize = 11.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = sseBadgeColor,
                    )
                }
            }
        }

        if (!controller.hasPeerChannel) {
            Text(
                text = "此连接没有设备控制通道。请从同一账号的同步设备列表发起远控。",
                fontSize = 13.5.sp,
                color = Color(0xFFD1D1D6),
            )
            Spacer(Modifier.height(12.dp))
            return@Column
        }

        Text(
            text = "开启后，被控电脑物理屏幕立即切换为防窥遮罩或动态伪装画面，手机仍可正常查看与操作桌面。本地可随时按 Ctrl+Alt+End 紧急解除。",
            fontSize = 13.sp,
            color = Color(0xFF98989D),
        )

        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = "防窥状态 · $status",
                fontSize = 14.sp,
                fontWeight = FontWeight.SemiBold,
                color = if (state.privacyEnabled == true) Color(0xFFFFB340) else Color(0xFFF5F5F7),
                modifier = Modifier.weight(1f),
            )
            TextButton(onClick = controller::refreshPrivacy, enabled = ready) {
                Text("刷新", color = Color(0xFF4DA3FF))
            }
        }
        state.privacyMessage?.let {
            Text(it, color = Color(0xFFFFB340), fontSize = 13.sp, fontWeight = FontWeight.Medium)
        }
        Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            for (target in listOf(true, false)) {
                RDCapsuleButton(
                    onClick = { controller.setPrivacyScreen(target) },
                    enabled = ready && state.privacyEnabled != target,
                    tone = if (target && state.privacyEnabled == true) RDCapsuleTone.WARNING else RDCapsuleTone.NORMAL,
                    modifier = Modifier.weight(1f),
                    contentPadding = PaddingValues(vertical = 11.dp),
                ) {
                    Text(
                        text = if (target) "开启防窥" else "关闭防窥",
                        modifier = Modifier.fillMaxWidth(),
                        textAlign = TextAlign.Center,
                        fontWeight = FontWeight.SemiBold,
                    )
                }
            }
        }

        HorizontalDivider(color = Color.White.copy(alpha = 0.12f))

        // Dynamic Decoy Theme Section (Privacy 2.0)
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween,
        ) {
            Text("远程伪装皮肤热切换", fontSize = 15.sp, fontWeight = FontWeight.Bold, color = Color(0xFFF5F5F7))
            if (state.privacyThemeLoading) {
                Text("同步中…", fontSize = 11.5.sp, color = Color(0xFF98989D))
            }
        }

        if (!state.privacyThemeSupported) {
            Text(
                text = state.privacyThemeStatusMessage ?: "目标主机版本较旧，暂不支持动态防窥伪装皮肤。",
                fontSize = 12.5.sp,
                color = Color(0xFF98989D),
            )
        } else {
            // Backdrop mode chips
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                RDCapsuleButton(
                    onClick = { controller.selectPrivacyBackdropMode(PrivacyBackdropMode.SolidBlack) },
                    tone = if (state.privacyBackdropMode == PrivacyBackdropMode.SolidBlack) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
                ) { Text("纯黑遮罩", fontSize = 12.sp, fontWeight = FontWeight.SemiBold) }

                RDCapsuleButton(
                    onClick = { controller.selectPrivacyBackdropMode(PrivacyBackdropMode.BuiltInTheme) },
                    tone = if (state.privacyBackdropMode == PrivacyBackdropMode.BuiltInTheme) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
                ) { Text("动态伪装皮肤", fontSize = 12.sp, fontWeight = FontWeight.SemiBold) }

                if (state.privacyHasCustomMedia) {
                    RDCapsuleButton(
                        onClick = { controller.selectPrivacyBackdropMode(PrivacyBackdropMode.CustomMedia) },
                        tone = if (state.privacyBackdropMode == PrivacyBackdropMode.CustomMedia) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
                    ) { Text("自定义图/GIF", fontSize = 12.sp, fontWeight = FontWeight.SemiBold) }
                }
            }

            if (state.privacyBackdropMode == PrivacyBackdropMode.BuiltInTheme) {
                // 2x2 grid of the 4 native decoy themes
                val themeRows = Privacy2ThemeCatalog.themes.chunked(2)
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    for (row in themeRows) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            for (theme in row) {
                                val selected = state.privacyThemeId == theme.themeId
                                val icon = when (theme.themeId) {
                                    PrivacyThemeIds.CLOCK_BADGE -> Icons.Rounded.Schedule
                                    PrivacyThemeIds.SYSTEM_UPDATE -> Icons.Rounded.SystemUpdate
                                    PrivacyThemeIds.GEEK_TERMINAL -> Icons.Rounded.Terminal
                                    else -> Icons.Rounded.Timer
                                }
                                Surface(
                                    onClick = { controller.selectPrivacyThemeId(theme.themeId) },
                                    modifier = Modifier.weight(1f),
                                    shape = RoundedCornerShape(12.dp),
                                    color = if (selected) Color(0xFF0A84FF).copy(alpha = 0.22f) else Color.White.copy(alpha = 0.06f),
                                    border = BorderStroke(
                                        1.dp,
                                        if (selected) Color(0xFF4DA3FF) else Color.White.copy(alpha = 0.14f),
                                    ),
                                ) {
                                    Column(
                                        modifier = Modifier.padding(10.dp),
                                        verticalArrangement = Arrangement.spacedBy(4.dp),
                                    ) {
                                        Row(
                                            verticalAlignment = Alignment.CenterVertically,
                                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                                        ) {
                                            Icon(
                                                imageVector = icon,
                                                contentDescription = null,
                                                tint = if (selected) Color(0xFF66B2FF) else Color(0xFFD1D1D6),
                                                modifier = Modifier.size(16.dp),
                                            )
                                            Text(
                                                text = theme.displayName,
                                                fontSize = 12.5.sp,
                                                fontWeight = FontWeight.SemiBold,
                                                color = Color(0xFFF5F5F7),
                                                maxLines = 1,
                                                overflow = TextOverflow.Ellipsis,
                                            )
                                        }
                                        Text(
                                            text = theme.shortDesc,
                                            fontSize = 10.5.sp,
                                            color = Color(0xFF98989D),
                                            maxLines = 2,
                                            overflow = TextOverflow.Ellipsis,
                                        )
                                    }
                                }
                            }
                        }
                    }
                }

                // Sub-mode selector chips
                if (selectedThemeOption.subModes.isNotEmpty()) {
                    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        Text(
                            text = if (state.privacyThemeId == PrivacyThemeIds.POMODORO_BOARD) "状态标签" else "显示风格",
                            fontSize = 12.sp,
                            color = Color(0xFF98989D),
                        )
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .horizontalScroll(rememberScrollState()),
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                        ) {
                            for ((subId, subLabel) in selectedThemeOption.subModes) {
                                val sel = state.privacyThemeSubModeDraft.equals(subId, ignoreCase = true)
                                RDCapsuleButton(
                                    onClick = { controller.setPrivacyThemeSubModeDraft(subId) },
                                    tone = if (sel) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
                                ) {
                                    Text(subLabel, fontSize = 12.sp, fontWeight = FontWeight.Medium)
                                }
                            }
                        }
                    }
                }

                // Hot-editable Title & Subtitle fields
                val darkFieldColors = OutlinedTextFieldDefaults.colors(
                    focusedTextColor = Color(0xFFF5F5F7),
                    unfocusedTextColor = Color(0xFFF5F5F7),
                    focusedContainerColor = Color.White.copy(alpha = 0.06f),
                    unfocusedContainerColor = Color.White.copy(alpha = 0.05f),
                    focusedBorderColor = Color(0xFF4DA3FF),
                    unfocusedBorderColor = Color.White.copy(alpha = 0.16f),
                    focusedPlaceholderColor = Color(0xFF8E8E93),
                    unfocusedPlaceholderColor = Color(0xFF8E8E93),
                    cursorColor = Color(0xFF4DA3FF),
                )

                OutlinedTextField(
                    value = state.privacyThemeTitleDraft,
                    onValueChange = { controller.setPrivacyThemeTitleDraft(it) },
                    label = {
                        Text(
                            text = if (state.privacyThemeId == PrivacyThemeIds.POMODORO_BOARD) "番茄钟标题" else "伪装主标题",
                            color = Color(0xFF98989D),
                            fontSize = 12.sp,
                        )
                    },
                    placeholder = { Text(selectedThemeOption.defaultTitlePlaceholder, fontSize = 13.sp) },
                    singleLine = true,
                    colors = darkFieldColors,
                    shape = RoundedCornerShape(10.dp),
                    modifier = Modifier.fillMaxWidth(),
                )

                OutlinedTextField(
                    value = state.privacyThemeSubtitleDraft,
                    onValueChange = { controller.setPrivacyThemeSubtitleDraft(it) },
                    label = {
                        Text(
                            text = if (state.privacyThemeId == PrivacyThemeIds.POMODORO_BOARD) "番茄钟状态文案" else "副标题 / 提示文案",
                            color = Color(0xFF98989D),
                            fontSize = 12.sp,
                        )
                    },
                    placeholder = { Text(selectedThemeOption.defaultSubtitlePlaceholder, fontSize = 13.sp) },
                    singleLine = true,
                    colors = darkFieldColors,
                    shape = RoundedCornerShape(10.dp),
                    modifier = Modifier.fillMaxWidth(),
                )

                // Pomodoro countdown controls
                if (state.privacyThemeId == PrivacyThemeIds.POMODORO_BOARD) {
                    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text("番茄钟倒计时时长", fontSize = 12.5.sp, color = Color(0xFFD1D1D6))
                            Text(
                                text = "${state.privacyCountdownMinutesDraft} 分钟",
                                fontSize = 12.5.sp,
                                fontWeight = FontWeight.Bold,
                                fontFamily = FontFamily.Monospace,
                                color = Color(0xFF4DA3FF),
                            )
                        }
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .horizontalScroll(rememberScrollState()),
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                        ) {
                            for (mins in Privacy2ThemeCatalog.countdownPresets) {
                                RDCapsuleButton(
                                    onClick = { controller.setPrivacyCountdownMinutesDraft(mins) },
                                    tone = if (state.privacyCountdownMinutesDraft == mins) RDCapsuleTone.ACTIVE else RDCapsuleTone.NORMAL,
                                ) {
                                    Text("${mins} 分钟", fontSize = 12.sp)
                                }
                            }
                            RDCapsuleButton(
                                onClick = { controller.applyPrivacyTheme(resetCountdown = true) },
                                enabled = connected && !state.privacyThemeSaving,
                                tone = RDCapsuleTone.WARNING,
                            ) {
                                Text("重置计时", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                            }
                        }
                    }
                }
            }

            RDCapsuleButton(
                onClick = { controller.applyPrivacyTheme(resetCountdown = false) },
                enabled = connected && !state.privacyThemeSaving,
                tone = RDCapsuleTone.ACTIVE,
                modifier = Modifier.fillMaxWidth(),
                contentPadding = PaddingValues(vertical = 11.dp),
            ) {
                Text(
                    text = if (state.privacyThemeSaving) "正在同步到远程主机…" else "应用伪装配置（立即热更新）",
                    modifier = Modifier.fillMaxWidth(),
                    textAlign = TextAlign.Center,
                    fontSize = 13.5.sp,
                    fontWeight = FontWeight.SemiBold,
                )
            }

            state.privacyThemeStatusMessage?.let { msg ->
                Text(msg, fontSize = 12.sp, color = Color(0xFF98989D))
            }
        }

        if (state.privacySecuritySupported) {
            HorizontalDivider(color = Color.White.copy(alpha = 0.12f))
            Text("物理入侵安全联动", fontSize = 15.sp, fontWeight = FontWeight.Bold, color = Color(0xFFF5F5F7))
            SheetToggleRow(
                title = "物理键鼠触碰实时预警",
                checked = state.privacyIntrusionAlertEnabled,
            ) { enabled ->
                controller.updatePrivacySecurity(intrusionAlertEnabled = enabled)
            }
            SheetToggleRow(
                title = "本地强行解除防窥时自动锁屏 (Win+L)",
                checked = state.privacyAutoLockOnForceDismiss,
            ) { enabled ->
                controller.updatePrivacySecurity(autoLockOnForceDismiss = enabled)
            }
        }

        if (state.recentIntrusionAlerts.isNotEmpty()) {
            HorizontalDivider(color = Color.White.copy(alpha = 0.12f))
            Text("本次会话安全事件记录", fontSize = 13.5.sp, fontWeight = FontWeight.SemiBold, color = Color(0xFFD1D1D6))
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                for (alert in state.recentIntrusionAlerts) {
                    val isCrit = alert.severity == PrivacyAlertSeverity.CRITICAL
                    Surface(
                        shape = RoundedCornerShape(10.dp),
                        color = if (isCrit) Color(0xFFFF453A).copy(alpha = 0.14f) else Color(0xFFFF9F0A).copy(alpha = 0.12f),
                        border = BorderStroke(
                            1.dp,
                            if (isCrit) Color(0xFFFF453A).copy(alpha = 0.35f) else Color(0xFFFF9F0A).copy(alpha = 0.30f),
                        ),
                    ) {
                        Column(
                            modifier = Modifier
                                .fillMaxWidth()
                                .padding(horizontal = 10.dp, vertical = 8.dp),
                            verticalArrangement = Arrangement.spacedBy(2.dp),
                        ) {
                            Text(
                                text = alert.title,
                                fontSize = 12.5.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = if (isCrit) Color(0xFFFF6961) else Color(0xFFFFB340),
                            )
                            Text(
                                text = alert.detail,
                                fontSize = 11.5.sp,
                                color = Color(0xFFD1D1D6),
                            )
                        }
                    }
                }
            }
        }

        Spacer(Modifier.height(16.dp))
    }
}

@Composable
private fun ClipboardSheetContent(
    clipboardSyncEnabled: Boolean,
    onToggleAutoSync: () -> Unit,
    onPush: () -> Unit,
    onPull: () -> Unit,
) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 20.dp, vertical = 14.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Text("剪贴板同步", fontSize = 17.sp, fontWeight = FontWeight.Bold, color = Color(0xFFF5F5F7))
        SheetToggleRow("自动双向同步（SHA-256 防回声去重）", clipboardSyncEnabled) { onToggleAutoSync() }
        HorizontalDivider(color = Color.White.copy(alpha = 0.12f))
        RDCapsuleButton(
            onClick = onPush,
            modifier = Modifier.fillMaxWidth(),
            contentPadding = PaddingValues(horizontal = 14.dp, vertical = 12.dp),
        ) {
            Icon(Icons.Rounded.ContentPasteGo, contentDescription = null, modifier = Modifier.size(16.dp))
            Text("推送本机剪贴板到远程主机", fontSize = 14.sp, fontWeight = FontWeight.Medium)
        }
        RDCapsuleButton(
            onClick = onPull,
            modifier = Modifier.fillMaxWidth(),
            contentPadding = PaddingValues(horizontal = 14.dp, vertical = 12.dp),
        ) {
            Icon(Icons.Rounded.ContentPaste, contentDescription = null, modifier = Modifier.size(16.dp))
            Text("拉取远程剪贴板到本机", fontSize = 14.sp, fontWeight = FontWeight.Medium)
        }
        Spacer(Modifier.height(16.dp))
    }
}

@Composable
private fun HelpSheetContent(onClose: () -> Unit) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 20.dp, vertical = 14.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text("操作手势指南", fontSize = 17.sp, fontWeight = FontWeight.Bold, color = Color(0xFFF5F5F7))
            TextButton(onClick = onClose) { Text("完成", color = Color(0xFF0A84FF)) }
        }
        Text("平板触控模式（默认）", fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = Color(0xFF0A84FF))
        Text("• 单指轻点 / 双击：立即左键单击 / 双击（零延迟）", fontSize = 13.sp, color = Color(0xFFD1D1D6))
        Text("• 单指滑动：自然滚动页面与列表（支持抬手惯性，触碰即停）", fontSize = 13.sp, color = Color(0xFFD1D1D6))
        Text("• 单指长按后抬手 / 双指轻点：鼠标右键菜单", fontSize = 13.sp, color = Color(0xFFD1D1D6))
        Text("• 单指长按震动后拖动：左键拖拽窗口 / 文件 / 框选文本", fontSize = 13.sp, color = Color(0xFFD1D1D6))
        Text("• 双指捏合 / 双指拖动：缩放与 1:1 平移远程画面", fontSize = 13.sp, color = Color(0xFFD1D1D6))
        HorizontalDivider(color = Color.White.copy(alpha = 0.12f), modifier = Modifier.padding(vertical = 4.dp))
        Text("触控板模式", fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = Color(0xFF0A84FF))
        Text("• 单指滑动：相对移动虚拟指针（慢移微调，快滑加速）", fontSize = 13.sp, color = Color(0xFFD1D1D6))
        Text("• 双击按住拖动 / 长按后拖动：左键拖拽与框选", fontSize = 13.sp, color = Color(0xFFD1D1D6))
        Text("• 双指滑动：未放大时自然滚轮；捏合或放大后缩放平移", fontSize = 13.sp, color = Color(0xFFD1D1D6))
        HorizontalDivider(color = Color.White.copy(alpha = 0.12f), modifier = Modifier.padding(vertical = 4.dp))
        Text("• 拖动悬浮胶囊可吸附停靠到屏幕边缘，支持外接键鼠与系统输入法", fontSize = 13.sp, color = Color(0xFFD1D1D6))
        Text("• 点击「快捷键」可打开快捷键盘面板（常用组合键、功能键/方向键/F1–F12 与修饰键组合），支持一键切换系统键盘", fontSize = 13.sp, color = Color(0xFFD1D1D6))
        Spacer(Modifier.height(16.dp))
    }
}
