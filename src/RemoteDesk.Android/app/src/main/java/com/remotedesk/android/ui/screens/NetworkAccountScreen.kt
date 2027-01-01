package com.remotedesk.android.ui.screens

import android.content.Intent
import android.net.Uri
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.HelpOutline
import androidx.compose.material.icons.automirrored.rounded.OpenInNew
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.AutoAwesome
import androidx.compose.material.icons.rounded.CameraAlt
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.ContentCopy
import androidx.compose.material.icons.rounded.ContentPaste
import androidx.compose.material.icons.rounded.Delete
import androidx.compose.material.icons.rounded.ExpandLess
import androidx.compose.material.icons.rounded.ExpandMore
import androidx.compose.material.icons.rounded.Hub
import androidx.compose.material.icons.rounded.QrCode2
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.RestartAlt
import androidx.compose.material.icons.rounded.Shield
import androidx.compose.material.icons.rounded.Sync
import androidx.compose.material.icons.rounded.Visibility
import androidx.compose.material.icons.rounded.VisibilityOff
import androidx.compose.material.icons.rounded.Warning
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.remotedesk.android.models.AccountSettings
import com.remotedesk.android.models.DirectP2PInviteUri
import com.remotedesk.android.models.EasyTierRouteMode
import com.remotedesk.android.models.NetworkHelpContent
import com.remotedesk.android.models.NetworkHelpStep
import com.remotedesk.android.models.NetworkMode
import com.remotedesk.android.ui.qr.DirectP2PQrDisplayDialog
import com.remotedesk.android.ui.qr.DirectP2PQrScannerDialog
import com.remotedesk.android.ui.theme.LocalMobilePalette
import com.remotedesk.android.ui.theme.RDBadgeTone
import com.remotedesk.android.ui.theme.RDCard
import com.remotedesk.android.ui.theme.RDDangerButton
import com.remotedesk.android.ui.theme.RDPrimaryButton
import com.remotedesk.android.ui.theme.RDQuietButton
import com.remotedesk.android.ui.theme.RDStatusBadge
import com.remotedesk.android.ui.theme.RDSubtleCard
import com.remotedesk.android.ui.theme.RDTextField
import com.remotedesk.android.ui.viewmodel.MobileAppUiState
import com.remotedesk.android.ui.viewmodel.MobileAppViewModel
import com.remotedesk.android.ui.viewmodel.TlsFingerprintMismatchPrompt
import kotlinx.coroutines.delay

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun NetworkAccountScreen(
    uiState: MobileAppUiState,
    viewModel: MobileAppViewModel,
    isTablet: Boolean,
    onSwitchToDevicesTab: () -> Unit,
) {
    val palette = LocalMobilePalette.current
    val horizontalPad = if (isTablet) 24.dp else 16.dp
    val cardSpacing = if (isTablet) 16.dp else 12.dp
    var showNetworkHelpDialog by remember { mutableStateOf(false) }
    var showQrDisplayDialog by remember { mutableStateOf(false) }
    var showQrScannerDialog by remember { mutableStateOf(false) }
    var showPasteImportBox by remember { mutableStateOf(false) }
    var showResetRotationConfirm by remember { mutableStateOf(false) }

    Scaffold(
        containerColor = palette.windowSurface,
        topBar = {
            TopAppBar(
                title = {
                    Text(
                        text = "网络与账号",
                        fontWeight = FontWeight.Bold,
                        color = palette.ink,
                    )
                },
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = palette.windowSurface,
                    titleContentColor = palette.ink,
                ),
            )
        },
    ) { innerPadding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding)
                .verticalScroll(rememberScrollState())
                .padding(horizontal = horizontalPad, vertical = if (isTablet) 16.dp else 10.dp),
            verticalArrangement = Arrangement.spacedBy(cardSpacing),
        ) {
            NetworkModeSwitcherCard(
                uiState = uiState,
                viewModel = viewModel,
                isTablet = isTablet,
            )

            if (uiState.isDirectP2PMode) {
                DirectP2PSetupCard(
                    uiState = uiState,
                    viewModel = viewModel,
                    isTablet = isTablet,
                    showPasteImportBox = showPasteImportBox,
                    onTogglePasteImportBox = { showPasteImportBox = it },
                    onOpenQrDisplay = { showQrDisplayDialog = true },
                    onOpenQrScanner = { showQrScannerDialog = true },
                    onRequestResetRotation = { showResetRotationConfirm = true },
                    onOpenNetworkHelp = { showNetworkHelpDialog = true },
                )
            } else {
                AccountSyncCard(
                    uiState = uiState,
                    viewModel = viewModel,
                    isTablet = isTablet,
                    onOpenNetworkHelp = { showNetworkHelpDialog = true },
                )
            }

            EasyTierNoTunCard(uiState = uiState, viewModel = viewModel, isTablet = isTablet)
            PeerTopologyCard(
                uiState = uiState,
                viewModel = viewModel,
                isTablet = isTablet,
                onSwitchToDevicesTab = onSwitchToDevicesTab,
            )
            Spacer(Modifier.height(8.dp))
        }
    }

    if (showNetworkHelpDialog) {
        NetworkHelpDialog(
            isTablet = isTablet,
            onDismiss = { showNetworkHelpDialog = false },
            onShowBanner = { message, tone -> viewModel.showBanner(message, tone) },
        )
    }

    val inviteUri = uiState.directP2PInviteUri
    if (showQrDisplayDialog && !inviteUri.isNullOrBlank()) {
        DirectP2PQrDisplayDialog(
            inviteUri = inviteUri,
            label = uiState.settings.directP2P?.label,
            onCopyUri = {
                viewModel.copyToClipboard(inviteUri)
                viewModel.showBanner("已复制 P2P 组网口令。", RDBadgeTone.READY)
            },
            onDismiss = { showQrDisplayDialog = false },
        )
    }

    if (showQrScannerDialog) {
        DirectP2PQrScannerDialog(
            onScannedUri = { scanned ->
                showQrScannerDialog = false
                val err = viewModel.importDirectP2PInviteUri(scanned)
                if (err != null) {
                    viewModel.showBanner(err, RDBadgeTone.DANGER)
                }
            },
            onFallbackPaste = {
                showQrScannerDialog = false
                showPasteImportBox = true
            },
            onDismiss = { showQrScannerDialog = false },
        )
    }

    if (showResetRotationConfirm) {
        AlertDialog(
            onDismissRequest = { showResetRotationConfirm = false },
            containerColor = palette.card,
            titleContentColor = palette.ink,
            textContentColor = palette.muted,
            title = { Text("确认重置组网口令", fontWeight = FontWeight.Bold) },
            text = {
                Text("重置后会重新生成全新的组网名称、密钥与 HKDF 鉴权凭证，旧口令上的其他设备将自动失去访问权限，需要重新扫码或粘贴导入新口令。")
            },
            confirmButton = {
                TextButton(
                    onClick = {
                        showResetRotationConfirm = false
                        viewModel.resetDirectP2PKeyRotation()
                    },
                ) {
                    Text("确认重置", color = palette.danger, fontWeight = FontWeight.SemiBold)
                }
            },
            dismissButton = {
                TextButton(onClick = { showResetRotationConfirm = false }) {
                    Text("取消", color = palette.muted)
                }
            },
        )
    }

    uiState.pendingTlsMismatchPrompt?.let { prompt ->
        TofuTlsMismatchDialog(
            prompt = prompt,
            onDismiss = { viewModel.dismissTlsMismatchPrompt() },
            onTrustAndRetry = { viewModel.trustPendingTlsFingerprintAndRetry() },
        )
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun NetworkModeSwitcherCard(
    uiState: MobileAppUiState,
    viewModel: MobileAppViewModel,
    isTablet: Boolean,
) {
    val palette = LocalMobilePalette.current
    val isP2P = uiState.isDirectP2PMode
    val options = listOf(
        NetworkMode.DIRECT_P2P to "免服务器 P2P 组网",
        NetworkMode.CLOUD_SYNC to "自建云同步账号",
    )

    RDCard(padding = if (isTablet) 18.dp else 14.dp) {
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Text(
                    text = "组网模式",
                    fontSize = if (isTablet) 16.5.sp else 15.5.sp,
                    fontWeight = FontWeight.Bold,
                    color = palette.ink,
                )
                RDStatusBadge(
                    text = if (isP2P) "无服务器 P2P" else "云同步模式",
                    tone = if (isP2P) RDBadgeTone.PURPLE else RDBadgeTone.ACCENT,
                )
            }

            SingleChoiceSegmentedButtonRow(modifier = Modifier.fillMaxWidth()) {
                options.forEachIndexed { idx, (mode, label) ->
                    val selected = if (mode == NetworkMode.DIRECT_P2P) isP2P else !isP2P
                    SegmentedButton(
                        selected = selected,
                        onClick = { viewModel.switchNetworkMode(mode) },
                        shape = SegmentedButtonDefaults.itemShape(index = idx, count = options.size),
                        colors = SegmentedButtonDefaults.colors(
                            activeContainerColor = palette.accentSoft,
                            activeContentColor = palette.accent,
                            inactiveContainerColor = palette.quiet,
                            inactiveContentColor = palette.muted,
                        ),
                    ) {
                        Text(
                            text = label,
                            fontSize = 12.5.sp,
                            fontWeight = FontWeight.SemiBold,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                }
            }

            Text(
                text = "两种模式互斥运行，各自保留独立配置可一键切换；本地手动添加的局域网设备始终保留。",
                fontSize = 11.5.sp,
                lineHeight = 16.sp,
                color = palette.muted,
            )
        }
    }
}

@Composable
private fun DirectP2PSetupCard(
    uiState: MobileAppUiState,
    viewModel: MobileAppViewModel,
    isTablet: Boolean,
    showPasteImportBox: Boolean,
    onTogglePasteImportBox: (Boolean) -> Unit,
    onOpenQrDisplay: () -> Unit,
    onOpenQrScanner: () -> Unit,
    onRequestResetRotation: () -> Unit,
    onOpenNetworkHelp: () -> Unit,
) {
    val palette = LocalMobilePalette.current
    val sectionSize = if (isTablet) 16.5.sp else 15.5.sp
    val p2p = uiState.settings.directP2P
    var advancedExpanded by remember { mutableStateOf(false) }
    var publicPeersExpanded by remember { mutableStateOf(false) }

    RDCard(padding = if (isTablet) 18.dp else 14.dp) {
        Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.Top,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Column(
                    modifier = Modifier.weight(1f),
                    verticalArrangement = Arrangement.spacedBy(3.dp),
                ) {
                    Text(
                        text = "免服务器 P2P 组网",
                        fontSize = sectionSize,
                        fontWeight = FontWeight.Bold,
                        color = palette.ink,
                    )
                    Text(
                        text = "无需自建服务器，通过高熵口令与 HKDF 离线鉴权直连本人设备",
                        fontSize = 12.sp,
                        color = palette.muted,
                    )
                }
                Spacer(Modifier.width(8.dp))
                Column(
                    horizontalAlignment = Alignment.End,
                    verticalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    RDStatusBadge(
                        text = if (uiState.hasDirectP2PCredentials) "已配置" else "未配置",
                        tone = if (uiState.hasDirectP2PCredentials) RDBadgeTone.READY else RDBadgeTone.NEUTRAL,
                    )
                    RDQuietButton(
                        onClick = onOpenNetworkHelp,
                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 5.dp),
                    ) {
                        Icon(
                            imageVector = Icons.AutoMirrored.Rounded.HelpOutline,
                            contentDescription = null,
                            modifier = Modifier.size(14.dp),
                        )
                        Spacer(Modifier.width(4.dp))
                        Text("组网帮助", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                    }
                }
            }

            if (!uiState.hasDirectP2PCredentials || p2p == null) {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    RDPrimaryButton(
                        onClick = { viewModel.createDirectP2PMesh() },
                        modifier = Modifier.fillMaxWidth(),
                        contentPadding = PaddingValues(vertical = 11.dp),
                    ) {
                        Icon(Icons.Rounded.Hub, contentDescription = null, modifier = Modifier.size(17.dp))
                        Spacer(Modifier.width(6.dp))
                        Text("一键创建私密 P2P 组网", fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
                    }

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        RDQuietButton(
                            onClick = onOpenQrScanner,
                            modifier = Modifier.weight(1f),
                            contentPadding = PaddingValues(vertical = 10.dp),
                        ) {
                            Icon(Icons.Rounded.CameraAlt, contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(5.dp))
                            Text("扫码导入", fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
                        }
                        RDQuietButton(
                            onClick = { onTogglePasteImportBox(!showPasteImportBox) },
                            modifier = Modifier.weight(1f),
                            contentPadding = PaddingValues(vertical = 10.dp),
                        ) {
                            Icon(Icons.Rounded.ContentPaste, contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(5.dp))
                            Text("粘贴口令导入", fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
                        }
                    }
                }
            } else {
                // Active mesh summary & invite URI box
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    InfoTile(
                        "组网名称",
                        p2p.label?.takeIf { it.isNotBlank() } ?: p2p.networkName,
                        accent = false,
                        modifier = Modifier.weight(1f),
                    )
                    InfoTile(
                        "在线 P2P 设备",
                        "${uiState.onlineDirectP2PDeviceCount} / ${uiState.directP2PDevices.size}",
                        accent = true,
                        modifier = Modifier.weight(1f),
                    )
                }

                RDSubtleCard(padding = 12.dp, modifier = Modifier.fillMaxWidth()) {
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.SpaceBetween,
                        ) {
                            Text(
                                text = "组网口令 URI",
                                fontSize = 12.5.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = palette.ink,
                            )
                            RDStatusBadge("HKDF-SHA256 鉴权", tone = RDBadgeTone.READY)
                        }

                        SelectionContainer {
                            Text(
                                text = if (uiState.directP2PInviteUriRevealed) {
                                    uiState.directP2PInviteUri ?: "--"
                                } else {
                                    uiState.directP2PMaskedInviteUri.ifEmpty { "••••••••" }
                                },
                                fontSize = 11.5.sp,
                                fontFamily = FontFamily.Monospace,
                                color = palette.ink,
                                lineHeight = 16.sp,
                            )
                        }

                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            RDPrimaryButton(
                                onClick = {
                                    val plain = uiState.directP2PInviteUri
                                    if (!plain.isNullOrBlank()) {
                                        viewModel.copyToClipboard(plain)
                                        viewModel.showBanner("已复制 P2P 组网口令。", RDBadgeTone.READY)
                                    }
                                },
                                modifier = Modifier.weight(1f),
                                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
                            ) {
                                Icon(Icons.Rounded.ContentCopy, contentDescription = null, modifier = Modifier.size(15.dp))
                                Spacer(Modifier.width(4.dp))
                                Text("复制口令", fontSize = 12.5.sp, fontWeight = FontWeight.SemiBold)
                            }
                            RDQuietButton(
                                onClick = onOpenQrDisplay,
                                enabled = !uiState.directP2PInviteUri.isNullOrBlank(),
                                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
                            ) {
                                Icon(Icons.Rounded.QrCode2, contentDescription = null, modifier = Modifier.size(15.dp))
                                Spacer(Modifier.width(4.dp))
                                Text("二维码", fontSize = 12.5.sp)
                            }
                            RDQuietButton(
                                onClick = { viewModel.setDirectP2PInviteUriRevealed(!uiState.directP2PInviteUriRevealed) },
                                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
                            ) {
                                Icon(
                                    imageVector = if (uiState.directP2PInviteUriRevealed) Icons.Rounded.VisibilityOff else Icons.Rounded.Visibility,
                                    contentDescription = null,
                                    modifier = Modifier.size(15.dp),
                                )
                                Spacer(Modifier.width(4.dp))
                                Text(if (uiState.directP2PInviteUriRevealed) "隐藏" else "显示", fontSize = 12.5.sp)
                            }
                        }

                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            RDQuietButton(
                                onClick = onOpenQrScanner,
                                modifier = Modifier.weight(1f),
                                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
                            ) {
                                Icon(Icons.Rounded.CameraAlt, contentDescription = null, modifier = Modifier.size(15.dp))
                                Spacer(Modifier.width(4.dp))
                                Text("扫码导入", fontSize = 12.5.sp)
                            }
                            RDQuietButton(
                                onClick = { onTogglePasteImportBox(!showPasteImportBox) },
                                modifier = Modifier.weight(1f),
                                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
                            ) {
                                Icon(Icons.Rounded.ContentPaste, contentDescription = null, modifier = Modifier.size(15.dp))
                                Spacer(Modifier.width(4.dp))
                                Text("粘贴导入", fontSize = 12.5.sp)
                            }
                            RDDangerButton(
                                onClick = onRequestResetRotation,
                                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
                            ) {
                                Icon(Icons.Rounded.RestartAlt, contentDescription = null, modifier = Modifier.size(15.dp))
                                Spacer(Modifier.width(4.dp))
                                Text("重置", fontSize = 12.5.sp)
                            }
                        }
                    }
                }

                // Security boundary notice
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(10.dp))
                        .background(palette.warningSoft)
                        .padding(horizontal = 10.dp, vertical = 8.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalAlignment = Alignment.Top,
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Warning,
                        contentDescription = null,
                        tint = palette.warning,
                        modifier = Modifier.size(16.dp).padding(top = 1.dp),
                    )
                    Text(
                        text = "安全提示：此口令包含私密组网密钥与设备控制鉴权凭证，拥有同等控制权限，请仅在自己的设备间使用；如需分享他人临时协作，建议先在被控端开启独立安全密码。",
                        fontSize = 11.5.sp,
                        lineHeight = 16.sp,
                        color = palette.warning,
                    )
                }
            }

            // Paste import panel (accessible in both unconfigured & configured states)
            AnimatedVisibility(visible = showPasteImportBox || !uiState.hasDirectP2PCredentials) {
                RDSubtleCard(padding = 12.dp, modifier = Modifier.fillMaxWidth()) {
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text(
                            text = "粘贴导入组网口令",
                            fontSize = 12.5.sp,
                            fontWeight = FontWeight.SemiBold,
                            color = palette.ink,
                        )
                        RDTextField(
                            value = uiState.directP2PPasteUriInput,
                            onValueChange = { viewModel.setDirectP2PPasteUriInput(it) },
                            placeholder = "remotedesk://p2p/v1/...",
                            singleLine = false,
                        )
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            RDPrimaryButton(
                                onClick = {
                                    val err = viewModel.importDirectP2PInviteUri(uiState.directP2PPasteUriInput)
                                    if (err == null) {
                                        onTogglePasteImportBox(false)
                                    }
                                },
                                enabled = uiState.directP2PPasteUriInput.isNotBlank(),
                                modifier = Modifier.weight(1f),
                                contentPadding = PaddingValues(vertical = 9.dp),
                            ) {
                                Text("导入并加入组网", fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
                            }
                            if (uiState.hasDirectP2PCredentials) {
                                RDQuietButton(
                                    onClick = { onTogglePasteImportBox(false) },
                                    contentPadding = PaddingValues(horizontal = 12.dp, vertical = 9.dp),
                                ) {
                                    Text("收起", fontSize = 13.sp)
                                }
                            }
                        }
                    }
                }
            }

            // Collapsible Advanced Custom Parameters
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(10.dp))
                    .clickable { advancedExpanded = !advancedExpanded }
                    .padding(vertical = 4.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Text(
                    text = "高级参数自定义（强制强度校验）",
                    fontSize = 13.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = palette.ink,
                )
                Icon(
                    imageVector = if (advancedExpanded) Icons.Rounded.ExpandLess else Icons.Rounded.ExpandMore,
                    contentDescription = null,
                    tint = palette.muted,
                )
            }

            AnimatedVisibility(visible = advancedExpanded) {
                val strengthErr = remember(
                    uiState.directP2PAdvancedNetworkNameInput,
                    uiState.directP2PAdvancedNetworkSecretInput,
                ) {
                    if (uiState.directP2PAdvancedNetworkNameInput.isBlank() &&
                        uiState.directP2PAdvancedNetworkSecretInput.isBlank()
                    ) {
                        null
                    } else {
                        DirectP2PInviteUri.validateStrengthError(
                            uiState.directP2PAdvancedNetworkNameInput.trim(),
                            uiState.directP2PAdvancedNetworkSecretInput.trim(),
                        )
                    }
                }
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    LabeledInput("组网备注（可选，最多 32 字符）") {
                        RDTextField(
                            value = uiState.directP2PAdvancedLabelInput,
                            onValueChange = { viewModel.setDirectP2PAdvancedLabelInput(it) },
                            placeholder = "例如：家与公司直连组网",
                        )
                    }
                    LabeledInput("组网名称（≥ 10 字符，禁止常见弱名称）") {
                        RDTextField(
                            value = uiState.directP2PAdvancedNetworkNameInput,
                            onValueChange = { viewModel.setDirectP2PAdvancedNetworkNameInput(it) },
                            placeholder = "rdp2p-9f3a7c1e4b820d6a",
                        )
                    }
                    LabeledInput("组网密钥（≥ 16 字符，至少两类字符）") {
                        RDTextField(
                            value = uiState.directP2PAdvancedNetworkSecretInput,
                            onValueChange = { viewModel.setDirectP2PAdvancedNetworkSecretInput(it) },
                            placeholder = "高熵随机密钥",
                            visualTransformation = PasswordVisualTransformation(),
                        )
                    }
                    if (strengthErr != null) {
                        Text(text = strengthErr, fontSize = 11.5.sp, color = palette.warning)
                    }
                    RDQuietButton(
                        onClick = { viewModel.saveDirectP2PAdvancedConfig() },
                        enabled = strengthErr == null &&
                            uiState.directP2PAdvancedNetworkNameInput.isNotBlank() &&
                            uiState.directP2PAdvancedNetworkSecretInput.isNotBlank(),
                    ) {
                        Text("保存高级参数", fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
                    }
                }
            }

            // Collapsible Public Bootstrap Peers Manager
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(10.dp))
                    .clickable { publicPeersExpanded = !publicPeersExpanded }
                    .padding(vertical = 4.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Text(
                    text = "公共引导节点与自定义中继 (${uiState.activePublicRelayPeers.size})",
                    fontSize = 13.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = palette.ink,
                )
                Icon(
                    imageVector = if (publicPeersExpanded) Icons.Rounded.ExpandLess else Icons.Rounded.ExpandMore,
                    contentDescription = null,
                    tint = palette.muted,
                )
            }

            AnimatedVisibility(visible = publicPeersExpanded) {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween,
                    ) {
                        Text("启用内置 / 远程公共引导节点", fontSize = 12.5.sp, color = palette.ink)
                        Switch(
                            checked = p2p?.useBuiltinPublicPeers ?: true,
                            onCheckedChange = { viewModel.setDirectP2PUseBuiltinPublicPeers(it) },
                            enabled = p2p != null,
                            colors = SwitchDefaults.colors(checkedTrackColor = palette.accent),
                        )
                    }

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween,
                    ) {
                        Text(
                            text = "内置 / 已刷新公共节点",
                            fontSize = 12.sp,
                            fontWeight = FontWeight.SemiBold,
                            color = palette.muted,
                        )
                        RDQuietButton(
                            onClick = { viewModel.refreshPublicRelayCatalog() },
                            enabled = !uiState.isRefreshingPublicRelays,
                            contentPadding = PaddingValues(horizontal = 10.dp, vertical = 5.dp),
                        ) {
                            if (uiState.isRefreshingPublicRelays) {
                                CircularProgressIndicator(
                                    modifier = Modifier.size(13.dp),
                                    strokeWidth = 2.dp,
                                    color = palette.accent,
                                )
                                Spacer(Modifier.width(5.dp))
                            } else {
                                Icon(Icons.Rounded.Refresh, contentDescription = null, modifier = Modifier.size(14.dp))
                                Spacer(Modifier.width(4.dp))
                            }
                            Text("刷新公共节点", fontSize = 12.sp)
                        }
                    }

                    for (entry in uiState.activePublicRelayPeers) {
                        RDSubtleCard(padding = 8.dp, modifier = Modifier.fillMaxWidth()) {
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.SpaceBetween,
                            ) {
                                Column(modifier = Modifier.weight(1f)) {
                                    Text(
                                        text = entry.label,
                                        fontSize = 12.sp,
                                        fontWeight = FontWeight.SemiBold,
                                        color = palette.ink,
                                    )
                                    Text(
                                        text = entry.url,
                                        fontSize = 11.sp,
                                        fontFamily = FontFamily.Monospace,
                                        color = palette.muted,
                                    )
                                }
                                if (!entry.region.isNullOrBlank()) {
                                    RDStatusBadge(entry.region, tone = RDBadgeTone.NEUTRAL)
                                }
                            }
                        }
                    }

                    val customPeers = p2p?.peerUrls.orEmpty()
                    if (customPeers.isNotEmpty()) {
                        Text(
                            text = "自定义 / 私有中继节点（高优先级）",
                            fontSize = 12.sp,
                            fontWeight = FontWeight.SemiBold,
                            color = palette.muted,
                        )
                        for (customUrl in customPeers) {
                            RDSubtleCard(padding = 8.dp, modifier = Modifier.fillMaxWidth()) {
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.SpaceBetween,
                                ) {
                                    Text(
                                        text = customUrl,
                                        fontSize = 11.5.sp,
                                        fontFamily = FontFamily.Monospace,
                                        color = palette.ink,
                                        modifier = Modifier.weight(1f),
                                    )
                                    IconButton(
                                        onClick = { viewModel.removeDirectP2PCustomPeer(customUrl) },
                                        modifier = Modifier.size(28.dp),
                                    ) {
                                        Icon(
                                            imageVector = Icons.Rounded.Delete,
                                            contentDescription = "删除节点",
                                            tint = palette.danger,
                                            modifier = Modifier.size(16.dp),
                                        )
                                    }
                                }
                            }
                        }
                    }

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        RDTextField(
                            value = uiState.directP2PCustomPeerInput,
                            onValueChange = { viewModel.setDirectP2PCustomPeerInput(it) },
                            placeholder = "tcp://your-relay:11010",
                            modifier = Modifier.weight(1f),
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
                        )
                        RDQuietButton(
                            onClick = { viewModel.addDirectP2PCustomPeer() },
                            enabled = p2p != null && uiState.directP2PCustomPeerInput.isNotBlank(),
                            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 10.dp),
                        ) {
                            Icon(Icons.Rounded.Add, contentDescription = null, modifier = Modifier.size(15.dp))
                            Spacer(Modifier.width(3.dp))
                            Text("添加", fontSize = 12.5.sp)
                        }
                    }

                    val relayFb = uiState.directP2PPublicRelayFeedback
                    if (!relayFb.isNullOrBlank()) {
                        Text(text = relayFb, fontSize = 11.5.sp, color = palette.muted)
                    }
                }
            }

            val fb = uiState.directP2PFeedback
            if (!fb.isNullOrBlank()) {
                Text(
                    text = fb,
                    fontSize = 12.5.sp,
                    color = if (uiState.directP2PFeedbackIsError) palette.danger else palette.ready,
                )
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun AccountSyncCard(
    uiState: MobileAppUiState,
    viewModel: MobileAppViewModel,
    isTablet: Boolean,
    onOpenNetworkHelp: () -> Unit,
) {
    val palette = LocalMobilePalette.current
    val sectionSize = if (isTablet) 16.5.sp else 15.5.sp
    RDCard(padding = if (isTablet) 18.dp else 14.dp) {
        Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.Top,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Column(
                    modifier = Modifier.weight(1f),
                    verticalArrangement = Arrangement.spacedBy(3.dp),
                ) {
                    Text(
                        text = "账号云同步与自动组网",
                        fontSize = sectionSize,
                        fontWeight = FontWeight.Bold,
                        color = palette.ink,
                    )
                    Text(
                        text = "登录后自动获取虚拟组网参数、在线主机列表与 TOFU 零 PIN 静默授权",
                        fontSize = 12.sp,
                        color = palette.muted,
                    )
                }
                Spacer(Modifier.width(8.dp))
                if (isTablet) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        RDQuietButton(
                            onClick = onOpenNetworkHelp,
                            contentPadding = PaddingValues(horizontal = 11.dp, vertical = 6.dp),
                        ) {
                            Icon(
                                imageVector = Icons.AutoMirrored.Rounded.HelpOutline,
                                contentDescription = null,
                                modifier = Modifier.size(15.dp),
                            )
                            Spacer(Modifier.width(4.dp))
                            Text("组网帮助", fontSize = 12.5.sp, fontWeight = FontWeight.SemiBold)
                        }
                        RDStatusBadge(
                            text = if (uiState.isLoggedIn) "已登录" else "未登录",
                            tone = if (uiState.isLoggedIn) RDBadgeTone.READY else RDBadgeTone.NEUTRAL,
                        )
                    }
                } else {
                    Column(
                        horizontalAlignment = Alignment.End,
                        verticalArrangement = Arrangement.spacedBy(6.dp),
                    ) {
                        RDStatusBadge(
                            text = if (uiState.isLoggedIn) "已登录" else "未登录",
                            tone = if (uiState.isLoggedIn) RDBadgeTone.READY else RDBadgeTone.NEUTRAL,
                        )
                        RDQuietButton(
                            onClick = onOpenNetworkHelp,
                            contentPadding = PaddingValues(horizontal = 10.dp, vertical = 5.dp),
                        ) {
                            Icon(
                                imageVector = Icons.AutoMirrored.Rounded.HelpOutline,
                                contentDescription = null,
                                modifier = Modifier.size(14.dp),
                            )
                            Spacer(Modifier.width(4.dp))
                            Text("组网帮助", fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                        }
                    }
                }
            }

            val thumb = uiState.settings.account?.serverCertThumbprint
            if (!thumb.isNullOrEmpty()) {
                Row(
                    modifier = Modifier
                        .clip(RoundedCornerShape(8.dp))
                        .background(palette.purpleSoft)
                        .padding(horizontal = 10.dp, vertical = 6.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Shield,
                        contentDescription = null,
                        tint = palette.purple,
                        modifier = Modifier.size(15.dp),
                    )
                    Text(
                        text = "TOFU 证书指纹：${thumb.take(20)}…",
                        fontSize = 11.5.sp,
                        fontFamily = FontFamily.Monospace,
                        color = palette.purple,
                    )
                }
            }

            val acct = uiState.settings.account
            if (uiState.isLoggedIn && acct != null) {
                LoggedInAccountPanel(
                    acct = acct,
                    uiState = uiState,
                    viewModel = viewModel,
                    isTablet = isTablet,
                )
            } else {
                LoggedOutAccountPanel(uiState = uiState, viewModel = viewModel)
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun LoggedOutAccountPanel(
    uiState: MobileAppUiState,
    viewModel: MobileAppViewModel,
) {
    val palette = LocalMobilePalette.current
    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
        SingleChoiceSegmentedButtonRow(modifier = Modifier.fillMaxWidth()) {
            val options = listOf(false to "账号登录", true to "邀请码注册")
            options.forEachIndexed { idx, (isReg, label) ->
                SegmentedButton(
                    selected = uiState.isRegisterMode == isReg,
                    onClick = { viewModel.setRegisterMode(isReg) },
                    shape = SegmentedButtonDefaults.itemShape(index = idx, count = options.size),
                    colors = SegmentedButtonDefaults.colors(
                        activeContainerColor = palette.accentSoft,
                        activeContentColor = palette.accent,
                        inactiveContainerColor = palette.quiet,
                        inactiveContentColor = palette.muted,
                    ),
                ) {
                    Text(label, fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
                }
            }
        }

        LabeledInput("同步服务器地址") {
            RDTextField(
                value = uiState.syncServerUrlInput,
                onValueChange = { viewModel.setSyncServerUrlInput(it) },
                placeholder = "https://your-server:11020",
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
            )
        }

        LabeledInput("用户名") {
            RDTextField(
                value = uiState.syncUsernameInput,
                onValueChange = { viewModel.setSyncUsernameInput(it) },
                placeholder = "输入账号用户名",
            )
        }

        LabeledInput("密码") {
            RDTextField(
                value = uiState.syncPasswordInput,
                onValueChange = { viewModel.setSyncPasswordInput(it) },
                placeholder = "输入账号密码",
                visualTransformation = PasswordVisualTransformation(),
            )
        }

        if (uiState.isRegisterMode) {
            LabeledInput("服务器邀请码") {
                RDTextField(
                    value = uiState.syncInviteCodeInput,
                    onValueChange = { viewModel.setSyncInviteCodeInput(it) },
                    placeholder = "输入管理员提供的邀请码",
                )
            }
        }

        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            RDPrimaryButton(
                onClick = { viewModel.submitSyncAuth() },
                enabled = !uiState.isAuthBusy,
                modifier = Modifier.weight(1f),
                contentPadding = PaddingValues(vertical = 11.dp),
            ) {
                if (uiState.isAuthBusy) {
                    CircularProgressIndicator(
                        modifier = Modifier.size(16.dp),
                        strokeWidth = 2.dp,
                        color = Color.White,
                    )
                    Spacer(Modifier.width(6.dp))
                }
                Text(
                    text = if (uiState.isRegisterMode) "注册并自动组网" else "登录并自动组网",
                    fontWeight = FontWeight.SemiBold,
                )
            }

            if (uiState.showResetTlsTrustButton) {
                RDQuietButton(
                    onClick = { viewModel.resetTlsTrust() },
                    contentPadding = PaddingValues(horizontal = 12.dp, vertical = 11.dp),
                ) {
                    Text("重置 TLS 指纹", fontSize = 13.sp)
                }
            }
        }

        val fb = uiState.syncAccountFeedback
        if (!fb.isNullOrEmpty()) {
            Text(
                text = fb,
                fontSize = 12.5.sp,
                color = if (uiState.syncAccountFeedbackIsError) palette.danger else palette.ready,
            )
        }
    }
}

@Composable
private fun LoggedInAccountPanel(
    acct: AccountSettings,
    uiState: MobileAppUiState,
    viewModel: MobileAppViewModel,
    isTablet: Boolean,
) {
    val palette = LocalMobilePalette.current
    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            InfoTile("当前账号", acct.username, accent = false, modifier = Modifier.weight(1f))
            InfoTile(
                "分配虚拟 IP",
                acct.assignedVirtualIpv4 ?: uiState.effectiveLocalVirtualIpv4 ?: "--",
                accent = true,
                modifier = Modifier.weight(1f),
            )
            if (isTablet) {
                InfoTile(
                    "虚拟网络",
                    acct.meshConfig?.networkName ?: "--",
                    accent = false,
                    modifier = Modifier.weight(1f),
                )
            }
        }
        if (!isTablet) {
            InfoTile(
                "虚拟网络",
                acct.meshConfig?.networkName ?: "--",
                accent = false,
                modifier = Modifier.fillMaxWidth(),
            )
        }

        Text(
            text = "服务器：${acct.serverUrl}",
            fontSize = 11.5.sp,
            fontFamily = FontFamily.Monospace,
            color = palette.muted,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
        )

        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            RDPrimaryButton(
                onClick = { viewModel.syncNow() },
                enabled = !uiState.isSyncingDevices,
                contentPadding = PaddingValues(horizontal = 14.dp, vertical = 9.dp),
            ) {
                Icon(Icons.Rounded.Sync, contentDescription = null, modifier = Modifier.size(16.dp))
                Spacer(Modifier.width(5.dp))
                Text("立即同步", fontSize = 13.5.sp, fontWeight = FontWeight.SemiBold)
            }

            if (acct.serverCertThumbprint != null) {
                RDQuietButton(
                    onClick = { viewModel.resetTlsTrust() },
                    contentPadding = PaddingValues(horizontal = 12.dp, vertical = 9.dp),
                ) {
                    Text("重置 TLS", fontSize = 13.sp)
                }
            }

            Spacer(Modifier.weight(1f))

            RDDangerButton(
                onClick = { viewModel.logoutAccount() },
                contentPadding = PaddingValues(horizontal = 12.dp, vertical = 9.dp),
            ) {
                Text("退出登录", fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
            }
        }

        val fb = uiState.syncAccountFeedback
        if (!fb.isNullOrEmpty()) {
            Text(
                text = fb,
                fontSize = 12.5.sp,
                color = if (uiState.syncAccountFeedbackIsError) palette.danger else palette.ready,
            )
        }
    }
}

