package com.remotedesk.android.ui.screens

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.Settings
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.IntrinsicSize
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowForward
import androidx.compose.material.icons.automirrored.rounded.OpenInNew
import androidx.compose.material.icons.rounded.Info
import androidx.compose.material.icons.rounded.SystemUpdate
import androidx.compose.material.icons.rounded.WarningAmber
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.LinkAnnotation
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextLinkStyles
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.withLink
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.lifecycle.compose.LifecycleResumeEffect
import com.remotedesk.android.BuildConfig
import com.remotedesk.android.ui.theme.LocalMobilePalette
import com.remotedesk.android.ui.theme.MobilePalette
import com.remotedesk.android.ui.theme.RDBadgeTone
import com.remotedesk.android.ui.theme.RDPrimaryButton
import com.remotedesk.android.ui.theme.RDQuietButton
import com.remotedesk.android.ui.theme.RDStatusBadge
import com.remotedesk.android.ui.theme.RDSubtleCard
import com.remotedesk.android.update.AndroidRelease
import com.remotedesk.android.update.AppUpdates
import com.remotedesk.android.update.ReleaseNoteBlock
import com.remotedesk.android.update.ReleaseNoteCalloutTone
import com.remotedesk.android.update.ReleaseNoteSpan
import com.remotedesk.android.update.ReleaseNotesFormatter
import com.remotedesk.android.update.UpdateState

