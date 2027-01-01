package com.remotedesk.android.ui.screens

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.Send
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.ContentPaste
import androidx.compose.material.icons.rounded.DesktopWindows
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.UploadFile
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.remotedesk.android.policies.LiteConsolePolicy
import com.remotedesk.android.ui.theme.LocalMobilePalette
import com.remotedesk.android.ui.theme.RDBadgeTone
import com.remotedesk.android.ui.theme.RDPrimaryButton
import com.remotedesk.android.ui.theme.RDQuietButton
import com.remotedesk.android.ui.theme.RDStatusBadge
import com.remotedesk.android.ui.theme.RDSubtleCard
import com.remotedesk.android.ui.theme.RDTextField
import com.remotedesk.android.ui.viewmodel.MobileAppUiState
import com.remotedesk.android.ui.viewmodel.MobileAppViewModel
import com.remotedesk.android.ui.viewmodel.UnifiedDeviceItem

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun QuickSendSheet(
    uiState: MobileAppUiState,
    viewModel: MobileAppViewModel,
) {
    val quickSend = uiState.quickSend
    val payload = quickSend.payload ?: return
    val palette = LocalMobilePalette.current
    val sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)
    var pinInput by remember(quickSend.requiresPinForDevice?.uniqueKey) { mutableStateOf("") }

    val onlineTargets = remember(uiState.unifiedDevices) {
        uiState.unifiedDevices.filter { it.supportsAgentFeatures && it.isOnline }
    }

    ModalBottomSheet(
        onDismissRequest = { viewModel.dismissQuickSend() },
        sheetState = sheetState,
        containerColor = palette.card,
        contentColor = palette.ink,
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .navigationBarsPadding()
                .padding(horizontal = 18.dp)
                .padding(bottom = 20.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    Icon(
                        imageVector = if (payload.hasTextOnly) Icons.Rounded.ContentPaste else Icons.Rounded.UploadFile,
                        contentDescription = null,
                        tint = palette.accent,
                        modifier = Modifier.size(22.dp),
                    )
                    Text(
                        text = "快传到在线电脑",
                        fontSize = 17.sp,
                        fontWeight = FontWeight.Bold,
                        color = palette.ink,
                    )
                }
                IconButton(onClick = { viewModel.dismissQuickSend() }) {
                    Icon(Icons.Rounded.Close, contentDescription = "关闭", tint = palette.muted)
                }
            }

            // Shared content summary card
            RDSubtleCard(modifier = Modifier.fillMaxWidth()) {
                if (payload.hasFiles) {
                    val totalSize = payload.files.mapNotNull { it.sizeBytes }.sum()
                    val sizeSummary = if (totalSize > 0L) " · 共 ${LiteConsolePolicy.formatByteSize(totalSize)}" else ""
                    Text(
                        text = "待发送 ${payload.files.size} 个文件$sizeSummary",
                        fontSize = 13.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = palette.ink,
                    )
                    Spacer(Modifier.height(4.dp))
                    val previewList = payload.files.take(3)
                    previewList.forEach { file ->
                        val sizePart = file.sizeBytes?.let { " (${LiteConsolePolicy.formatByteSize(it)})" }.orEmpty()
                        Text(
                            text = "• ${file.displayName}$sizePart",
                            fontSize = 12.sp,
                            color = palette.muted,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                    if (payload.files.size > 3) {
                        Text(
                            text = "…以及其余 ${payload.files.size - 3} 个文件",
                            fontSize = 11.5.sp,
                            color = palette.muted,
                        )
                    }
                } else {
                    Text(
                        text = "待同步剪贴板文本",
                        fontSize = 13.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = palette.ink,
                    )
                    Spacer(Modifier.height(4.dp))
                    Text(
                        text = payload.sharedText.orEmpty(),
                        fontSize = 12.sp,
                        color = palette.muted,
                        maxLines = 3,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }

            // Security PIN inline prompt if needed
            quickSend.requiresPinForDevice?.let { pinDevice ->
                RDSubtleCard(modifier = Modifier.fillMaxWidth()) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                    ) {
                        Icon(Icons.Rounded.Lock, contentDescription = null, tint = palette.warning, modifier = Modifier.size(16.dp))
                        Text(
                            text = quickSend.pinPromptHint ?: "请输入「${pinDevice.displayName}」的安全密码：",
                            fontSize = 12.5.sp,
                            color = palette.ink,
                        )
                    }
                    Spacer(Modifier.height(8.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        RDTextField(
                            value = pinInput,
                            onValueChange = { pinInput = it },
                            placeholder = "输入安全密码",
                            modifier = Modifier.weight(1f),
                            visualTransformation = PasswordVisualTransformation(),
                            keyboardOptions = KeyboardOptions(
                                keyboardType = KeyboardType.Password,
                                imeAction = ImeAction.Send,
                            ),
                            keyboardActions = KeyboardActions(
                                onSend = {
                                    if (pinInput.isNotBlank()) {
                                        viewModel.sendSharedPayloadToDevice(pinDevice, securityPin = pinInput)
                                    }
                                },
                            ),
                        )
                        RDPrimaryButton(
                            onClick = { viewModel.sendSharedPayloadToDevice(pinDevice, securityPin = pinInput) },
                            enabled = pinInput.isNotBlank(),
                        ) {
                            Text("发送")
                        }
                    }
                }
            }

            // Progress or completion banner
            if (quickSend.isSending || quickSend.completed || quickSend.errorMessage != null) {
                RDSubtleCard(modifier = Modifier.fillMaxWidth()) {
                    if (quickSend.completed) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            Icon(Icons.Rounded.CheckCircle, contentDescription = null, tint = palette.ready, modifier = Modifier.size(20.dp))
                            Text(
                                text = quickSend.statusMessage ?: "发送完成！",
                                fontSize = 13.5.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = palette.ready,
                            )
                        }
                        Spacer(Modifier.height(10.dp))
                        RDPrimaryButton(
                            onClick = { viewModel.dismissQuickSend() },
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text("完成")
                        }
                    } else if (quickSend.isSending) {
                        Text(
                            text = quickSend.statusMessage ?: "正在发送…",
                            fontSize = 13.sp,
                            fontWeight = FontWeight.Medium,
                            color = palette.ink,
                        )
                        Spacer(Modifier.height(8.dp))
                        LinearProgressIndicator(
                            progress = { quickSend.progressFraction },
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(6.dp)
                                .clip(CircleShape),
                            color = palette.accent,
                            trackColor = palette.line,
                        )
                        Spacer(Modifier.height(8.dp))
                        RDQuietButton(
                            onClick = { viewModel.cancelQuickSend() },
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text("取消发送", color = palette.danger)
                        }
                    } else if (quickSend.errorMessage != null) {
                        Text(
                            text = quickSend.errorMessage,
                            fontSize = 13.sp,
                            color = palette.danger,
                        )
                    }
                }
            }

            // Online devices picker
            if (!quickSend.isSending && !quickSend.completed) {
                HorizontalDivider(color = palette.line)
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween,
                ) {
                    Text(
                        text = "选择在线目标电脑 (${onlineTargets.size})",
                        fontSize = 13.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = palette.muted,
                    )
                    if (uiState.isLoggedIn) {
                        RDQuietButton(
                            onClick = { viewModel.syncNow() },
                            enabled = !uiState.isSyncingDevices,
                            contentPadding = PaddingValues(horizontal = 10.dp, vertical = 5.dp),
                        ) {
                            Icon(Icons.Rounded.Refresh, contentDescription = null, modifier = Modifier.size(14.dp))
                            Spacer(Modifier.width(4.dp))
                            Text("刷新", fontSize = 12.sp)
                        }
                    }
                }

                if (onlineTargets.isEmpty()) {
                    Text(
                        text = if (uiState.isLoggedIn) {
                            "当前暂无在线的云同步电脑，请确认目标电脑已在线后点击刷新。"
                        } else {
                            "请先在「网络与账号」页登录同步账号，即可跨网快传文件到电脑。"
                        },
                        fontSize = 13.sp,
                        color = palette.muted,
                        modifier = Modifier.padding(vertical = 12.dp),
                    )
                } else {
                    LazyColumn(
                        modifier = Modifier
                            .fillMaxWidth()
                            .heightIn(max = 260.dp),
                        verticalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        items(onlineTargets, key = { it.uniqueKey }) { dev ->
                            QuickSendTargetRow(
                                item = dev,
                                onClick = { viewModel.sendSharedPayloadToDevice(dev) },
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun QuickSendTargetRow(
    item: UnifiedDeviceItem,
    onClick: () -> Unit,
) {
    val palette = LocalMobilePalette.current
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .background(palette.surfaceElevated)
            .border(1.dp, palette.line, RoundedCornerShape(12.dp))
            .clickable(onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 11.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        Box(
            modifier = Modifier
                .size(34.dp)
                .clip(CircleShape)
                .background(palette.accentSoft),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                imageVector = Icons.Rounded.DesktopWindows,
                contentDescription = null,
                tint = palette.accent,
                modifier = Modifier.size(18.dp),
            )
        }
        Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                Text(
                    text = item.displayName,
                    fontSize = 14.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = palette.ink,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                item.osBadge?.let { RDStatusBadge(it, tone = RDBadgeTone.NEUTRAL) }
            }
            Text(
                text = item.targetSubtitle,
                fontSize = 11.5.sp,
                color = palette.muted,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        Icon(
            imageVector = Icons.AutoMirrored.Rounded.Send,
            contentDescription = "发送至此设备",
            tint = palette.accent,
            modifier = Modifier.size(18.dp),
        )
    }
}
