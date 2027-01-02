package com.remotedesk.android.ui.screens

import android.view.KeyEvent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.DesktopWindows
import androidx.compose.material.icons.rounded.Hub
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material3.Badge
import androidx.compose.material3.BadgedBox
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationBarItemDefaults
import androidx.compose.material3.NavigationRail
import androidx.compose.material3.NavigationRailItem
import androidx.compose.material3.NavigationRailItemDefaults
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.remotedesk.android.ui.session.RemoteSessionScreen
import com.remotedesk.android.ui.theme.LocalMobilePalette
import com.remotedesk.android.ui.theme.RDBadgeTone
import com.remotedesk.android.ui.theme.RDStatusBadge
import com.remotedesk.android.ui.viewmodel.MobileAppUiState
import com.remotedesk.android.ui.viewmodel.MobileAppViewModel
import com.remotedesk.android.update.UpdateState

enum class MobileTab(val title: String, val icon: ImageVector) {
    DEVICES("我的设备", Icons.Rounded.DesktopWindows),
    NETWORK("网络与账号", Icons.Rounded.Hub),
    SETTINGS("设置", Icons.Rounded.Settings),
}

@Composable
fun MainScreen(
    uiState: MobileAppUiState,
    viewModel: MobileAppViewModel,
    isPortraitSessionMode: Boolean,
    onSessionActiveChanged: (Boolean) -> Unit,
    onTogglePortraitSessionMode: () -> Unit,
    onRegisterKeyForwarder: (((KeyEvent) -> Boolean)?) -> Unit,
) {
    val palette = LocalMobilePalette.current
    var selectedTab by rememberSaveable { mutableStateOf(MobileTab.DEVICES) }

    fun handleUserSelectTab(tab: MobileTab) {
        if (tab != MobileTab.DEVICES && uiState.pendingAutoConnect != null) {
            viewModel.cancelPendingAutoConnect(silent = true)
        }
        selectedTab = tab
    }

    LaunchedEffect(uiState.switchToDevicesTabToken) {
        if (uiState.switchToDevicesTabToken > 0L) {
            selectedTab = MobileTab.DEVICES
        }
    }

    val activeLaunch = uiState.activeSessionLaunch
    val isStreaming = activeLaunch != null
    val isUiBusyForPrompt = uiState.isConnectingOrPairing ||
        uiState.isAuthBusy ||
        uiState.manualPairPin != null ||
        uiState.securityPinPromptDevice != null ||
        uiState.pendingTlsMismatchPrompt != null ||
        uiState.isPresentingDeviceSheet ||
        uiState.pendingDeleteDevice != null ||
        uiState.renamingDeviceItem != null ||
        uiState.liteConsole.activeDevice != null ||
        uiState.quickSend.payload != null
    val lifecycleOwner = LocalLifecycleOwner.current

    DisposableEffect(lifecycleOwner, viewModel.updates) {
        viewModel.updates.setAppForeground(
            lifecycleOwner.lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED),
        )
        val observer = LifecycleEventObserver { _, event ->
            when (event) {
                Lifecycle.Event.ON_START -> viewModel.updates.setAppForeground(true)
                Lifecycle.Event.ON_STOP -> viewModel.updates.setAppForeground(false)
                else -> Unit
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose {
            lifecycleOwner.lifecycle.removeObserver(observer)
        }
    }

    LaunchedEffect(isStreaming, isUiBusyForPrompt) {
        viewModel.updates.updatePresentationEnvironment(
            isStreaming = isStreaming,
            isUiBusyForPrompt = isUiBusyForPrompt,
        )
    }

    LaunchedEffect(activeLaunch?.id) {
        onSessionActiveChanged(activeLaunch != null)
    }

    LaunchedEffect(selectedTab) {
        if (selectedTab == MobileTab.DEVICES || selectedTab == MobileTab.NETWORK) {
            if (uiState.isDirectP2PMode && uiState.hasDirectP2PCredentials) {
                viewModel.discoverDirectP2PPeersNow(silent = true)
            } else if (uiState.isLoggedIn && uiState.syncedDevices.isEmpty()) {
                viewModel.performCloudCheckin(silent = true)
            }
        }
    }

    if (activeLaunch != null) {
        RemoteSessionScreen(
            launch = activeLaunch,
            initialTouchMode = uiState.defaultTouchMode,
            trackpadSensitivity = uiState.trackpadSensitivity,
            initialHudVisible = uiState.hudVisibleByDefault,
            isPortraitSessionMode = isPortraitSessionMode,
            autoMatchResolution = uiState.settings.autoMatchResolution,
            autoSyncClipboard = uiState.settings.autoSyncClipboard,
            initialReplayEnabled = uiState.settings.replayBufferEnabled,
            initialReplayDurationSeconds = uiState.settings.replayDurationSeconds,
            initialReplayMaxMemoryMb = uiState.settings.replayMaxMemoryMb,
            initialCapsuleDockState = uiState.capsuleDockState,
            onCapsuleDockStateChanged = { viewModel.setCapsuleDockState(it) },
            onTogglePortraitMode = onTogglePortraitSessionMode,
            onStreamOptionsChanged = { viewModel.updateDefaultStreamOptions(it) },
            onSessionPrefsChanged = { autoMatch, autoClip ->
                viewModel.updateSessionPreferences(autoMatch, autoClip)
            },
            onReplayPrefsChanged = { enabled, durationSec, maxMemMb ->
                viewModel.updateReplayPreferences(enabled, durationSec, maxMemMb)
            },
            onRegisterKeyForwarder = onRegisterKeyForwarder,
            onDismiss = { viewModel.clearActiveSessionLaunch() },
        )
        return
    }

    val hasUpdateBadge = viewModel.updates.hasPendingUpdateBadge
    val keepUpdateDialogMounted = viewModel.updates.state is UpdateState.Downloading ||
        viewModel.updates.state is UpdateState.Installing
    if (!isUiBusyForPrompt || keepUpdateDialogMounted) {
        UpdateDialog(viewModel.updates)
    }

    BoxWithConstraints(
        modifier = Modifier
            .fillMaxSize()
            .background(palette.windowSurface),
    ) {
        val isTablet = maxWidth >= 600.dp

        if (isTablet) {
            Row(modifier = Modifier.fillMaxSize()) {
                TabletNavigationRail(
                    selectedTab = selectedTab,
                    onSelectTab = { handleUserSelectTab(it) },
                    uiState = uiState,
                    hasUpdateBadge = hasUpdateBadge,
                )
                Box(
                    modifier = Modifier
                        .weight(1f)
                        .fillMaxHeight(),
                ) {
                    TabContent(
                        selectedTab = selectedTab,
                        uiState = uiState,
                        viewModel = viewModel,
                        isTablet = true,
                        onSelectTab = { handleUserSelectTab(it) },
                    )
                }
            }
        } else {
            Scaffold(
                containerColor = palette.windowSurface,
                bottomBar = {
                    NavigationBar(
                        containerColor = palette.card,
                        tonalElevation = 0.dp,
                    ) {
                        for (tab in MobileTab.entries) {
                            NavigationBarItem(
                                selected = selectedTab == tab,
                                onClick = { handleUserSelectTab(tab) },
                                icon = {
                                    TabIconWithUpdateBadge(
                                        tab = tab,
                                        showBadge = tab == MobileTab.SETTINGS && hasUpdateBadge,
                                    )
                                },
                                label = {
                                    Text(
                                        text = tab.title,
                                        fontSize = 11.5.sp,
                                        fontWeight = if (selectedTab == tab) FontWeight.SemiBold else FontWeight.Medium,
                                    )
                                },
                                colors = NavigationBarItemDefaults.colors(
                                    selectedIconColor = palette.accent,
                                    selectedTextColor = palette.accent,
                                    indicatorColor = palette.accentSoft,
                                    unselectedIconColor = palette.muted,
                                    unselectedTextColor = palette.muted,
                                ),
                            )
                        }
                    }
                },
            ) { innerPadding ->
                Box(
                    modifier = Modifier
                        .fillMaxSize()
                        .padding(bottom = innerPadding.calculateBottomPadding()),
                ) {
                    TabContent(
                        selectedTab = selectedTab,
                        uiState = uiState,
                        viewModel = viewModel,
                        isTablet = false,
                        onSelectTab = { handleUserSelectTab(it) },
                    )
                }
            }
        }

        AnimatedVisibility(
            visible = !uiState.bannerMessage.isNullOrEmpty(),
            enter = slideInVertically { -it } + fadeIn(),
            exit = slideOutVertically { -it } + fadeOut(),
            modifier = Modifier
                .align(Alignment.TopCenter)
                .safeDrawingPadding()
                .padding(horizontal = if (isTablet) 24.dp else 16.dp, vertical = 8.dp),
        ) {
            GlobalBanner(
                message = uiState.bannerMessage.orEmpty(),
                tone = uiState.bannerTone,
                onDismiss = { viewModel.dismissBanner() },
            )
        }

        if (uiState.isConnectingOrPairing && uiState.connectingStatusMessage != null) {
            ConnectingModalOverlay(message = uiState.connectingStatusMessage)
        }

        if (uiState.liteConsole.activeDevice != null) {
            LiteConsoleSheet(
                state = uiState.liteConsole,
                viewModel = viewModel,
                onDismiss = { viewModel.closeLiteConsole() },
            )
        }

        if (uiState.quickSend.payload != null) {
            QuickSendSheet(
                uiState = uiState,
                viewModel = viewModel,
            )
        }
    }
}

@Composable
private fun TabContent(
    selectedTab: MobileTab,
    uiState: MobileAppUiState,
    viewModel: MobileAppViewModel,
    isTablet: Boolean,
    onSelectTab: (MobileTab) -> Unit,
) {
    when (selectedTab) {
        MobileTab.DEVICES -> DevicesScreen(
            uiState = uiState,
            viewModel = viewModel,
            isTablet = isTablet,
            onSwitchToNetworkTab = { onSelectTab(MobileTab.NETWORK) },
        )
        MobileTab.NETWORK -> NetworkAccountScreen(
            uiState = uiState,
            viewModel = viewModel,
            isTablet = isTablet,
            onSwitchToDevicesTab = { onSelectTab(MobileTab.DEVICES) },
        )
        MobileTab.SETTINGS -> SettingsScreen(
            uiState = uiState,
            viewModel = viewModel,
            isTablet = isTablet,
        )
    }
}

@Composable
private fun TabIconWithUpdateBadge(
    tab: MobileTab,
    showBadge: Boolean,
) {
    val palette = LocalMobilePalette.current
    if (showBadge) {
        BadgedBox(
            badge = {
                Badge(
                    containerColor = palette.danger,
                    modifier = Modifier.size(8.dp),
                )
            },
        ) {
            Icon(
                imageVector = tab.icon,
                contentDescription = "${tab.title}（有可用更新）",
            )
        }
    } else {
        Icon(
            imageVector = tab.icon,
            contentDescription = tab.title,
        )
    }
}

@Composable
private fun TabletNavigationRail(
    selectedTab: MobileTab,
    onSelectTab: (MobileTab) -> Unit,
    uiState: MobileAppUiState,
    hasUpdateBadge: Boolean,
) {
    val palette = LocalMobilePalette.current
    NavigationRail(
        containerColor = palette.rail,
        modifier = Modifier.widthIn(min = 96.dp, max = 200.dp),
        header = {
            Column(
                modifier = Modifier.padding(top = 12.dp, bottom = 12.dp, start = 8.dp, end = 8.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                Text(
                    text = "RemoteDesk",
                    fontSize = 15.sp,
                    fontWeight = FontWeight.Bold,
                    color = palette.ink,
                )
                RDStatusBadge(
                    text = when {
                        uiState.isDirectP2PMode -> "P2P 直连"
                        uiState.isLoggedIn -> "已登录"
                        else -> "未登录"
                    },
                    tone = when {
                        uiState.isDirectP2PMode -> RDBadgeTone.PURPLE
                        uiState.isLoggedIn -> RDBadgeTone.READY
                        else -> RDBadgeTone.NEUTRAL
                    },
                )
            }
        },
    ) {
        for (tab in MobileTab.entries) {
            NavigationRailItem(
                selected = selectedTab == tab,
                onClick = { onSelectTab(tab) },
                icon = {
                    TabIconWithUpdateBadge(
                        tab = tab,
                        showBadge = tab == MobileTab.SETTINGS && hasUpdateBadge,
                    )
                },
                label = {
                    Text(
                        text = tab.title,
                        fontSize = 12.sp,
                        fontWeight = if (selectedTab == tab) FontWeight.SemiBold else FontWeight.Medium,
                    )
                },
                colors = NavigationRailItemDefaults.colors(
                    selectedIconColor = palette.accent,
                    selectedTextColor = palette.accent,
                    indicatorColor = palette.accentSoft,
                    unselectedIconColor = palette.muted,
                    unselectedTextColor = palette.muted,
                ),
            )
        }

        Spacer(Modifier.weight(1f))

        Column(
            modifier = Modifier.padding(horizontal = 8.dp, vertical = 14.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            HorizontalDivider(color = palette.line)
            RDStatusBadge(
                text = if (uiState.easyTierRunning) "no-tun" else "待命",
                tone = if (uiState.easyTierRunning) RDBadgeTone.READY else RDBadgeTone.NEUTRAL,
            )
            uiState.effectiveLocalVirtualIpv4?.let { vip ->
                Text(
                    text = vip,
                    fontSize = 11.sp,
                    fontFamily = FontFamily.Monospace,
                    color = palette.accent,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
    }
}

@Composable
private fun GlobalBanner(
    message: String,
    tone: RDBadgeTone,
    onDismiss: () -> Unit,
) {
    val palette = LocalMobilePalette.current
    val dotColor = when (tone) {
        RDBadgeTone.READY -> palette.ready
        RDBadgeTone.WARNING -> palette.warning
        RDBadgeTone.DANGER -> palette.danger
        RDBadgeTone.PURPLE -> palette.purple
        RDBadgeTone.ACCENT -> palette.accent
        RDBadgeTone.NEUTRAL -> palette.muted
    }

    Surface(
        modifier = Modifier
            .fillMaxWidth()
            .widthIn(max = 560.dp)
            .shadow(8.dp, RoundedCornerShape(14.dp)),
        shape = RoundedCornerShape(14.dp),
        color = palette.card,
        border = BorderStroke(1.dp, palette.cardBorder),
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 14.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Box(
                modifier = Modifier
                    .size(8.dp)
                    .clip(CircleShape)
                    .background(dotColor),
            )
            Text(
                text = message,
                fontSize = 13.sp,
                fontWeight = FontWeight.Medium,
                color = palette.ink,
                maxLines = 3,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f),
            )
            IconButton(
                onClick = onDismiss,
                modifier = Modifier.size(28.dp),
            ) {
                Icon(
                    imageVector = Icons.Rounded.Close,
                    contentDescription = "关闭提示",
                    tint = palette.muted,
                    modifier = Modifier.size(16.dp),
                )
            }
        }
    }
}

@Composable
private fun ConnectingModalOverlay(message: String) {
    val palette = LocalMobilePalette.current
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black.copy(alpha = 0.34f)),
        contentAlignment = Alignment.Center,
    ) {
        Surface(
            modifier = Modifier.padding(32.dp),
            shape = RoundedCornerShape(16.dp),
            color = palette.card,
            border = BorderStroke(1.dp, palette.cardBorder),
            shadowElevation = 12.dp,
        ) {
            Column(
                modifier = Modifier.padding(horizontal = 28.dp, vertical = 22.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                CircularProgressIndicator(color = palette.accent)
                Text(
                    text = message,
                    fontSize = 14.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = palette.ink,
                    textAlign = TextAlign.Center,
                )
            }
        }
    }
}
