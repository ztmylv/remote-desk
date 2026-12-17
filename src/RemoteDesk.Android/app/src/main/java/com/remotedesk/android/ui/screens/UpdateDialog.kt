package com.remotedesk.android.ui.screens

import android.content.Intent
import android.net.Uri
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleResumeEffect
import com.remotedesk.android.BuildConfig
import com.remotedesk.android.update.AppUpdates
import com.remotedesk.android.update.UpdateState

@Composable
internal fun UpdateDialog(updates: AppUpdates) {
    val context = LocalContext.current
    val permission = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) {
        updates.download()
    }
    when (val state = updates.state) {
        UpdateState.Idle, UpdateState.Checking -> Unit
        is UpdateState.Available -> {
            val release = state.release
            val allowed = context.packageManager.canRequestPackageInstalls()
            AlertDialog(
                onDismissRequest = updates::dismiss,
                title = { Text("发现新版本 ${release.version}") },
                text = {
                    Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                        Text("当前版本 ${BuildConfig.VERSION_NAME}  ·  %.1f MB".format(release.bytes / 1048576.0))
                        Text(release.notes.ifBlank { "此版本未提供更新说明。" })
                        if (!allowed) Text("首次更新需在系统设置中允许 RemoteDesk 安装应用。授权返回后开始下载，安装前系统会再次确认。")
                    }
                },
                confirmButton = {
                    TextButton(onClick = {
                        if (allowed) updates.download()
                        else try {
                            permission.launch(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:${context.packageName}")))
                        } catch (_: Exception) {
                            updates.error("无法打开系统授权页，请在系统设置中允许 RemoteDesk 安装应用。")
                        }
                    }) { Text(if (allowed) "立即更新" else "授权并更新") }
                },
                dismissButton = {
                    TextButton(onClick = updates::ignore) { Text("忽略此版本") }
                    TextButton(onClick = updates::dismiss) { Text("稍后") }
                },
            )
        }
        is UpdateState.Downloading -> AlertDialog(
            onDismissRequest = updates::dismiss,
            title = { Text(if (state.progress == 100) "正在验证安装包" else "正在下载更新  ${state.progress}%") },
            text = { LinearProgressIndicator(progress = { state.progress / 100f }, modifier = Modifier.fillMaxWidth()) },
            confirmButton = { TextButton(onClick = updates::dismiss) { Text("取消下载") } },
        )
        is UpdateState.Installing -> {
            val intent = state.confirmation
            if (intent != null) {
                LifecycleResumeEffect(intent) {
                    updates.confirmationStarted()
                    try {
                        context.startActivity(intent)
                    } catch (_: Exception) {
                        updates.error("无法启动系统安装程序。")
                    }
                    onPauseOrDispose { }
                }
            }
            AlertDialog(
                onDismissRequest = updates::dismiss,
                title = { Text("等待系统安装") },
                text = { Text("安装包已通过校验，请在系统提示中确认更新。") },
                confirmButton = { TextButton(onClick = updates::dismiss) { Text("取消") } },
            )
        }
        is UpdateState.Message -> AlertDialog(
            onDismissRequest = updates::dismiss,
            title = { Text("应用更新") },
            text = { Text(state.text) },
            confirmButton = { TextButton(onClick = updates::dismiss) { Text("知道了") } },
        )
    }
}
