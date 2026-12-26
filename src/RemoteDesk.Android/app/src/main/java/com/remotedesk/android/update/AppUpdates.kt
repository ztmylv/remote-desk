package com.remotedesk.android.update

import android.content.Context
import android.content.Intent
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.remotedesk.android.BuildConfig
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import java.io.File

internal sealed interface UpdateState {
    data object Idle : UpdateState
    data object Checking : UpdateState
    data class Available(
        val release: AndroidRelease,
        val fromManualCheck: Boolean = false,
    ) : UpdateState

    data class Downloading(
        val release: AndroidRelease,
        val progress: Int,
    ) : UpdateState

    data class Installing(
        val release: AndroidRelease,
        val confirmation: Intent? = null,
    ) : UpdateState

    data class Message(
        val text: String,
        val retryRelease: AndroidRelease? = null,
    ) : UpdateState
}

internal interface UpdatePreferencesStore {
    var automaticCheckEnabled: Boolean
    var ignoredVersionCode: Long
    var ignoredVersionName: String?
}

internal class SharedPreferencesUpdateStore(context: Context) : UpdatePreferencesStore {
    private val preferences = context.getSharedPreferences("android_updates", Context.MODE_PRIVATE)

    override var automaticCheckEnabled: Boolean
        get() = preferences.getBoolean(KEY_AUTO, true)
        set(value) {
            preferences.edit().putBoolean(KEY_AUTO, value).apply()
        }

    override var ignoredVersionCode: Long
        get() = preferences.getLong(KEY_IGNORED_CODE, 0L)
        set(value) {
            preferences.edit().putLong(KEY_IGNORED_CODE, value).apply()
        }

    override var ignoredVersionName: String?
        get() = preferences.getString(KEY_IGNORED_VERSION, null)?.trim()?.takeIf { it.isNotEmpty() }
        set(value) {
            preferences.edit().putString(KEY_IGNORED_VERSION, value).apply()
        }

    private companion object {
        const val KEY_AUTO = "auto"
        const val KEY_IGNORED_CODE = "ignored"
        const val KEY_IGNORED_VERSION = "ignored_version"
    }
}

internal interface UpdateGateway {
    suspend fun fetchLatest(): AndroidRelease?
    fun canRequestPackageInstalls(): Boolean
    suspend fun downloadAndInstall(
        release: AndroidRelease,
        onProgress: (Int) -> Unit,
        onInstallStarted: () -> Unit,
        onInstallConfirmation: (Intent) -> Unit,
    )
}

internal class DefaultUpdateGateway(
    private val context: Context,
    private val client: UpdateClient = UpdateClient(),
) : UpdateGateway {
    override suspend fun fetchLatest(): AndroidRelease? = client.latest()

    override fun canRequestPackageInstalls(): Boolean =
        context.packageManager.canRequestPackageInstalls()

    override suspend fun downloadAndInstall(
        release: AndroidRelease,
        onProgress: (Int) -> Unit,
        onInstallStarted: () -> Unit,
        onInstallConfirmation: (Intent) -> Unit,
    ) {
        var file: File? = null
        try {
            val dir = context.cacheDir.resolve("app-updates").apply { mkdirs() }
            val apk = File.createTempFile("update-", ".apk", dir)
            file = apk
            client.download(context, release, apk, onProgress)
            onInstallStarted()
            installUpdate(context, apk, onInstallConfirmation)
        } finally {
            file?.delete()
        }
    }
}