@Composable
internal fun UpdateDialog(updates: AppUpdates) {
    val context = LocalContext.current
    var canRequestInstalls by remember {
        mutableStateOf(context.packageManager.canRequestPackageInstalls())
    }
    LifecycleResumeEffect(Unit) {
        canRequestInstalls = context.packageManager.canRequestPackageInstalls()
        onPauseOrDispose { }
    }
    val permissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.StartActivityForResult(),
    ) {
        canRequestInstalls = context.packageManager.canRequestPackageInstalls()
        updates.download()
    }

    fun launchInstallPermissionSettings(release: AndroidRelease) {
        try {
            permissionLauncher.launch(
                Intent(
                    Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                    Uri.parse("package:${context.packageName}"),
                ),
            )
        } catch (_: Exception) {
            updates.error(
                message = "无法打开系统授权页，请在系统设置中允许 RemoteDesk 安装应用。",
                retryRelease = release,
            )
        }
    }

    when (val state = updates.state) {
        UpdateState.Idle, UpdateState.Checking -> Unit

        is UpdateState.Available -> {
            val release = state.release
            val allowed = canRequestInstalls
            val parsedNotes = remember(release.version, release.notes) {
                ReleaseNotesFormatter.parse(release.notes)
            }
            UpdateModalShell(
                onDismissRequest = updates::deferForSession,
                dismissOnClickOutside = true,
            ) {
                ReleaseHeader(
                    title = "发现新版本",
                    release = release,
                )

                HorizontalDivider(color = LocalMobilePalette.current.line)

                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .heightIn(min = 96.dp, max = 340.dp)
                        .verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    if (parsedNotes.blocks.isEmpty()) {
                        Text(
                            text = "此版本未提供详细更新说明，可前往发布页查看完整变更记录。",
                            fontSize = 13.5.sp,
                            lineHeight = 20.sp,
                            color = LocalMobilePalette.current.muted,
                        )
                    } else {
                        ReleaseNotesBody(
                            blocks = parsedNotes.blocks,
                            onOpenUrl = { url -> openExternalUrl(context, url) },
                        )
                        if (parsedNotes.isTruncated) {
                            Text(
                                text = "更新说明较长，已展示主要内容。",
                                fontSize = 12.sp,
                                color = LocalMobilePalette.current.muted,
                            )
                        }
                    }

                    if (!allowed) {
                        InstallPermissionNotice()
                    }

                    ReleasePageLinkRow(
                        onClick = { openExternalUrl(context, release.htmlUrl) },
                    )
                }

                HorizontalDivider(color = LocalMobilePalette.current.line)

                Column(
                    modifier = Modifier.fillMaxWidth(),
                    verticalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    RDPrimaryButton(
                        onClick = {
                            if (allowed) {
                                updates.download(release)
                            } else {
                                launchInstallPermissionSettings(release)
                            }
                        },
                        modifier = Modifier.fillMaxWidth(),
                        contentPadding = PaddingValues(vertical = 12.dp),
                    ) {
                        Text(
                            text = if (allowed) "立即更新" else "授权并更新",
                            fontSize = 14.5.sp,
                            fontWeight = FontWeight.SemiBold,
                        )
                    }

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        RDQuietButton(
                            onClick = updates::deferForSession,
                            modifier = Modifier.weight(1f),
                            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 10.dp),
                        ) {
                            Text("暂不更新", fontSize = 13.5.sp, fontWeight = FontWeight.Medium)
                        }
                        TextButton(
                            onClick = updates::ignore,
                            modifier = Modifier.weight(1f),
                            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 10.dp),
                        ) {
                            Text(
                                text = "忽略此版本",
                                fontSize = 13.5.sp,
                                fontWeight = FontWeight.Medium,
                                color = LocalMobilePalette.current.muted,
                            )
                        }
                    }
                }
            }
        }

        is UpdateState.Downloading -> {
            val palette = LocalMobilePalette.current
            val release = state.release
            val verifying = state.progress >= 100
            UpdateModalShell(
                onDismissRequest = updates::cancelDownload,
                dismissOnClickOutside = false,
            ) {
                ReleaseHeader(
                    title = if (verifying) "正在验证安装包" else "正在下载更新",
                    release = release,
                )

                RDSubtleCard(
                    modifier = Modifier.fillMaxWidth(),
                    padding = 14.dp,
                ) {
                    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text(
                                text = if (verifying) "正在校验 SHA-256 与应用签名…" else "正在下载 APK 安装包",
                                fontSize = 13.5.sp,
                                fontWeight = FontWeight.Medium,
                                color = palette.ink,
                            )
                            Text(
                                text = "${state.progress}%",
                                fontSize = 13.5.sp,
                                fontWeight = FontWeight.Bold,
                                fontFamily = FontFamily.Monospace,
                                color = palette.accent,
                            )
                        }

                        if (verifying) {
                            LinearProgressIndicator(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .height(6.dp)
                                    .clip(RoundedCornerShape(3.dp)),
                                color = palette.accent,
                                trackColor = palette.accentSoft,
                            )
                        } else {
                            LinearProgressIndicator(
                                progress = { state.progress / 100f },
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .height(6.dp)
                                    .clip(RoundedCornerShape(3.dp)),
                                color = palette.accent,
                                trackColor = palette.accentSoft,
                            )
                        }

                        Text(
                            text = "下载完成后将自动核验 SHA-256 与发布签名，校验通过后由系统拉起安装确认。",
                            fontSize = 12.sp,
                            lineHeight = 17.sp,
                            color = palette.muted,
                        )
                    }
                }

                RDQuietButton(
                    onClick = updates::cancelDownload,
                    modifier = Modifier.fillMaxWidth(),
                    contentPadding = PaddingValues(vertical = 11.dp),
                ) {
                    Text("取消下载", fontSize = 14.sp, fontWeight = FontWeight.Medium)
                }
            }
        }

        is UpdateState.Installing -> {
            val palette = LocalMobilePalette.current
            val intent = state.confirmation
            if (intent != null) {
                LifecycleResumeEffect(intent) {
                    updates.confirmationStarted()
                    try {
                        context.startActivity(intent)
                    } catch (_: Exception) {
                        updates.error("无法启动系统安装程序。", retryRelease = state.release)
                    }
                    onPauseOrDispose { }
                }
            }
            UpdateModalShell(
                onDismissRequest = updates::cancelDownload,
                dismissOnClickOutside = false,
            ) {
                ReleaseHeader(
                    title = "等待系统安装",
                    release = state.release,
                )

                RDSubtleCard(
                    modifier = Modifier.fillMaxWidth(),
                    padding = 14.dp,
                ) {
                    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                        LinearProgressIndicator(
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(6.dp)
                                .clip(RoundedCornerShape(3.dp)),
                            color = palette.accent,
                            trackColor = palette.accentSoft,
                        )
                        Text(
                            text = "安装包已通过 SHA-256 与签名校验，请在系统提示中确认完成更新。",
                            fontSize = 13.5.sp,
                            lineHeight = 20.sp,
                            color = palette.ink,
                        )
                    }
                }

                RDQuietButton(
                    onClick = updates::cancelDownload,
                    modifier = Modifier.fillMaxWidth(),
                    contentPadding = PaddingValues(vertical = 11.dp),
                ) {
                    Text("取消", fontSize = 14.sp, fontWeight = FontWeight.Medium)
                }
            }
        }

        is UpdateState.Message -> {
            val palette = LocalMobilePalette.current
            UpdateModalShell(
                onDismissRequest = updates::dismiss,
                dismissOnClickOutside = true,
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    Box(
                        modifier = Modifier
                            .size(36.dp)
                            .clip(RoundedCornerShape(10.dp))
                            .background(palette.accentSoft),
                        contentAlignment = Alignment.Center,
                    ) {
                        Icon(
                            imageVector = Icons.Rounded.Info,
                            contentDescription = null,
                            tint = palette.accent,
                            modifier = Modifier.size(20.dp),
                        )
                    }
                    Text(
                        text = "应用更新",
                        fontSize = 17.sp,
                        fontWeight = FontWeight.Bold,
                        color = palette.ink,
                    )
                }

                Text(
                    text = state.text,
                    fontSize = 14.sp,
                    lineHeight = 21.sp,
                    color = palette.ink,
                )

                val retryRelease = state.retryRelease
                if (retryRelease != null) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        RDQuietButton(
                            onClick = updates::dismiss,
                            modifier = Modifier.weight(1f),
                        ) {
                            Text("知道了", fontSize = 13.5.sp)
                        }
                        RDPrimaryButton(
                            onClick = {
                                if (canRequestInstalls) {
                                    updates.download(retryRelease)
                                } else {
                                    launchInstallPermissionSettings(retryRelease)
                                }
                            },
                            modifier = Modifier.weight(1f),
                        ) {
                            Text(
                                text = if (canRequestInstalls) "重试更新" else "去授权",
                                fontSize = 13.5.sp,
                                fontWeight = FontWeight.SemiBold,
                            )
                        }
                    }
                } else {
                    RDPrimaryButton(
                        onClick = updates::dismiss,
                        modifier = Modifier.fillMaxWidth(),
                    ) {
                        Text("知道了", fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
                    }
                }
            }
        }
    }
}