@Composable
private fun EasyTierNoTunCard(
    uiState: MobileAppUiState,
    viewModel: MobileAppViewModel,
    isTablet: Boolean,
) {
    val palette = LocalMobilePalette.current
    val sectionSize = if (isTablet) 16.5.sp else 15.5.sp
    var expanded by remember { mutableStateOf(false) }

    RDCard(padding = if (isTablet) 18.dp else 14.dp) {
        Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.Top,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Column(
                    modifier = Modifier.weight(1f),
                    verticalArrangement = Arrangement.spacedBy(4.dp),
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        Text(
                            text = "EasyTier 虚拟内网 (no-tun)",
                            fontSize = sectionSize,
                            fontWeight = FontWeight.Bold,
                            color = palette.ink,
                        )
                        RDStatusBadge("免 VPN 权限", tone = RDBadgeTone.PURPLE)
                    }
                    Text(
                        text = uiState.easyTierDetailMessage,
                        fontSize = 12.sp,
                        color = palette.muted,
                    )
                }
                Spacer(Modifier.width(8.dp))
                RDStatusBadge(
                    text = if (uiState.easyTierRunning) "运行中" else "未启动",
                    tone = if (uiState.easyTierRunning) RDBadgeTone.READY else RDBadgeTone.NEUTRAL,
                )
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text("本机虚拟 IPv4：", fontSize = 13.sp, color = palette.muted)
                Text(
                    text = uiState.effectiveLocalVirtualIpv4 ?: "未分配",
                    fontSize = 14.sp,
                    fontWeight = FontWeight.Bold,
                    fontFamily = FontFamily.Monospace,
                    color = palette.accent,
                )
                Spacer(Modifier.weight(1f))
                val vip = uiState.effectiveLocalVirtualIpv4
                if (vip != null) {
                    RDQuietButton(
                        onClick = {
                            viewModel.copyToClipboard(vip)
                            viewModel.showBanner("已复制虚拟 IP：$vip", RDBadgeTone.READY)
                        },
                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 6.dp),
                    ) {
                        Text("复制", fontSize = 12.5.sp)
                    }
                }
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                RDPrimaryButton(
                    onClick = { viewModel.startEasyTier() },
                    enabled = uiState.easyTierAvailable,
                    contentPadding = PaddingValues(horizontal = 14.dp, vertical = 9.dp),
                ) {
                    Text("启动隧道", fontSize = 13.5.sp, fontWeight = FontWeight.SemiBold)
                }
                RDQuietButton(
                    onClick = { viewModel.stopEasyTier() },
                    enabled = uiState.easyTierRunning,
                    contentPadding = PaddingValues(horizontal = 12.dp, vertical = 9.dp),
                ) {
                    Text("停止", fontSize = 13.5.sp)
                }
                RDQuietButton(
                    onClick = { viewModel.refreshEasyTierStatus() },
                    contentPadding = PaddingValues(horizontal = 12.dp, vertical = 9.dp),
                ) {
                    Icon(Icons.Rounded.Refresh, contentDescription = null, modifier = Modifier.size(15.dp))
                    Spacer(Modifier.width(4.dp))
                    Text("刷新节点", fontSize = 13.5.sp)
                }
            }

            Column(
                modifier = Modifier.fillMaxWidth(),
                verticalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                Text(
                    text = "选路策略：${uiState.easyTierRouteMode.displayName}",
                    fontSize = 12.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = palette.ink,
                )
                val routeOptions = listOf(
                    EasyTierRouteMode.AUTO_DIRECT to "自动直连",
                    EasyTierRouteMode.LATENCY_FIRST to "低延迟优先",
                    EasyTierRouteMode.FORCE_RELAY to "强制中转",
                )
                SingleChoiceSegmentedButtonRow(modifier = Modifier.fillMaxWidth()) {
                    routeOptions.forEachIndexed { idx, (mode, label) ->
                        SegmentedButton(
                            selected = uiState.easyTierRouteMode == mode,
                            onClick = { viewModel.setEasyTierRouteMode(mode) },
                            shape = SegmentedButtonDefaults.itemShape(index = idx, count = routeOptions.size),
                            colors = SegmentedButtonDefaults.colors(
                                activeContainerColor = palette.accentSoft,
                                activeContentColor = palette.accent,
                                inactiveContainerColor = palette.quiet,
                                inactiveContentColor = palette.muted,
                            ),
                        ) {
                            Text(
                                text = label,
                                fontSize = 12.sp,
                                fontWeight = FontWeight.SemiBold,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                            )
                        }
                    }
                }
                Text(
                    text = uiState.easyTierRouteMode.shortDescription,
                    fontSize = 11.5.sp,
                    color = palette.muted,
                    lineHeight = 16.sp,
                )
            }

            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(10.dp))
                    .clickable { expanded = !expanded }
                    .padding(vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Text(
                    text = "手动 no-tun 组网参数配置",
                    fontSize = 13.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = palette.ink,
                )
                Icon(
                    imageVector = if (expanded) Icons.Rounded.ExpandLess else Icons.Rounded.ExpandMore,
                    contentDescription = null,
                    tint = palette.muted,
                )
            }

            AnimatedVisibility(visible = expanded) {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    LabeledInput("中继 / Peer URL") {
                        RDTextField(
                            value = uiState.manualEasyTierPeerUrl,
                            onValueChange = { viewModel.setManualEasyTierPeerUrl(it) },
                            placeholder = "tcp://your-server:11010",
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
                        )
                    }
                    LabeledInput("网络名称") {
                        RDTextField(
                            value = uiState.manualEasyTierNetworkName,
                            onValueChange = { viewModel.setManualEasyTierNetworkName(it) },
                            placeholder = "remotedesk-mesh",
                        )
                    }
                    LabeledInput("网络密钥") {
                        RDTextField(
                            value = uiState.manualEasyTierSecret,
                            onValueChange = { viewModel.setManualEasyTierSecret(it) },
                            placeholder = "输入组网密钥",
                            visualTransformation = PasswordVisualTransformation(),
                        )
                    }
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween,
                    ) {
                        Text("自动分配虚拟 IP (DHCP)", fontSize = 13.sp, color = palette.ink)
                        Switch(
                            checked = uiState.manualEasyTierAutoAssign,
                            onCheckedChange = { viewModel.setManualEasyTierAutoAssign(it) },
                            colors = SwitchDefaults.colors(checkedTrackColor = palette.accent),
                        )
                    }
                    if (!uiState.manualEasyTierAutoAssign) {
                        LabeledInput("静态虚拟 IPv4") {
                            RDTextField(
                                value = uiState.manualEasyTierVirtualIpv4,
                                onValueChange = { viewModel.setManualEasyTierVirtualIpv4(it) },
                                placeholder = "10.126.126.2/24",
                            )
                        }
                    }
                    RDQuietButton(onClick = { viewModel.saveManualEasyTierConfig() }) {
                        Text("保存组网配置", fontSize = 13.5.sp)
                    }
                    val fb = uiState.easyTierFeedback
                    if (!fb.isNullOrEmpty()) {
                        Text(text = fb, fontSize = 12.sp, color = palette.muted)
                    }
                }
            }
        }
    }
}

