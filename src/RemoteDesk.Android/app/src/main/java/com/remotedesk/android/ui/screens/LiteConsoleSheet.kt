package com.remotedesk.android.ui.screens

import android.graphics.BitmapFactory
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.automirrored.rounded.InsertDriveFile
import androidx.compose.material.icons.automirrored.rounded.Send
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.DeleteSweep
import androidx.compose.material.icons.rounded.Download
import androidx.compose.material.icons.rounded.Folder
import androidx.compose.material.icons.rounded.FolderOpen
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material.icons.rounded.Memory
import androidx.compose.material.icons.rounded.PhotoLibrary
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.Search
import androidx.compose.material.icons.rounded.Shield
import androidx.compose.material.icons.rounded.StopCircle
import androidx.compose.material.icons.rounded.Terminal
import androidx.compose.material.icons.rounded.UploadFile
import androidx.compose.material.icons.rounded.Warning
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import com.remotedesk.android.models.HardwareMetricsSnapshot
import com.remotedesk.android.models.RemoteFileEntry
import com.remotedesk.android.models.RemoteProcessInfo
import com.remotedesk.android.models.ThumbnailBlockedReasons
import com.remotedesk.android.policies.LiteConsolePolicy
import com.remotedesk.android.ui.theme.LocalMobilePalette
import com.remotedesk.android.ui.theme.RDBadgeTone
import com.remotedesk.android.ui.theme.RDCard
import com.remotedesk.android.ui.theme.RDPrimaryButton
import com.remotedesk.android.ui.theme.RDQuietButton
import com.remotedesk.android.ui.theme.RDStatusBadge
import com.remotedesk.android.ui.theme.RDSubtleCard
import com.remotedesk.android.ui.theme.RDTextField
import com.remotedesk.android.ui.viewmodel.LiteConsoleTab
import com.remotedesk.android.ui.viewmodel.LiteConsoleTransferState
import com.remotedesk.android.ui.viewmodel.LiteConsoleUiState
import com.remotedesk.android.ui.viewmodel.MobileAppViewModel
import com.remotedesk.android.ui.viewmodel.ProcessSortOrder
import java.util.Locale

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun LiteConsoleSheet(
    state: LiteConsoleUiState,
    viewModel: MobileAppViewModel,
    onDismiss: () -> Unit,
) {
    val device = state.activeDevice ?: return
    val palette = LocalMobilePalette.current

    // Stop 2s live metrics & thumbnail polling immediately when app backgrounds or sheet closes.
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) {
        viewModel.setLiteConsoleForegroundActive(true)
    }
    LifecycleEventEffect(Lifecycle.Event.ON_PAUSE) {
        viewModel.setLiteConsoleForegroundActive(false)
    }
    DisposableEffect(Unit) {
        viewModel.setLiteConsoleForegroundActive(true)
        onDispose {
            viewModel.setLiteConsoleForegroundActive(false)
        }
    }

    var pinInput by remember(device.uniqueKey, state.requiresPinUnlock) { mutableStateOf("") }
    var pendingKillProcess by remember { mutableStateOf<RemoteProcessInfo?>(null) }
    var forceKillChecked by remember { mutableStateOf(false) }

    val mediaPickerLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.PickVisualMedia(),
    ) { uri ->
        if (uri != null) {
            viewModel.uploadUriInLiteConsole(uri)
        }
    }

    val documentPickerLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.OpenDocument(),
    ) { uri ->
        if (uri != null) {
            viewModel.uploadUriInLiteConsole(uri)
        }
    }

    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(
            usePlatformDefaultWidth = false,
            dismissOnBackPress = true,
            dismissOnClickOutside = false,
        ),
    ) {
        Scaffold(
            modifier = Modifier
                .fillMaxSize()
                .imePadding(),
            containerColor = palette.windowSurface,
            topBar = {
                TopAppBar(
                    title = {
                        Column {
                            Text(
                                text = "${device.displayName} · 轻控制台",
                                fontSize = 16.sp,
                                fontWeight = FontWeight.Bold,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                            )
                            val sub = buildString {
                                if (state.linkHint.isNotEmpty()) append(state.linkHint)
                                state.peerInfo?.agentVersion?.takeIf { it.isNotBlank() }?.let {
                                    if (isNotEmpty()) append(" · ")
                                    append("v$it")
                                }
                            }
                            if (sub.isNotEmpty()) {
                                Text(
                                    text = sub,
                                    fontSize = 11.5.sp,
                                    color = palette.muted,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                )
                            }
                        }
                    },
                    navigationIcon = {
                        IconButton(onClick = onDismiss) {
                            Icon(
                                imageVector = Icons.Rounded.Close,
                                contentDescription = "关闭轻控制台",
                                tint = palette.ink,
                            )
                        }
                    },
                    actions = {
                        if (state.resolvedHost != null) {
                            IconButton(
                                onClick = {
                                    when (state.selectedTab) {
                                        LiteConsoleTab.FILES -> viewModel.loadRemoteFiles(state.currentPath)
                                        LiteConsoleTab.PROCESSES -> viewModel.refreshRemoteProcesses()
                                        LiteConsoleTab.TERMINAL -> viewModel.connectLiteTerminal()
                                    }
                                },
                            ) {
                                Icon(
                                    imageVector = Icons.Rounded.Refresh,
                                    contentDescription = "刷新",
                                    tint = palette.accent,
                                )
                            }
                        }
                    },
                    colors = TopAppBarDefaults.topAppBarColors(
                        containerColor = palette.card,
                        titleContentColor = palette.ink,
                    ),
                )
            },
        ) { innerPadding ->
            Column(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(innerPadding)
                    .navigationBarsPadding(),
            ) {
                when {
                    state.isConnecting -> {
                        Box(
                            modifier = Modifier.fillMaxSize(),
                            contentAlignment = Alignment.Center,
                        ) {
                            Column(
                                horizontalAlignment = Alignment.CenterHorizontally,
                                verticalArrangement = Arrangement.spacedBy(12.dp),
                            ) {
                                CircularProgressIndicator(color = palette.accent)
                                Text(
                                    text = "正在连接「${device.displayName}」轻控制台…",
                                    color = palette.muted,
                                    fontSize = 14.sp,
                                )
                            }
                        }
                    }

                    state.connectionError != null -> {
                        Box(
                            modifier = Modifier
                                .fillMaxSize()
                                .padding(24.dp),
                            contentAlignment = Alignment.Center,
                        ) {
                            RDCard(modifier = Modifier.fillMaxWidth()) {
                                Column(
                                    horizontalAlignment = Alignment.CenterHorizontally,
                                    verticalArrangement = Arrangement.spacedBy(12.dp),
                                    modifier = Modifier.fillMaxWidth(),
                                ) {
                                    Icon(
                                        imageVector = Icons.Rounded.Warning,
                                        contentDescription = null,
                                        tint = palette.danger,
                                        modifier = Modifier.size(36.dp),
                                    )
                                    Text(
                                        text = state.connectionError,
                                        color = palette.ink,
                                        fontSize = 14.sp,
                                        textAlign = TextAlign.Center,
                                    )
                                    RDPrimaryButton(onClick = { viewModel.openLiteConsole(device) }) {
                                        Text("重试连接")
                                    }
                                }
                            }
                        }
                    }

                    else -> {
                        // Live Metrics + Privacy-Gated Thumbnail Header
                        LiveDashboardHeader(state = state)

                        // Tab Switcher
                        LiteConsoleTabRow(
                            selectedTab = state.selectedTab,
                            onSelectTab = { viewModel.selectLiteConsoleTab(it) },
                        )

                        // Active Tab Content
                        Box(
                            modifier = Modifier
                                .weight(1f)
                                .fillMaxWidth(),
                        ) {
                            when (state.selectedTab) {
                                LiteConsoleTab.FILES -> FilesTabContent(
                                    state = state,
                                    onNavigate = { viewModel.loadRemoteFiles(it) },
                                    onPickMedia = {
                                        mediaPickerLauncher.launch(
                                            PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageAndVideo),
                                        )
                                    },
                                    onPickDocument = {
                                        documentPickerLauncher.launch(arrayOf("*/*"))
                                    },
                                    onDownloadFile = { viewModel.downloadRemoteFileToDownloads(it) },
                                    onCancelTransfer = { viewModel.cancelLiteConsoleTransfer() },
                                    onDismissTransfer = { viewModel.dismissLiteConsoleTransferBanner() },
                                    onRequestPin = { viewModel.requestLiteConsolePinUnlock() },
                                )

                                LiteConsoleTab.PROCESSES -> ProcessesTabContent(
                                    state = state,
                                    onQueryChange = { viewModel.setProcessSearchQuery(it) },
                                    onSortChange = { viewModel.setProcessSortBy(it) },
                                    onRefresh = { viewModel.refreshRemoteProcesses() },
                                    onRequestKill = { proc ->
                                        forceKillChecked = false
                                        pendingKillProcess = proc
                                    },
                                    onRequestPin = { viewModel.requestLiteConsolePinUnlock() },
                                )

                                LiteConsoleTab.TERMINAL -> TerminalTabContent(
                                    state = state,
                                    onSendCommand = { viewModel.sendTerminalCommand(it) },
                                    onSendSignal = { viewModel.sendTerminalSignal(it) },
                                    onClear = { viewModel.clearTerminalOutput() },
                                    onReconnect = { viewModel.connectLiteTerminal() },
                                    onRequestPin = { viewModel.requestLiteConsolePinUnlock() },
                                )
                            }
                        }
                    }
                }
            }
        }
    }

    if (state.requiresPinUnlock) {
        AlertDialog(
            onDismissRequest = { viewModel.dismissLiteConsolePinPrompt() },
            containerColor = palette.card,
            titleContentColor = palette.ink,
            textContentColor = palette.muted,
            title = {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Lock,
                        contentDescription = null,
                        tint = palette.warning,
                        modifier = Modifier.size(20.dp),
                    )
                    Text("安全密码验证", fontWeight = FontWeight.Bold)
                }
            },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text(
                        text = state.pinPromptMessage ?: "请输入目标设备的独立安全密码以解锁文件、进程与终端控制：",
                        fontSize = 13.5.sp,
                        color = palette.ink,
                    )
                    RDTextField(
                        value = pinInput,
                        onValueChange = { pinInput = it },
                        placeholder = "输入安全密码",
                        visualTransformation = PasswordVisualTransformation(),
                        keyboardOptions = KeyboardOptions(
                            keyboardType = KeyboardType.Password,
                            imeAction = ImeAction.Done,
                        ),
                        keyboardActions = KeyboardActions(
                            onDone = {
                                if (pinInput.isNotBlank() && !state.isVerifyingPin) {
                                    viewModel.submitLiteConsolePin(pinInput)
                                }
                            },
                        ),
                    )
                }
            },
            confirmButton = {
                TextButton(
                    enabled = pinInput.isNotBlank() && !state.isVerifyingPin,
                    onClick = { viewModel.submitLiteConsolePin(pinInput) },
                ) {
                    Text(
                        text = if (state.isVerifyingPin) "验证中…" else "解锁",
                        color = palette.accent,
                        fontWeight = FontWeight.SemiBold,
                    )
                }
            },
            dismissButton = {
                TextButton(onClick = { viewModel.dismissLiteConsolePinPrompt() }) {
                    Text("稍后", color = palette.muted)
                }
            },
        )
    }

    pendingKillProcess?.let { proc ->
        AlertDialog(
            onDismissRequest = { pendingKillProcess = null },
            containerColor = palette.card,
            titleContentColor = palette.ink,
            textContentColor = palette.muted,
            title = { Text("确认结束远程进程", fontWeight = FontWeight.Bold) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text(
                        text = "确定要结束「${proc.name}」(PID ${proc.pid}) 吗？未保存的数据可能会丢失。",
                        color = palette.ink,
                        fontSize = 13.5.sp,
                    )
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween,
                    ) {
                        Text("强制终止（SIGKILL / Terminate）", fontSize = 13.sp, color = palette.muted)
                        Switch(
                            checked = forceKillChecked,
                            onCheckedChange = { forceKillChecked = it },
                        )
                    }
                }
            },
            confirmButton = {
                TextButton(
                    onClick = {
                        val target = proc
                        val force = forceKillChecked
                        pendingKillProcess = null
                        viewModel.killRemoteProcess(target, force = force)
                    },
                ) {
                    Text("确认结束", color = palette.danger, fontWeight = FontWeight.SemiBold)
                }
            },
            dismissButton = {
                TextButton(onClick = { pendingKillProcess = null }) {
                    Text("取消", color = palette.muted)
                }
            },
        )
    }
}