@Composable
private fun UpdateModalShell(
    onDismissRequest: () -> Unit,
    dismissOnClickOutside: Boolean,
    content: @Composable () -> Unit,
) {
    val palette = LocalMobilePalette.current
    Dialog(
        onDismissRequest = onDismissRequest,
        properties = DialogProperties(
            dismissOnBackPress = true,
            dismissOnClickOutside = dismissOnClickOutside,
            usePlatformDefaultWidth = false,
        ),
    ) {
        Surface(
            modifier = Modifier
                .fillMaxWidth(0.92f)
                .widthIn(max = 460.dp),
            shape = RoundedCornerShape(20.dp),
            color = palette.card,
            border = BorderStroke(1.dp, palette.cardBorder),
            shadowElevation = 16.dp,
        ) {
            Column(
                modifier = Modifier.padding(20.dp),
                verticalArrangement = Arrangement.spacedBy(14.dp),
            ) {
                content()
            }
        }
    }
}

@Composable
private fun ReleaseHeader(
    title: String,
    release: AndroidRelease,
) {
    val palette = LocalMobilePalette.current
    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Box(
                modifier = Modifier
                    .size(40.dp)
                    .clip(RoundedCornerShape(12.dp))
                    .background(palette.accentSoft),
                contentAlignment = Alignment.Center,
            ) {
                Icon(
                    imageVector = Icons.Rounded.SystemUpdate,
                    contentDescription = null,
                    tint = palette.accent,
                    modifier = Modifier.size(22.dp),
                )
            }
            Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(
                    text = title,
                    fontSize = 17.5.sp,
                    fontWeight = FontWeight.Bold,
                    color = palette.ink,
                )
                val metaParts = buildList {
                    add(release.formattedSize)
                    release.formattedPublishedDate?.let { add("发布于 $it") }
                }
                Text(
                    text = metaParts.joinToString("  ·  "),
                    fontSize = 12.sp,
                    color = palette.muted,
                )
            }
        }

        RDSubtleCard(
            modifier = Modifier.fillMaxWidth(),
            padding = 10.dp,
            cornerRadius = 11.dp,
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                RDStatusBadge(
                    text = "v${BuildConfig.VERSION_NAME}",
                    tone = RDBadgeTone.NEUTRAL,
                )
                Icon(
                    imageVector = Icons.AutoMirrored.Rounded.ArrowForward,
                    contentDescription = "升级至",
                    tint = palette.muted,
                    modifier = Modifier.size(16.dp),
                )
                RDStatusBadge(
                    text = "v${release.version}",
                    tone = RDBadgeTone.ACCENT,
                )
            }
        }
    }
}

