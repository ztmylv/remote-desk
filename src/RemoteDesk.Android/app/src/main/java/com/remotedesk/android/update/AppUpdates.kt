package com.remotedesk.android.update

import android.content.Context
import android.content.Intent
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import java.io.File

internal sealed interface UpdateState {
    data object Idle : UpdateState
    data object Checking : UpdateState
    data class Available(val release: AndroidRelease) : UpdateState
    data class Downloading(val progress: Int) : UpdateState
    data class Installing(val confirmation: Intent? = null) : UpdateState
    data class Message(val text: String) : UpdateState
}

internal class AppUpdates(private val context: Context, private val scope: CoroutineScope) {
    private val preferences = context.getSharedPreferences("android_updates", Context.MODE_PRIVATE)
    private val client by lazy { UpdateClient() }
    private var job: Job? = null
    var automatic by mutableStateOf(preferences.getBoolean("auto", true))
        private set
    var state by mutableStateOf<UpdateState>(UpdateState.Idle)
        private set

    init {
        // Remove partial downloads left by a terminated process.
        context.cacheDir.resolve("app-updates").listFiles()?.forEach { it.delete() }
        if (automatic) checkLatest(manual = false)
    }

    fun setAuto(enabled: Boolean) {
        automatic = enabled
        preferences.edit().putBoolean("auto", enabled).apply()
    }

    fun checkLatest(manual: Boolean = true) {
        if (state != UpdateState.Idle) return
        state = UpdateState.Checking
        job = scope.launch {
            try {
                val release = client.latest()
                state = when {
                    release == null && manual -> UpdateState.Message("已是最新版本。")
                    release == null -> UpdateState.Idle
                    !manual && (!automatic || preferences.getLong("ignored", 0) == release.code) -> UpdateState.Idle
                    else -> UpdateState.Available(release)
                }
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                state = if (manual) UpdateState.Message("检查更新失败，请检查网络或稍后重试。") else UpdateState.Idle
            }
        }
    }

    fun ignore() {
        val release = (state as? UpdateState.Available)?.release ?: return
        preferences.edit().putLong("ignored", release.code).apply()
        dismiss()
    }

    fun dismiss() {
        job?.cancel()
        state = UpdateState.Idle
    }

    fun error(message: String) {
        job?.cancel()
        state = UpdateState.Message(message)
    }

    fun confirmationStarted() {
        state = UpdateState.Installing()
    }

    fun download() {
        val release = (state as? UpdateState.Available)?.release ?: return
        if (!context.packageManager.canRequestPackageInstalls()) {
            error("未获得安装权限。可在系统设置中允许 RemoteDesk 安装应用后重试。")
            return
        }
        state = UpdateState.Downloading(0)
        job = scope.launch {
            var file: File? = null
            try {
                val dir = context.cacheDir.resolve("app-updates").apply { mkdirs() }
                val apk = File.createTempFile("update-", ".apk", dir)
                file = apk
                client.download(context, release, apk) { percent ->
                    launch { state = UpdateState.Downloading(percent) }
                }
                ensureActive()
                state = UpdateState.Installing()
                installUpdate(context, apk) { state = UpdateState.Installing(it) }
                state = UpdateState.Idle
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                ensureActive()
                val reason = if (e is IllegalArgumentException || e is IllegalStateException) e.message else null
                state = UpdateState.Message(reason ?: "更新失败，请检查网络、安装权限和可用空间。")
            } finally {
                file?.delete()
            }
        }
    }
}