@Composable
fun HardwareMetricsChipsRow(
    metrics: HardwareMetricsSnapshot,
    modifier: Modifier = Modifier,
) {
    val palette = LocalMobilePalette.current
    Row(
        modifier = modifier
            .fillMaxWidth()
            .horizontalScroll(rememberScrollState()),
        horizontalArrangement = Arrangement.spacedBy(6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        metrics.cpuPercent?.let { cpu ->
            val tone = when {
                cpu >= 85.0 -> RDBadgeTone.DANGER
                cpu >= 65.0 -> RDBadgeTone.WARNING
                else -> RDBadgeTone.ACCENT
            }
            RDStatusBadge(
                text = String.format(Locale.US, "CPU %.0f%%", cpu),
                tone = tone,
            )
        }
        val memText = when {
            metrics.memoryPercent != null -> String.format(Locale.US, "RAM %.0f%%", metrics.memoryPercent)
            metrics.memoryUsedMb != null && metrics.memoryTotalMb != null && metrics.memoryTotalMb > 0L ->
                String.format(
                    Locale.US,
                    "RAM %.1f/%.0fG",
                    metrics.memoryUsedMb / 1024.0,
                    metrics.memoryTotalMb / 1024.0,
                )
            else -> null
        }
        memText?.let { text ->
            val pct = metrics.memoryPercent ?: if (metrics.memoryUsedMb != null && (metrics.memoryTotalMb ?: 0L) > 0L) {
                metrics.memoryUsedMb * 100.0 / metrics.memoryTotalMb!!
            } else {
                0.0
            }
            val tone = when {
                pct >= 90.0 -> RDBadgeTone.DANGER
                pct >= 75.0 -> RDBadgeTone.WARNING
                else -> RDBadgeTone.READY
            }
            RDStatusBadge(text = text, tone = tone)
        }
        metrics.gpuPercent?.let { gpu ->
            val tone = when {
                gpu >= 90.0 -> RDBadgeTone.DANGER
                gpu >= 70.0 -> RDBadgeTone.WARNING
                else -> RDBadgeTone.PURPLE
            }
            RDStatusBadge(
                text = String.format(Locale.US, "GPU %.0f%%", gpu),
                tone = tone,
            )
        }
        metrics.gpuTempC?.let { temp ->
            val tone = when {
                temp >= 85.0 -> RDBadgeTone.DANGER
                temp >= 72.0 -> RDBadgeTone.WARNING
                else -> RDBadgeTone.NEUTRAL
            }
            RDStatusBadge(
                text = String.format(Locale.US, "%.0f°C", temp),
                tone = tone,
            )
        }
        if (metrics.cpuPercent == null && memText == null && metrics.gpuPercent == null && metrics.gpuTempC == null) {
            Text(
                text = "等待硬件指标采样…",
                fontSize = 11.5.sp,
                color = palette.muted,
            )
        }
    }
}

@Composable
private fun LiveDashboardHeader(state: LiteConsoleUiState) {
    val palette = LocalMobilePalette.current
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .background(palette.card)
            .padding(horizontal = 14.dp, vertical = 10.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        // 2s live metrics bar
        state.liveMetrics?.let { m ->
            HardwareMetricsChipsRow(metrics = m)
            if (!m.gpuName.isNullOrBlank()) {
                val vramHint = if (m.gpuMemoryUsedMb != null && m.gpuMemoryTotalMb != null && m.gpuMemoryTotalMb > 0L) {
                    String.format(Locale.US, " · VRAM %.1f/%.1f GB", m.gpuMemoryUsedMb / 1024.0, m.gpuMemoryTotalMb / 1024.0)
                } else {
                    ""
                }
                Text(
                    text = "${m.gpuName}$vramHint",
                    fontSize = 11.sp,
                    color = palette.muted,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        } ?: Text(
            text = "实时硬件指标采集中（每 2 秒刷新）…",
            fontSize = 12.sp,
            color = palette.muted,
        )

        // Privacy-gated live thumbnail card
        val decodedBitmap = remember(state.thumbnailBytes) {
            state.thumbnailBytes?.let { bytes ->
                try {
                    BitmapFactory.decodeByteArray(bytes, 0, bytes.size)?.asImageBitmap()
                } catch (_: Exception) {
                    null
                }
            }
        }

        if (decodedBitmap != null) {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(126.dp)
                    .clip(RoundedCornerShape(12.dp))
                    .background(Color.Black)
                    .border(1.dp, palette.line, RoundedCornerShape(12.dp)),
            ) {
                Image(
                    bitmap = decodedBitmap,
                    contentDescription = "实时桌面缩略图",
                    contentScale = ContentScale.Fit,
                    modifier = Modifier.fillMaxSize(),
                )
                Box(
                    modifier = Modifier
                        .align(Alignment.TopEnd)
                        .padding(6.dp)
                        .clip(CircleShape)
                        .background(Color.Black.copy(alpha = 0.62f))
                        .padding(horizontal = 8.dp, vertical = 3.dp),
                ) {
                    Text(
                        text = if (state.thumbnailWidth > 0 && state.thumbnailHeight > 0) {
                            "LIVE · ${state.thumbnailWidth}×${state.thumbnailHeight}"
                        } else {
                            "LIVE 2s"
                        },
                        color = Color.White,
                        fontSize = 10.sp,
                        fontWeight = FontWeight.SemiBold,
                    )
                }
            }
        } else if (state.thumbnailBlockedReason != null) {
            val shieldIcon = when (state.thumbnailBlockedReason) {
                ThumbnailBlockedReasons.DESKTOP_LOCKED -> Icons.Rounded.Lock
                else -> Icons.Rounded.Shield
            }
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(12.dp))
                    .background(palette.surfaceElevated)
                    .border(1.dp, palette.line, RoundedCornerShape(12.dp))
                    .padding(horizontal = 12.dp, vertical = 10.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Icon(
                    imageVector = shieldIcon,
                    contentDescription = null,
                    tint = palette.warning,
                    modifier = Modifier.size(22.dp),
                )
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        text = "桌面预览已受隐私门控保护",
                        fontSize = 12.5.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = palette.ink,
                    )
                    Text(
                        text = state.thumbnailBlockedMessage
                            ?: LiteConsolePolicy.describeThumbnailBlockedReason(state.thumbnailBlockedReason, null),
                        fontSize = 11.5.sp,
                        color = palette.muted,
                    )
                }
            }
        } else if (!state.thumbnailUnsupported) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(10.dp))
                    .background(palette.surfaceElevated)
                    .padding(horizontal = 12.dp, vertical = 8.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                CircularProgressIndicator(
                    modifier = Modifier.size(14.dp),
                    strokeWidth = 2.dp,
                    color = palette.accent,
                )
                Text(
                    text = "正在获取实时桌面预览…",
                    fontSize = 12.sp,
                    color = palette.muted,
                )
            }
        }
    }
    HorizontalDivider(color = palette.line)
}