@Composable
private fun PeerTopologyCard(
    uiState: MobileAppUiState,
    viewModel: MobileAppViewModel,
    isTablet: Boolean,
    onSwitchToDevicesTab: () -> Unit,
) {
    val palette = LocalMobilePalette.current
    val sectionSize = if (isTablet) 16.5.sp else 15.5.sp

    RDCard(padding = if (isTablet) 18.dp else 14.dp) {
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Text(
                    text = "虚拟内网在线节点",
                    fontSize = sectionSize,
                    fontWeight = FontWeight.Bold,
                    color = palette.ink,
                )
                Text(
                    text = "${uiState.easyTierPeerRows.size} 个节点",
                    fontSize = 12.sp,
                    color = palette.muted,
                )
            }

            if (uiState.easyTierPeerRows.isEmpty()) {
                Text(
                    text = "尚未检测到 EasyTier 在线节点，请先登录同步或启动虚拟内网隧道。",
                    fontSize = 13.sp,
                    color = palette.muted,
                    modifier = Modifier.padding(vertical = 4.dp),
                )
            } else {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    for (row in uiState.easyTierPeerRows) {
                        RDSubtleCard(padding = 10.dp) {
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(10.dp),
                            ) {
                                Column(
                                    modifier = Modifier.weight(1f),
                                    verticalArrangement = Arrangement.spacedBy(2.dp),
                                ) {
                                    Text(
                                        text = row.displayHostname,
                                        fontSize = 14.sp,
                                        fontWeight = FontWeight.SemiBold,
                                        color = palette.ink,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis,
                                    )
                                    Text(
                                        text = row.displayVirtualIpv4,
                                        fontSize = 12.sp,
                                        fontFamily = FontFamily.Monospace,
                                        color = palette.muted,
                                    )
                                }

                                RDStatusBadge(row.connectionBadgeText, tone = row.connectionBadgeTone)

                                Column(horizontalAlignment = Alignment.End) {
                                    Text(
                                        text = row.latencyText,
                                        fontSize = 12.sp,
                                        fontWeight = FontWeight.SemiBold,
                                        fontFamily = FontFamily.Monospace,
                                        color = palette.ink,
                                    )
                                    Text(
                                        text = row.protocolText,
                                        fontSize = 11.sp,
                                        color = palette.muted,
                                    )
                                }

                                if (row.canAddAsDevice) {
                                    RDQuietButton(
                                        onClick = {
                                            viewModel.addPeerAsDevice(row)
                                            onSwitchToDevicesTab()
                                        },
                                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 6.dp),
                                    ) {
                                        Text("+ 添加", fontSize = 12.5.sp)
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun NetworkHelpDialog(
    isTablet: Boolean,
    onDismiss: () -> Unit,
    onShowBanner: (String, RDBadgeTone) -> Unit,
) {
    val palette = LocalMobilePalette.current
    val context = LocalContext.current
    val clipboardManager = LocalClipboardManager.current
    val scenarios = NetworkHelpContent.promptScenarios

    var selectedScenarioIdx by remember { mutableIntStateOf(0) }
    var promptCopiedToken by remember { mutableIntStateOf(0) }
    var commandCopiedToken by remember { mutableIntStateOf(0) }
    var feedbackMessage by remember { mutableStateOf<String?>(null) }
    var feedbackIsError by remember { mutableStateOf(false) }

    val selectedScenario = scenarios[selectedScenarioIdx.coerceIn(scenarios.indices)]
    val promptScrollState = rememberScrollState()

    LaunchedEffect(selectedScenarioIdx) {
        promptScrollState.scrollTo(0)
    }

    LaunchedEffect(promptCopiedToken) {
        if (promptCopiedToken > 0) {
            delay(2600)
            promptCopiedToken = 0
        }
    }

    LaunchedEffect(commandCopiedToken) {
        if (commandCopiedToken > 0) {
            delay(2200)
            commandCopiedToken = 0
        }
    }

    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false),
    ) {
        Surface(
            modifier = Modifier
                .fillMaxWidth(if (isTablet) 0.84f else 0.94f)
                .widthIn(max = 680.dp)
                .fillMaxHeight(if (isTablet) 0.88f else 0.90f),
            shape = RoundedCornerShape(20.dp),
            color = palette.card,
            border = BorderStroke(1.dp, palette.cardBorder),
            tonalElevation = 6.dp,
            shadowElevation = 12.dp,
        ) {
            Column(modifier = Modifier.fillMaxSize()) {
                // Dialog header
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(start = 18.dp, end = 8.dp, top = 14.dp, bottom = 12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween,
                ) {
                    Column(
                        modifier = Modifier.weight(1f),
                        verticalArrangement = Arrangement.spacedBy(2.dp),
                    ) {
                        Text(
                            text = "自建组网帮助",
                            fontSize = if (isTablet) 18.sp else 17.sp,
                            fontWeight = FontWeight.Bold,
                            color = palette.ink,
                        )
                        Text(
                            text = "4 步完成自建节点，或一键复制提示词让 AI Agent 协助部署",
                            fontSize = 12.sp,
                            color = palette.muted,
                        )
                    }
                    IconButton(onClick = onDismiss) {
                        Icon(
                            imageVector = Icons.Rounded.Close,
                            contentDescription = "关闭",
                            tint = palette.muted,
                        )
                    }
                }

                HorizontalDivider(color = palette.line)

                // Scrollable body
                Column(
                    modifier = Modifier
                        .weight(1f)
                        .verticalScroll(rememberScrollState())
                        .padding(horizontal = if (isTablet) 20.dp else 16.dp, vertical = 14.dp),
                    verticalArrangement = Arrangement.spacedBy(14.dp),
                ) {
                    // Section 1: Self-hosted tutorial
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.SpaceBetween,
                        ) {
                            Text(
                                text = "四步自建组网流程",
                                fontSize = 15.sp,
                                fontWeight = FontWeight.Bold,
                                color = palette.ink,
                            )
                            RDStatusBadge(text = "P2P 优先 · 私有中继", tone = RDBadgeTone.ACCENT)
                        }
                        Text(
                            text = NetworkHelpContent.TUTORIAL_INTRO,
                            fontSize = 12.5.sp,
                            lineHeight = 18.sp,
                            color = palette.muted,
                        )
                    }

                    // Required ports quick strip
                    RDSubtleCard(padding = 10.dp) {
                        Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                            Text(
                                text = "安全组 / 防火墙必需放行端口（入方向）",
                                fontSize = 12.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = palette.ink,
                            )
                            for (rule in NetworkHelpContent.requiredPorts) {
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                                ) {
                                    Text(
                                        text = "${rule.port}/${rule.protocol}",
                                        fontSize = 11.5.sp,
                                        fontWeight = FontWeight.Bold,
                                        fontFamily = FontFamily.Monospace,
                                        color = palette.accent,
                                        modifier = Modifier
                                            .clip(RoundedCornerShape(6.dp))
                                            .background(palette.accentSoft)
                                            .padding(horizontal = 7.dp, vertical = 2.dp),
                                    )
                                    Text(
                                        text = rule.purpose,
                                        fontSize = 11.5.sp,
                                        lineHeight = 16.sp,
                                        color = palette.muted,
                                        modifier = Modifier.weight(1f),
                                    )
                                }
                            }
                        }
                    }

                    // 4 tutorial steps
                    for (step in NetworkHelpContent.tutorialSteps) {
                        NetworkHelpStepCard(
                            step = step,
                            commandCopied = commandCopiedToken > 0,
                            onCopyCommand = { cmd ->
                                clipboardManager.setText(AnnotatedString(cmd))
                                commandCopiedToken += 1
                                feedbackIsError = false
                                feedbackMessage = "已复制一键部署命令"
                                onShowBanner("已复制一键部署命令。", RDBadgeTone.READY)
                            },
                        )
                    }

                    // Open full Aliyun guide button
                    RDQuietButton(
                        onClick = {
                            try {
                                val intent = Intent(
                                    Intent.ACTION_VIEW,
                                    Uri.parse(NetworkHelpContent.FULL_ALIYUN_GUIDE_URL),
                                ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                                context.startActivity(intent)
                                feedbackIsError = false
                                feedbackMessage = "已在浏览器中打开完整阿里云保姆级教程"
                            } catch (_: Exception) {
                                feedbackIsError = true
                                feedbackMessage = "未找到可用的浏览器，请手动访问 GitHub 文档。"
                            }
                        },
                        modifier = Modifier.fillMaxWidth(),
                        contentPadding = PaddingValues(horizontal = 14.dp, vertical = 10.dp),
                    ) {
                        Icon(
                            imageVector = Icons.AutoMirrored.Rounded.OpenInNew,
                            contentDescription = null,
                            modifier = Modifier.size(16.dp),
                        )
                        Spacer(Modifier.width(6.dp))
                        Text(
                            text = "打开完整阿里云保姆级教程",
                            fontSize = 13.5.sp,
                            fontWeight = FontWeight.SemiBold,
                        )
                    }

                    HorizontalDivider(color = palette.line)

                    // Section 2: Dual-scenario AI Agent Prompts
                    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.AutoAwesome,
                                contentDescription = null,
                                tint = palette.purple,
                                modifier = Modifier.size(18.dp),
                            )
                            Text(
                                text = "AI Agent 专属部署提示词",
                                fontSize = 15.sp,
                                fontWeight = FontWeight.Bold,
                                color = palette.ink,
                            )
                        }

                        SingleChoiceSegmentedButtonRow(modifier = Modifier.fillMaxWidth()) {
                            scenarios.forEachIndexed { idx, scenario ->
                                SegmentedButton(
                                    selected = selectedScenarioIdx == idx,
                                    onClick = {
                                        selectedScenarioIdx = idx
                                        promptCopiedToken = 0
                                    },
                                    shape = SegmentedButtonDefaults.itemShape(
                                        index = idx,
                                        count = scenarios.size,
                                    ),
                                    colors = SegmentedButtonDefaults.colors(
                                        activeContainerColor = palette.accentSoft,
                                        activeContentColor = palette.accent,
                                        inactiveContainerColor = palette.quiet,
                                        inactiveContentColor = palette.muted,
                                    ),
                                ) {
                                    Text(
                                        text = if (isTablet) scenario.title else scenario.compactLabel,
                                        fontSize = if (isTablet) 12.5.sp else 11.5.sp,
                                        lineHeight = 15.sp,
                                        fontWeight = FontWeight.SemiBold,
                                        textAlign = TextAlign.Center,
                                        maxLines = 2,
                                        overflow = TextOverflow.Ellipsis,
                                    )
                                }
                            }
                        }

                        Column(verticalArrangement = Arrangement.spacedBy(3.dp)) {
                            Text(
                                text = selectedScenario.title,
                                fontSize = 13.5.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = palette.ink,
                            )
                            Text(
                                text = selectedScenario.subtitle,
                                fontSize = 12.sp,
                                lineHeight = 17.sp,
                                color = palette.muted,
                            )
                        }

                        // Scrollable monospace prompt preview
                        Box(
                            modifier = Modifier
                                .fillMaxWidth()
                                .heightIn(min = 160.dp, max = if (isTablet) 280.dp else 230.dp)
                                .clip(RoundedCornerShape(12.dp))
                                .background(palette.inputBg)
                                .border(1.dp, palette.fieldBorder, RoundedCornerShape(12.dp))
                                .verticalScroll(promptScrollState)
                                .padding(12.dp),
                        ) {
                            SelectionContainer {
                                Text(
                                    text = selectedScenario.prompt,
                                    fontSize = 11.5.sp,
                                    lineHeight = 17.sp,
                                    fontFamily = FontFamily.Monospace,
                                    color = palette.ink,
                                )
                            }
                        }

                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(10.dp),
                        ) {
                            RDPrimaryButton(
                                onClick = {
                                    clipboardManager.setText(AnnotatedString(selectedScenario.prompt))
                                    promptCopiedToken += 1
                                    feedbackIsError = false
                                    feedbackMessage = "已复制「${selectedScenario.title}」提示词"
                                    onShowBanner(
                                        "已复制「${selectedScenario.title}」提示词，可直接粘贴给 AI Agent。",
                                        RDBadgeTone.READY,
                                    )
                                },
                                modifier = Modifier.weight(1f),
                                contentPadding = PaddingValues(horizontal = 14.dp, vertical = 10.dp),
                            ) {
                                Icon(
                                    imageVector = if (promptCopiedToken > 0) {
                                        Icons.Rounded.Check
                                    } else {
                                        Icons.Rounded.ContentCopy
                                    },
                                    contentDescription = null,
                                    modifier = Modifier.size(16.dp),
                                )
                                Spacer(Modifier.width(6.dp))
                                Text(
                                    text = if (promptCopiedToken > 0) "已复制到剪贴板" else "一键复制提示词",
                                    fontSize = 13.5.sp,
                                    fontWeight = FontWeight.SemiBold,
                                )
                            }
                        }
                    }
                }

                HorizontalDivider(color = palette.line)

                // Footer
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 16.dp, vertical = 10.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween,
                ) {
                    Text(
                        text = feedbackMessage ?: "提示词支持直接粘贴给 Claude Code / Codex / Cursor 等 AI 助手",
                        fontSize = 11.5.sp,
                        color = when {
                            feedbackMessage == null -> palette.muted
                            feedbackIsError -> palette.danger
                            else -> palette.ready
                        },
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f),
                    )
                    Spacer(Modifier.width(10.dp))
                    TextButton(onClick = onDismiss) {
                        Text("关闭", color = palette.accent, fontWeight = FontWeight.SemiBold)
                    }
                }
            }
        }
    }
}

