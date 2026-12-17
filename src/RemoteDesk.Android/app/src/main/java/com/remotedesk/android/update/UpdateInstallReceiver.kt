package com.remotedesk.android.update

import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.os.Build
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import java.io.File

/** Explicit, non-exported target for PackageInstaller's mutable status callback. */
class UpdateInstallReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        events.trySend(intent)
    }

    internal companion object {
        val events = Channel<Intent>(Channel.UNLIMITED)
    }
}

@Suppress("DEPRECATION")
internal suspend fun installUpdate(context: Context, apk: File, confirm: (Intent) -> Unit) {
    val installer = context.packageManager.packageInstaller
    val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL).apply {
        setAppPackageName(context.packageName)
        setSize(apk.length())
        if (Build.VERSION.SDK_INT >= 31) {
            setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_REQUIRED)
        }
    }
    val id = installer.createSession(params)
    try {
        withContext(Dispatchers.IO) {
            installer.openSession(id).use { session ->
                session.openWrite("base.apk", 0, apk.length()).use { out ->
                    apk.inputStream().use { it.copyTo(out) }
                    session.fsync(out)
                }
                ensureActive()
                val mutable = if (Build.VERSION.SDK_INT >= 31) PendingIntent.FLAG_MUTABLE else 0
                val callback = PendingIntent.getBroadcast(
                    context, id, Intent(context, UpdateInstallReceiver::class.java),
                    PendingIntent.FLAG_UPDATE_CURRENT or mutable,
                )
                session.commit(callback.intentSender)
            }
        }
        while (true) {
            val result = UpdateInstallReceiver.events.receive()
            if (result.getIntExtra(PackageInstaller.EXTRA_SESSION_ID, -1) != id) continue
            when (result.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)) {
                PackageInstaller.STATUS_PENDING_USER_ACTION ->
                    confirm(requireNotNull(result.getParcelableExtra<Intent>(Intent.EXTRA_INTENT)))
                PackageInstaller.STATUS_SUCCESS -> return
                PackageInstaller.STATUS_FAILURE_ABORTED -> error("已取消安装。")
                PackageInstaller.STATUS_FAILURE_STORAGE -> error("可用空间不足，请清理后重试。")
                PackageInstaller.STATUS_FAILURE_BLOCKED -> error("系统阻止了安装，请检查安装权限。")
                else -> error("系统未能安装更新，当前版本已保留。")
            }
        }
    } finally {
        // Committed sessions may already have been removed by Android.
        runCatching { installer.abandonSession(id) }
    }
}