@Composable
private fun LiteConsoleTabRow(
    selectedTab: LiteConsoleTab,
    onSelectTab: (LiteConsoleTab) -> Unit,
) {
    val palette = LocalMobilePalette.current
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .background(palette.card)
            .padding(horizontal = 14.dp, vertical = 8.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        for (tab in LiteConsoleTab.entries) {
            val selected = selectedTab == tab
            RDQuietButton(
                onClick = { onSelectTab(tab) },
                isSelected = selected,
                modifier = Modifier.weight(1f),
                contentPadding = PaddingValues(horizontal = 8.dp, vertical = 8.dp),
            ) {
                Text(
                    text = tab.title,
                    fontSize = 13.sp,
                    fontWeight = if (selected) FontWeight.Bold else FontWeight.Medium,
                )
            }
        }
    }
    HorizontalDivider(color = palette.line)
}

@Composable
private fun FilesTabContent(
    state: LiteConsoleUiState,
    onNavigate: (String?) -> Unit,
    onPickMedia: () -> Unit,
    onPickDocument: () -> Unit,
    onDownloadFile: (RemoteFileEntry) -> Unit,
    onCancelTransfer: () -> Unit,
    onDismissTransfer: () -> Unit,
    onRequestPin: () -> Unit,
) {
    val palette = LocalMobilePalette.current

    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = 14.dp, vertical = 10.dp),
        verticalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        // Upload actions row
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            RDPrimaryButton(
                onClick = onPickMedia,
                enabled = !state.filesFeatureDisabled && !state.filesUnsupported,
                modifier = Modifier.weight(1f),
                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 9.dp),
            ) {
                Icon(Icons.Rounded.PhotoLibrary, contentDescription = null, modifier = Modifier.size(16.dp))
                Spacer(Modifier.width(5.dp))
                Text("选相册原图/视频直传", fontSize = 12.5.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
            RDQuietButton(
                onClick = onPickDocument,
                enabled = !state.filesFeatureDisabled && !state.filesUnsupported,
                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 9.dp),
            ) {
                Icon(Icons.Rounded.UploadFile, contentDescription = null, modifier = Modifier.size(16.dp))
                Spacer(Modifier.width(4.dp))
                Text("选文件上传", fontSize = 12.5.sp)
            }
        }

        // Active transfer progress bar
        state.activeTransfer?.let { transfer ->
            TransferProgressBanner(
                transfer = transfer,
                onCancel = onCancelTransfer,
                onDismiss = onDismissTransfer,
            )
        }

        // Quick Links & Roots chips
        if (state.quickLinks.isNotEmpty() || state.roots.isNotEmpty()) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                for (link in state.quickLinks) {
                    val label = when (link.kind.lowercase(Locale.ROOT)) {
                        "home" -> "主目录"
                        "desktop" -> "桌面"
                        "downloads" -> "下载"
                        else -> link.name
                    }
                    RDQuietButton(
                        onClick = { onNavigate(link.path) },
                        isSelected = state.currentPath.equals(link.path, ignoreCase = true),
                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 6.dp),
                    ) {
                        Text(label, fontSize = 12.sp)
                    }
                }
                for (root in state.roots) {
                    RDQuietButton(
                        onClick = { onNavigate(root.path) },
                        isSelected = state.currentPath.equals(root.path, ignoreCase = true),
                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 6.dp),
                    ) {
                        Text(root.name, fontSize = 12.sp, fontFamily = FontFamily.Monospace)
                    }
                }
            }
        }

        // Current path bar with Back button
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(10.dp))
                .background(palette.card)
                .border(1.dp, palette.line, RoundedCornerShape(10.dp))
                .padding(horizontal = 10.dp, vertical = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            if (!state.parentPath.isNullOrBlank()) {
                IconButton(
                    onClick = { onNavigate(state.parentPath) },
                    modifier = Modifier.size(28.dp),
                ) {
                    Icon(
                        imageVector = Icons.AutoMirrored.Rounded.ArrowBack,
                        contentDescription = "上一级目录",
                        tint = palette.accent,
                        modifier = Modifier.size(18.dp),
                    )
                }
            } else {
                Icon(
                    imageVector = Icons.Rounded.FolderOpen,
                    contentDescription = null,
                    tint = palette.accent,
                    modifier = Modifier.size(18.dp),
                )
            }
            Text(
                text = state.currentPath ?: "默认目录",
                fontSize = 12.sp,
                fontFamily = FontFamily.Monospace,
                color = palette.ink,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f),
            )
            if (state.filesLoading) {
                CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp, color = palette.accent)
            }
        }

        when {
            state.filesFeatureDisabled -> {
                FeatureNoticeCard(
                    title = "被控端已关闭远程文件管理",
                    message = "请在被控端设置中开启「轻控制台文件管理」开关后再试。",
                )
            }
            state.filesUnsupported -> {
                FeatureNoticeCard(
                    title = "旧版节点暂不支持远程文件浏览",
                    message = "请将目标电脑的 RemoteDesk 升级至 v2.4 及以上版本。",
                )
            }
            state.filesError != null -> {
                RDSubtleCard(modifier = Modifier.fillMaxWidth()) {
                    Text(state.filesError, color = palette.danger, fontSize = 13.sp)
                    Spacer(Modifier.height(8.dp))
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        RDQuietButton(onClick = { onNavigate(state.currentPath) }) { Text("重试") }
                        RDQuietButton(onClick = onRequestPin) { Text("输入安全密码") }
                    }
                }
            }
            else -> {
                LazyColumn(
                    modifier = Modifier.weight(1f),
                    verticalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    if (state.entries.isEmpty() && !state.filesLoading) {
                        item {
                            Text(
                                text = "当前目录为空",
                                color = palette.muted,
                                fontSize = 13.sp,
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .padding(vertical = 28.dp),
                                textAlign = TextAlign.Center,
                            )
                        }
                    } else {
                        items(state.entries, key = { it.path }) { entry ->
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .clip(RoundedCornerShape(11.dp))
                                    .background(palette.card)
                                    .border(1.dp, palette.line, RoundedCornerShape(11.dp))
                                    .clickable {
                                        if (entry.isDirectory) {
                                            onNavigate(entry.path)
                                        } else {
                                            onDownloadFile(entry)
                                        }
                                    }
                                    .padding(horizontal = 12.dp, vertical = 10.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(10.dp),
                            ) {
                                Icon(
                                    imageVector = if (entry.isDirectory) Icons.Rounded.Folder else Icons.AutoMirrored.Rounded.InsertDriveFile,
                                    contentDescription = null,
                                    tint = if (entry.isDirectory) palette.accent else palette.muted,
                                    modifier = Modifier.size(22.dp),
                                )
                                Column(modifier = Modifier.weight(1f)) {
                                    Text(
                                        text = entry.name,
                                        fontSize = 13.5.sp,
                                        fontWeight = FontWeight.Medium,
                                        color = palette.ink,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis,
                                    )
                                    if (!entry.isDirectory) {
                                        Text(
                                            text = LiteConsolePolicy.formatByteSize(entry.sizeBytes),
                                            fontSize = 11.5.sp,
                                            color = palette.muted,
                                        )
                                    }
                                }
                                if (!entry.isDirectory) {
                                    Icon(
                                        imageVector = Icons.Rounded.Download,
                                        contentDescription = "下载到手机",
                                        tint = palette.accent,
                                        modifier = Modifier.size(18.dp),
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun TransferProgressBanner(
    transfer: LiteConsoleTransferState,
    onCancel: () -> Unit,
    onDismiss: () -> Unit,
) {
    val palette = LocalMobilePalette.current
    RDSubtleCard(modifier = Modifier.fillMaxWidth()) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween,
        ) {
            Text(
                text = "${if (transfer.isUpload) "上传" else "下载"}：${transfer.fileName}",
                fontSize = 13.sp,
                fontWeight = FontWeight.SemiBold,
                color = palette.ink,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f),
            )
            if (transfer.isFinished) {
                TextButton(onClick = onDismiss) {
                    Text("关闭", fontSize = 12.sp, color = palette.muted)
                }
            } else {
                TextButton(onClick = onCancel) {
                    Text("取消", fontSize = 12.sp, color = palette.danger)
                }
            }
        }
        if (!transfer.isFinished) {
            LinearProgressIndicator(
                progress = { transfer.fraction },
                modifier = Modifier
                    .fillMaxWidth()
                    .height(6.dp)
                    .clip(CircleShape),
                color = palette.accent,
                trackColor = palette.line,
            )
            Spacer(Modifier.height(4.dp))
        }
        Text(
            text = transfer.error ?: buildString {
                append(transfer.statusText)
                if (transfer.totalBytes > 0L && !transfer.isFinished) {
                    append(" · ")
                    append(LiteConsolePolicy.formatByteSize(transfer.bytesTransferred))
                    append(" / ")
                    append(LiteConsolePolicy.formatByteSize(transfer.totalBytes))
                }
            },
            fontSize = 11.5.sp,
            color = if (transfer.error != null) palette.danger else palette.muted,
        )
    }
}

@Composable
private fun ProcessesTabContent(
    state: LiteConsoleUiState,
    onQueryChange: (String) -> Unit,
    onSortChange: (ProcessSortOrder) -> Unit,
    onRefresh: () -> Unit,
    onRequestKill: (RemoteProcessInfo) -> Unit,
    onRequestPin: () -> Unit,
) {
    val palette = LocalMobilePalette.current

    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = 14.dp, vertical = 10.dp),
        verticalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        RDTextField(
            value = state.processSearchQuery,
            onValueChange = onQueryChange,
            placeholder = "搜索进程名、PID 或用户…",
            trailingIcon = {
                if (state.processSearchQuery.isNotEmpty()) {
                    IconButton(onClick = { onQueryChange("") }) {
                        Icon(Icons.Rounded.Close, contentDescription = "清除", tint = palette.muted, modifier = Modifier.size(18.dp))
                    }
                } else {
                    Icon(Icons.Rounded.Search, contentDescription = null, tint = palette.muted, modifier = Modifier.size(18.dp))
                }
            },
        )

        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Row(
                modifier = Modifier
                    .weight(1f)
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                for (order in ProcessSortOrder.entries) {
                    RDQuietButton(
                        onClick = { onSortChange(order) },
                        isSelected = state.processSortBy == order,
                        contentPadding = PaddingValues(horizontal = 11.dp, vertical = 6.dp),
                    ) {
                        Text(order.label, fontSize = 12.sp)
                    }
                }
            }
            RDQuietButton(
                onClick = onRefresh,
                enabled = !state.processesLoading,
                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 6.dp),
            ) {
                Icon(Icons.Rounded.Refresh, contentDescription = "刷新进程", modifier = Modifier.size(15.dp))
                Spacer(Modifier.width(4.dp))
                Text("刷新", fontSize = 12.sp)
            }
        }

        when {
            state.processesFeatureDisabled -> {
                FeatureNoticeCard(
                    title = "被控端已关闭远程进程管理",
                    message = "请在被控端设置中开启「轻控制台进程管理」开关后再试。",
                )
            }
            state.processesUnsupported -> {
                FeatureNoticeCard(
                    title = "旧版节点暂不支持远程进程管理",
                    message = "请将目标电脑的 RemoteDesk 升级至 v2.4 及以上版本。",
                )
            }
            state.processesError != null -> {
                RDSubtleCard(modifier = Modifier.fillMaxWidth()) {
                    Text(state.processesError, color = palette.danger, fontSize = 13.sp)
                    Spacer(Modifier.height(8.dp))
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        RDQuietButton(onClick = onRefresh) { Text("重试") }
                        RDQuietButton(onClick = onRequestPin) { Text("输入安全密码") }
                    }
                }
            }
            else -> {
                val list = state.filteredProcesses
                LazyColumn(
                    modifier = Modifier.weight(1f),
                    verticalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    items(list, key = { "${it.pid}-${it.name}" }) { proc ->
                        val protectedProc = proc.isProtected || LiteConsolePolicy.isProtectedProcess(proc.name, proc.pid)
                        val isKilling = state.killingPid == proc.pid
                        val gpuUsageLabel = LiteConsolePolicy.formatProcessGpuUsage(proc.gpuPercent, proc.gpuMemoryMb)
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clip(RoundedCornerShape(11.dp))
                                .background(palette.card)
                                .border(1.dp, palette.line, RoundedCornerShape(11.dp))
                                .padding(horizontal = 12.dp, vertical = 10.dp),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                                Row(
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                                ) {
                                    Text(
                                        text = proc.name,
                                        fontSize = 13.5.sp,
                                        fontWeight = FontWeight.SemiBold,
                                        color = palette.ink,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis,
                                        modifier = Modifier.weight(1f, fill = false),
                                    )
                                    if (protectedProc) {
                                        RDStatusBadge("受保护", tone = RDBadgeTone.WARNING)
                                    }
                                }
                                Text(
                                    text = buildString {
                                        append("PID ${proc.pid}")
                                        append(String.format(Locale.US, " · CPU %.1f%%", proc.cpuPercent))
                                        append(String.format(Locale.US, " · %.0f MB", proc.memoryMb))
                                        if (gpuUsageLabel == null && state.processSortBy == ProcessSortOrder.GPU) {
                                            append(" · GPU -")
                                        }
                                        proc.userName?.takeIf { it.isNotBlank() }?.let { append(" · $it") }
                                    },
                                    fontSize = 11.5.sp,
                                    fontFamily = FontFamily.Monospace,
                                    color = palette.muted,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                )
                                if (gpuUsageLabel != null) {
                                    val gpuTone = when {
                                        (proc.gpuPercent ?: 0.0) >= 85.0 -> RDBadgeTone.DANGER
                                        (proc.gpuPercent ?: 0.0) >= 50.0 -> RDBadgeTone.WARNING
                                        else -> RDBadgeTone.PURPLE
                                    }
                                    RDStatusBadge(
                                        text = gpuUsageLabel,
                                        tone = gpuTone,
                                    )
                                }
                            }
                            RDQuietButton(
                                onClick = { onRequestKill(proc) },
                                enabled = !protectedProc && !isKilling,
                                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 6.dp),
                            ) {
                                Text(
                                    text = if (isKilling) "结束中…" else "结束",
                                    fontSize = 12.sp,
                                    color = if (protectedProc) palette.muted else palette.danger,
                                )
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun TerminalTabContent(
    state: LiteConsoleUiState,
    onSendCommand: (String) -> Unit,
    onSendSignal: (String) -> Unit,
    onClear: () -> Unit,
    onReconnect: () -> Unit,
    onRequestPin: () -> Unit,
) {
    val palette = LocalMobilePalette.current
    var commandInput by remember { mutableStateOf("") }
    val scrollState = rememberScrollState()

    LaunchedEffect(state.terminalOutput.length) {
        scrollState.animateScrollTo(scrollState.maxValue)
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = 14.dp, vertical = 10.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        if (state.terminalFeatureDisabled) {
            FeatureNoticeCard(
                title = "被控端未开启「迷你终端」",
                message = "出于最小权限安全原则，远程迷你终端默认关闭。请在被控端设置中显式开启「允许远程迷你终端」后再点重连。",
                actionLabel = "重新检测连接",
                onAction = onReconnect,
            )
            return@Column
        }

        if (state.terminalUnsupported) {
            FeatureNoticeCard(
                title = "旧版节点暂不支持迷你终端",
                message = "请将目标电脑的 RemoteDesk 升级至 v2.4 及以上版本。",
            )
            return@Column
        }

        // Status & quick commands row
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .horizontalScroll(rememberScrollState()),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            RDStatusBadge(
                text = when {
                    state.terminalConnected -> state.terminalShell ?: "已连接"
                    state.terminalConnecting -> "连接中…"
                    else -> "未连接"
                },
                tone = when {
                    state.terminalConnected -> RDBadgeTone.READY
                    state.terminalConnecting -> RDBadgeTone.WARNING
                    else -> RDBadgeTone.NEUTRAL
                },
            )
            QuickChipButton("nvidia-smi", enabled = state.terminalConnected) {
                onSendCommand("nvidia-smi")
            }
            QuickChipButton("git status", enabled = state.terminalConnected) {
                onSendCommand("git status")
            }
            QuickChipButton("Ctrl+C", enabled = state.terminalConnected) {
                onSendSignal("SIGINT")
            }
            QuickChipButton("清屏", enabled = true) {
                onClear()
            }
            QuickChipButton("重连", enabled = !state.terminalConnecting) {
                onReconnect()
            }
        }

        state.terminalError?.let { err ->
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(10.dp))
                    .background(palette.dangerSoft)
                    .padding(horizontal = 10.dp, vertical = 7.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Text(err, color = palette.danger, fontSize = 12.sp, modifier = Modifier.weight(1f))
                TextButton(onClick = onRequestPin) {
                    Text("安全密码", fontSize = 12.sp, color = palette.accent)
                }
            }
        }

        // Dark monospace terminal output console
        Box(
            modifier = Modifier
                .weight(1f)
                .fillMaxWidth()
                .clip(RoundedCornerShape(12.dp))
                .background(Color(0xFF0D1117))
                .border(1.dp, Color(0xFF30363D), RoundedCornerShape(12.dp))
                .padding(12.dp),
        ) {
            Text(
                text = state.terminalOutput.ifEmpty {
                    if (state.terminalConnecting) "正在通过 TCP 47999 WebSocket 连接远程终端…"
                    else "终端就绪，请输入命令或点击上方快捷指令。"
                },
                color = Color(0xFFE6EDF3),
                fontFamily = FontFamily.Monospace,
                fontSize = 12.sp,
                lineHeight = 17.sp,
                modifier = Modifier
                    .fillMaxSize()
                    .verticalScroll(scrollState),
            )
        }

        // Command input bar
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            RDTextField(
                value = commandInput,
                onValueChange = { commandInput = it },
                placeholder = "输入命令后发送…",
                modifier = Modifier.weight(1f),
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Send),
                keyboardActions = KeyboardActions(
                    onSend = {
                        if (state.terminalConnected && commandInput.isNotEmpty()) {
                            onSendCommand(commandInput)
                            commandInput = ""
                        }
                    },
                ),
            )
            RDPrimaryButton(
                onClick = {
                    if (commandInput.isNotEmpty()) {
                        onSendCommand(commandInput)
                        commandInput = ""
                    }
                },
                enabled = state.terminalConnected && commandInput.isNotEmpty(),
                contentPadding = PaddingValues(horizontal = 14.dp, vertical = 12.dp),
            ) {
                Icon(Icons.AutoMirrored.Rounded.Send, contentDescription = "发送命令", modifier = Modifier.size(18.dp))
            }
        }
    }
}