internal class AppUpdates internal constructor(
    private val scope: CoroutineScope,
    private val store: UpdatePreferencesStore,
    private val gateway: UpdateGateway,
    private val currentVersionName: String = BuildConfig.VERSION_NAME,
    private val clock: () -> Long = System::currentTimeMillis,
    autoCheckOnInit: Boolean = true,
    onInitCleanup: () -> Unit = {},
) {
    constructor(context: Context, scope: CoroutineScope) : this(
        scope = scope,
        store = SharedPreferencesUpdateStore(context),
        gateway = DefaultUpdateGateway(context),
        currentVersionName = BuildConfig.VERSION_NAME,
        autoCheckOnInit = true,
        onInitCleanup = {
            // Remove partial downloads left by a terminated process.
            context.cacheDir.resolve("app-updates").listFiles()?.forEach { it.delete() }
        },
    )

    private var job: Job? = null
    private var lastAutoCheckAtMs: Long = 0L
    private var pendingPromptFromManual: Boolean = false

    var automatic by mutableStateOf(store.automaticCheckEnabled)
        private set
    var state by mutableStateOf<UpdateState>(UpdateState.Idle)
        private set
    var availableRelease by mutableStateOf<AndroidRelease?>(null)
        private set
    var pendingPromptRelease by mutableStateOf<AndroidRelease?>(null)
        private set
    var ignoredVersionCode by mutableStateOf(store.ignoredVersionCode)
        private set
    var ignoredVersionName by mutableStateOf(store.ignoredVersionName)
        private set
    var dismissedSessionCode by mutableStateOf<Long?>(null)
        private set

    private var _isStreaming by mutableStateOf(false)
    private var _isAppForeground by mutableStateOf(true)
    private var _isUiBusyForPrompt by mutableStateOf(false)

    val isStreaming: Boolean
        get() = _isStreaming
    val isAppForeground: Boolean
        get() = _isAppForeground
    val isUiBusyForPrompt: Boolean
        get() = _isUiBusyForPrompt

    /**
     * Badge indicator for bottom navigation and Settings entry.
     * Visible whenever an unignored newer release is known (including while deferred during streaming
     * or after tapping "暂不更新" in the current session), and cleared once ignored or installed.
     */
    val hasPendingUpdateBadge: Boolean
        get() {
            val release = availableRelease ?: return false
            return !isVersionIgnored(release)
        }

    val hasDeferredAutoPrompt: Boolean
        get() = pendingPromptRelease != null

    val canPresentAutoPromptNow: Boolean
        get() = isAppForeground && !isStreaming && !isUiBusyForPrompt

    init {
        onInitCleanup()
        if (autoCheckOnInit && automatic) {
            checkLatest(manual = false)
        }
    }

    fun isVersionIgnored(release: AndroidRelease): Boolean {
        val ignoredCode = ignoredVersionCode
        if (ignoredCode > 0L) {
            return release.code <= ignoredCode
        }
        val ignoredName = ignoredVersionName
        return !ignoredName.isNullOrEmpty() && ignoredName == release.version
    }

    fun setAuto(enabled: Boolean) {
        automatic = enabled
        store.automaticCheckEnabled = enabled
        if (!enabled) {
            pendingPromptRelease = null
            pendingPromptFromManual = false
        }
    }

    fun updatePresentationEnvironment(
        isStreaming: Boolean = _isStreaming,
        isAppForeground: Boolean = _isAppForeground,
        isUiBusyForPrompt: Boolean = _isUiBusyForPrompt,
    ) {
        val becameForeground = !_isAppForeground && isAppForeground
        _isStreaming = isStreaming
        _isAppForeground = isAppForeground
        _isUiBusyForPrompt = isUiBusyForPrompt

        if (canPresentAutoPromptNow) {
            val presented = tryPresentDeferredPrompt()
            if (!presented && becameForeground && automatic && state == UpdateState.Idle) {
                val now = clock()
                if (lastAutoCheckAtMs == 0L || now - lastAutoCheckAtMs >= AUTO_CHECK_INTERVAL_MS) {
                    checkLatest(manual = false)
                }
            }
        }
    }

    fun setStreamingActive(active: Boolean) {
        updatePresentationEnvironment(isStreaming = active)
    }

    fun setAppForeground(foreground: Boolean) {
        updatePresentationEnvironment(isAppForeground = foreground)
    }

    fun setUiBusyForPrompt(busy: Boolean) {
        updatePresentationEnvironment(isUiBusyForPrompt = busy)
    }

    fun checkLatest(manual: Boolean = true) {
        if (state is UpdateState.Checking || state is UpdateState.Downloading || state is UpdateState.Installing) {
            return
        }
        if (!manual && state != UpdateState.Idle) {
            return
        }
        if (!manual) {
            lastAutoCheckAtMs = clock()
        }
        job?.cancel()
        state = UpdateState.Checking
        job = scope.launch {
            try {
                // Background and manual checks only fetch release metadata; APK download requires explicit action.
                val release = gateway.fetchLatest()
                if (release == null) {
                    availableRelease = null
                    pendingPromptRelease = null
                    pendingPromptFromManual = false
                    state = if (manual) {
                        UpdateState.Message("当前已是最新版本 v$currentVersionName。")
                    } else {
                        UpdateState.Idle
                    }
                    return@launch
                }

                availableRelease = release
                if (dismissedSessionCode != null && dismissedSessionCode != release.code) {
                    dismissedSessionCode = null
                }

                if (manual) {
                    // Manual checks always display release details even if this version was ignored or deferred.
                    if (isStreaming) {
                        pendingPromptRelease = release
                        pendingPromptFromManual = true
                        state = UpdateState.Idle
                    } else {
                        pendingPromptRelease = null
                        pendingPromptFromManual = false
                        state = UpdateState.Available(release, fromManualCheck = true)
                    }
                } else {
                    val suppressed = !automatic ||
                        isVersionIgnored(release) ||
                        dismissedSessionCode == release.code
                    if (suppressed) {
                        pendingPromptRelease = null
                        pendingPromptFromManual = false
                        state = UpdateState.Idle
                    } else if (canPresentAutoPromptNow) {
                        pendingPromptRelease = null
                        pendingPromptFromManual = false
                        state = UpdateState.Available(release, fromManualCheck = false)
                    } else {
                        // Strict do-not-disturb: defer popup until streaming ends and app returns to foreground.
                        pendingPromptRelease = release
                        pendingPromptFromManual = false
                        state = UpdateState.Idle
                    }
                }
            } catch (e: CancellationException) {
                throw e
            } catch (_: Exception) {
                state = if (manual) {
                    UpdateState.Message("检查更新失败，请检查网络或稍后重试。")
                } else {
                    UpdateState.Idle
                }
            }
        }
    }

    fun openAvailableRelease() {
        val release = availableRelease ?: return
        if (state != UpdateState.Idle) return
        pendingPromptRelease = null
        pendingPromptFromManual = false
        state = UpdateState.Available(release, fromManualCheck = true)
    }

    /** "暂不更新": dismisses only for the current app session; next cold launch will remind again. */
    fun deferForSession() {
        val release = activeReleaseFromState() ?: pendingPromptRelease
        if (release != null) {
            dismissedSessionCode = release.code
        }
        pendingPromptRelease = null
        pendingPromptFromManual = false
        job?.cancel()
        state = UpdateState.Idle
    }

    /** "忽略此版本": persists ignored version until a strictly higher version is published. */
    fun ignore() {
        val release = (state as? UpdateState.Available)?.release ?: availableRelease ?: return
        ignoredVersionCode = release.code
        ignoredVersionName = release.version
        store.ignoredVersionCode = release.code
        store.ignoredVersionName = release.version
        pendingPromptRelease = null
        pendingPromptFromManual = false
        job?.cancel()
        state = UpdateState.Idle
    }

    fun cancelDownload() {
        val release = activeReleaseFromState()
        if (release != null) {
            dismissedSessionCode = release.code
        }
        pendingPromptRelease = null
        pendingPromptFromManual = false
        job?.cancel()
        state = UpdateState.Idle
    }

    fun dismiss() {
        when (state) {
            is UpdateState.Available -> deferForSession()
            is UpdateState.Downloading, is UpdateState.Installing -> cancelDownload()
            is UpdateState.Checking, is UpdateState.Message, UpdateState.Idle -> {
                job?.cancel()
                state = UpdateState.Idle
            }
        }
    }

    fun error(message: String, retryRelease: AndroidRelease? = activeReleaseFromState()) {
        job?.cancel()
        state = UpdateState.Message(message, retryRelease = retryRelease)
    }

    fun confirmationStarted() {
        val current = state as? UpdateState.Installing ?: return
        state = current.copy(confirmation = null)
    }

    fun download(targetRelease: AndroidRelease? = null) {
        val release = targetRelease
            ?: (state as? UpdateState.Available)?.release
            ?: (state as? UpdateState.Message)?.retryRelease
            ?: return
        if (!gateway.canRequestPackageInstalls()) {
            error(
                message = "未获得安装权限。可在系统设置中允许 RemoteDesk 安装应用后重试。",
                retryRelease = release,
            )
            return
        }
        pendingPromptRelease = null
        pendingPromptFromManual = false
        job?.cancel()
        state = UpdateState.Downloading(release, progress = 0)
        job = scope.launch {
            try {
                gateway.downloadAndInstall(
                    release = release,
                    onProgress = { percent ->
                        this@launch.launch {
                            if (isActive && (state as? UpdateState.Downloading)?.release == release) {
                                state = UpdateState.Downloading(release, progress = percent.coerceIn(0, 100))
                            }
                        }
                    },
                    onInstallStarted = {
                        state = UpdateState.Installing(release)
                    },
                    onInstallConfirmation = { intent ->
                        state = UpdateState.Installing(release, confirmation = intent)
                    },
                )
                ensureActive()
                availableRelease = null
                pendingPromptRelease = null
                pendingPromptFromManual = false
                state = UpdateState.Idle
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                ensureActive()
                val reason = if (e is IllegalArgumentException || e is IllegalStateException) e.message else null
                state = UpdateState.Message(
                    text = reason ?: "更新失败，请检查网络、安装权限和可用空间。",
                    retryRelease = release,
                )
            }
        }
    }

    private fun tryPresentDeferredPrompt(): Boolean {
        val release = pendingPromptRelease ?: return false
        if (state != UpdateState.Idle || !canPresentAutoPromptNow) {
            return false
        }
        val fromManual = pendingPromptFromManual
        if (!fromManual && (isVersionIgnored(release) || dismissedSessionCode == release.code)) {
            pendingPromptRelease = null
            pendingPromptFromManual = false
            return false
        }
        pendingPromptRelease = null
        pendingPromptFromManual = false
        state = UpdateState.Available(release, fromManualCheck = fromManual)
        return true
    }

    private fun activeReleaseFromState(): AndroidRelease? = when (val current = state) {
        is UpdateState.Available -> current.release
        is UpdateState.Downloading -> current.release
        is UpdateState.Installing -> current.release
        is UpdateState.Message -> current.retryRelease
        UpdateState.Idle, UpdateState.Checking -> null
    }

    internal companion object {
        const val AUTO_CHECK_INTERVAL_MS: Long = 6L * 60L * 60L * 1000L
    }
}