@Composable
private fun ReleaseNotesBody(
    blocks: List<ReleaseNoteBlock>,
    onOpenUrl: (String) -> Unit,
) {
    val palette = LocalMobilePalette.current
    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
        for (block in blocks) {
            when (block) {
                is ReleaseNoteBlock.Heading -> {
                    val fontSize = when (block.level) {
                        1 -> 15.5.sp
                        2 -> 14.5.sp
                        else -> 13.5.sp
                    }
                    Text(
                        text = buildSpanAnnotatedString(block.spans, palette, onOpenUrl),
                        fontSize = fontSize,
                        lineHeight = 21.sp,
                        fontWeight = FontWeight.Bold,
                        color = palette.ink,
                        modifier = Modifier.padding(top = 2.dp),
                    )
                }

                is ReleaseNoteBlock.BulletList -> {
                    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        for (item in block.items) {
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .padding(start = (item.indentLevel * 14).dp),
                                horizontalArrangement = Arrangement.spacedBy(7.dp),
                                verticalAlignment = Alignment.Top,
                            ) {
                                Text(
                                    text = item.marker ?: "•",
                                    fontSize = 13.5.sp,
                                    lineHeight = 20.sp,
                                    fontWeight = FontWeight.Bold,
                                    color = palette.accent,
                                )
                                Text(
                                    text = buildSpanAnnotatedString(item.spans, palette, onOpenUrl),
                                    fontSize = 13.5.sp,
                                    lineHeight = 20.sp,
                                    color = palette.ink,
                                    modifier = Modifier.weight(1f),
                                )
                            }
                        }
                    }
                }

                is ReleaseNoteBlock.Callout -> {
                    CalloutBlockView(block = block, onOpenUrl = onOpenUrl)
                }

                is ReleaseNoteBlock.Paragraph -> {
                    Text(
                        text = buildSpanAnnotatedString(block.spans, palette, onOpenUrl),
                        fontSize = 13.5.sp,
                        lineHeight = 20.sp,
                        color = palette.ink,
                    )
                }

                is ReleaseNoteBlock.CodeBlock -> {
                    Box(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(10.dp))
                            .background(palette.surfaceSubtle)
                            .horizontalScroll(rememberScrollState())
                            .padding(horizontal = 12.dp, vertical = 9.dp),
                    ) {
                        Text(
                            text = block.code,
                            fontSize = 12.sp,
                            lineHeight = 18.sp,
                            fontFamily = FontFamily.Monospace,
                            color = palette.ink,
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun CalloutBlockView(
    block: ReleaseNoteBlock.Callout,
    onOpenUrl: (String) -> Unit,
) {
    val palette = LocalMobilePalette.current
    val (accentColor, bgColor) = calloutColors(block.tone, palette)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .height(IntrinsicSize.Min)
            .clip(RoundedCornerShape(10.dp))
            .background(bgColor),
    ) {
        Box(
            modifier = Modifier
                .width(3.dp)
                .fillMaxHeight()
                .background(accentColor),
        )
        Column(
            modifier = Modifier
                .weight(1f)
                .padding(horizontal = 11.dp, vertical = 9.dp),
            verticalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            if (!block.title.isNullOrBlank()) {
                Text(
                    text = block.title,
                    fontSize = 12.5.sp,
                    fontWeight = FontWeight.Bold,
                    color = accentColor,
                )
            }
            for (paragraph in block.paragraphs) {
                Text(
                    text = buildSpanAnnotatedString(paragraph, palette, onOpenUrl),
                    fontSize = 13.sp,
                    lineHeight = 19.sp,
                    color = palette.ink,
                )
            }
        }
    }
}

@Composable
private fun InstallPermissionNotice() {
    val palette = LocalMobilePalette.current
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(10.dp))
            .background(palette.warningSoft)
            .padding(horizontal = 11.dp, vertical = 9.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        verticalAlignment = Alignment.Top,
    ) {
        Icon(
            imageVector = Icons.Rounded.WarningAmber,
            contentDescription = null,
            tint = palette.warning,
            modifier = Modifier
                .padding(top = 1.dp)
                .size(16.dp),
        )
        Text(
            text = "首次更新需在系统设置中允许 RemoteDesk 安装应用。授权返回后开始下载，安装前系统会再次确认。",
            fontSize = 12.5.sp,
            lineHeight = 18.sp,
            color = palette.ink,
            modifier = Modifier.weight(1f),
        )
    }
}

@Composable
private fun ReleasePageLinkRow(onClick: () -> Unit) {
    val palette = LocalMobilePalette.current
    Row(
        modifier = Modifier
            .clip(RoundedCornerShape(8.dp))
            .clickable(onClick = onClick)
            .padding(vertical = 4.dp, horizontal = 2.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(5.dp),
    ) {
        Icon(
            imageVector = Icons.AutoMirrored.Rounded.OpenInNew,
            contentDescription = null,
            tint = palette.accent,
            modifier = Modifier.size(15.dp),
        )
        Text(
            text = "查看完整发布页",
            fontSize = 13.sp,
            fontWeight = FontWeight.SemiBold,
            color = palette.accent,
        )
    }
}

private fun calloutColors(
    tone: ReleaseNoteCalloutTone,
    palette: MobilePalette,
): Pair<Color, Color> = when (tone) {
    ReleaseNoteCalloutTone.NOTE -> palette.accent to palette.accentSoft
    ReleaseNoteCalloutTone.TIP -> palette.ready to palette.readySoft
    ReleaseNoteCalloutTone.IMPORTANT -> palette.purple to palette.purpleSoft
    ReleaseNoteCalloutTone.WARNING -> palette.warning to palette.warningSoft
    ReleaseNoteCalloutTone.CAUTION -> palette.danger to palette.dangerSoft
}

private fun buildSpanAnnotatedString(
    spans: List<ReleaseNoteSpan>,
    palette: MobilePalette,
    onOpenUrl: (String) -> Unit,
): AnnotatedString = buildAnnotatedString {
    for (span in spans) {
        when (span) {
            is ReleaseNoteSpan.Text -> append(span.value)
            is ReleaseNoteSpan.Bold -> {
                withStyle(SpanStyle(fontWeight = FontWeight.SemiBold, color = palette.ink)) {
                    append(span.value)
                }
            }
            is ReleaseNoteSpan.Code -> {
                withStyle(
                    SpanStyle(
                        fontFamily = FontFamily.Monospace,
                        fontSize = 12.5.sp,
                        color = palette.accent,
                        background = palette.surfaceSubtle,
                    ),
                ) {
                    append(" ${span.value} ")
                }
            }
            is ReleaseNoteSpan.Link -> {
                val url = span.url
                if (url != null) {
                    val linkStyle = TextLinkStyles(
                        style = SpanStyle(
                            color = palette.accent,
                            fontWeight = FontWeight.Medium,
                            textDecoration = TextDecoration.Underline,
                        ),
                    )
                    withLink(
                        LinkAnnotation.Clickable(
                            tag = "release_note_url",
                            styles = linkStyle,
                            linkInteractionListener = { onOpenUrl(url) },
                        ),
                    ) {
                        append(span.label)
                    }
                } else {
                    append(span.label)
                }
            }
        }
    }
}

private fun openExternalUrl(context: Context, url: String) {
    val safeUrl = ReleaseNotesFormatter.sanitizeLinkUrl(url) ?: return
    try {
        val intent = Intent(Intent.ACTION_VIEW, Uri.parse(safeUrl)).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        context.startActivity(intent)
    } catch (_: Exception) {
        Toast.makeText(
            context,
            "无法打开浏览器查看发布页，请手动访问：$safeUrl",
            Toast.LENGTH_LONG,
        ).show()
    }
}