@Composable
private fun QuickChipButton(
    label: String,
    enabled: Boolean,
    onClick: () -> Unit,
) {
    RDQuietButton(
        onClick = onClick,
        enabled = enabled,
        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 5.dp),
    ) {
        Text(
            text = label,
            fontSize = 11.5.sp,
            fontFamily = if (label.all { it.code < 128 }) FontFamily.Monospace else FontFamily.Default,
        )
    }
}

@Composable
private fun FeatureNoticeCard(
    title: String,
    message: String,
    actionLabel: String? = null,
    onAction: (() -> Unit)? = null,
) {
    val palette = LocalMobilePalette.current
    RDCard(modifier = Modifier.fillMaxWidth()) {
        Column(
            modifier = Modifier.fillMaxWidth(),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                Icon(
                    imageVector = Icons.Rounded.Shield,
                    contentDescription = null,
                    tint = palette.warning,
                    modifier = Modifier.size(20.dp),
                )
                Text(title, fontSize = 14.5.sp, fontWeight = FontWeight.Bold, color = palette.ink)
            }
            Text(message, fontSize = 13.sp, color = palette.muted)
            if (actionLabel != null && onAction != null) {
                RDQuietButton(onClick = onAction) {
                    Text(actionLabel, fontSize = 12.5.sp)
                }
            }
        }
    }
}