@Composable
private fun NetworkHelpStepCard(
    step: NetworkHelpStep,
    commandCopied: Boolean,
    onCopyCommand: (String) -> Unit,
) {
    val palette = LocalMobilePalette.current
    RDSubtleCard(padding = 12.dp) {
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                Box(
                    modifier = Modifier
                        .size(22.dp)
                        .clip(CircleShape)
                        .background(palette.accentSoft),
                    contentAlignment = Alignment.Center,
                ) {
                    Text(
                        text = step.number.toString(),
                        fontSize = 12.sp,
                        fontWeight = FontWeight.Bold,
                        color = palette.accent,
                    )
                }
                Text(
                    text = step.title,
                    fontSize = 13.5.sp,
                    fontWeight = FontWeight.Bold,
                    color = palette.ink,
                )
            }

            Text(
                text = step.summary,
                fontSize = 12.sp,
                lineHeight = 17.5.sp,
                color = palette.ink,
            )

            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                for (highlight in step.highlights) {
                    Text(
                        text = "• $highlight",
                        fontSize = 11.5.sp,
                        lineHeight = 16.5.sp,
                        color = palette.muted,
                    )
                }
            }

            if (!step.command.isNullOrBlank()) {
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(9.dp))
                        .background(palette.inputBg)
                        .border(1.dp, palette.fieldBorder, RoundedCornerShape(9.dp))
                        .padding(horizontal = 10.dp, vertical = 8.dp),
                    verticalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    SelectionContainer {
                        Text(
                            text = step.command,
                            fontSize = 11.sp,
                            lineHeight = 16.sp,
                            fontFamily = FontFamily.Monospace,
                            color = palette.ink,
                        )
                    }
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.End,
                    ) {
                        RDQuietButton(
                            onClick = { onCopyCommand(step.command) },
                            contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp),
                        ) {
                            Icon(
                                imageVector = if (commandCopied) {
                                    Icons.Rounded.Check
                                } else {
                                    Icons.Rounded.ContentCopy
                                },
                                contentDescription = null,
                                modifier = Modifier.size(13.dp),
                            )
                            Spacer(Modifier.width(4.dp))
                            Text(
                                text = if (commandCopied) "已复制命令" else "复制命令",
                                fontSize = 11.5.sp,
                                fontWeight = FontWeight.SemiBold,
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun TofuTlsMismatchDialog(
    prompt: TlsFingerprintMismatchPrompt,
    onDismiss: () -> Unit,
    onTrustAndRetry: () -> Unit,
) {
    val palette = LocalMobilePalette.current
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = palette.card,
        titleContentColor = palette.ink,
        title = {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                Icon(
                    imageVector = Icons.Rounded.Warning,
                    contentDescription = null,
                    tint = palette.warning,
                )
                Text("TOFU 安全校验", fontWeight = FontWeight.Bold)
            }
        },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text(
                    text = "同步服务器 TLS 证书指纹发生变化。这可能是因为服务器更换了自签名证书，也可能是中间人劫持。请核对以下 SHA-256 指纹：",
                    fontSize = 13.sp,
                    color = palette.muted,
                )
                RDSubtleCard(padding = 10.dp) {
                    Text("本地已信任指纹", fontSize = 11.5.sp, color = palette.muted)
                    Text(
                        text = prompt.expectedThumbprint,
                        fontSize = 11.sp,
                        fontFamily = FontFamily.Monospace,
                        color = palette.ink,
                    )
                }
                RDSubtleCard(padding = 10.dp) {
                    Text("服务器当前指纹", fontSize = 11.5.sp, color = palette.muted)
                    Text(
                        text = prompt.actualThumbprint,
                        fontSize = 11.sp,
                        fontFamily = FontFamily.Monospace,
                        color = palette.warning,
                    )
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onTrustAndRetry) {
                Text("信任新指纹并重试", color = palette.accent, fontWeight = FontWeight.SemiBold)
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) {
                Text("取消", color = palette.muted)
            }
        },
    )
}

@Composable
private fun LabeledInput(
    label: String,
    content: @Composable () -> Unit,
) {
    val palette = LocalMobilePalette.current
    Column(verticalArrangement = Arrangement.spacedBy(5.dp)) {
        Text(
            text = label,
            fontSize = 12.sp,
            fontWeight = FontWeight.Medium,
            color = palette.muted,
        )
        content()
    }
}

@Composable
private fun InfoTile(
    title: String,
    value: String,
    accent: Boolean,
    modifier: Modifier = Modifier,
) {
    val palette = LocalMobilePalette.current
    RDSubtleCard(modifier = modifier, padding = 10.dp) {
        Text(text = title, fontSize = 11.sp, color = palette.muted)
        Text(
            text = value,
            fontSize = 13.5.sp,
            fontWeight = FontWeight.Bold,
            fontFamily = if (accent) FontFamily.Monospace else FontFamily.Default,
            color = if (accent) palette.accent else palette.ink,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
        )
    }
}
