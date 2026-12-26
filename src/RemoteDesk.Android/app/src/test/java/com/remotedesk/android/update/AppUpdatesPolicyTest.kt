package com.remotedesk.android.update

import android.content.Intent
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.delay
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.advanceUntilIdle
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class AppUpdatesPolicyTest {

    private class InMemoryUpdatePreferencesStore(
        override var automaticCheckEnabled: Boolean = true,
        override var ignoredVersionCode: Long = 0L,
        override var ignoredVersionName: String? = null,
    ) : UpdatePreferencesStore

    private class FakeUpdateGateway(
        var latestRelease: AndroidRelease? = null,
        var installPermissionGranted: Boolean = true,
        var fetchError: Throwable? = null,
        var downloadBlock: (suspend (AndroidRelease, (Int) -> Unit, () -> Unit, (Intent) -> Unit) -> Unit)? = null,
    ) : UpdateGateway {
        var fetchCalls: Int = 0
        var downloadCalls: Int = 0

        override suspend fun fetchLatest(): AndroidRelease? {
            fetchCalls++
            fetchError?.let { throw it }
            return latestRelease
        }

        override fun canRequestPackageInstalls(): Boolean = installPermissionGranted

        override suspend fun downloadAndInstall(
            release: AndroidRelease,
            onProgress: (Int) -> Unit,
            onInstallStarted: () -> Unit,
            onInstallConfirmation: (Intent) -> Unit,
        ) {
            downloadCalls++
            val custom = downloadBlock
            if (custom != null) {
                custom(release, onProgress, onInstallStarted, onInstallConfirmation)
            } else {
                onProgress(50)
                onProgress(100)
                onInstallStarted()
            }
        }
    }

    private fun release(version: String, code: Long, notes: String = "## 更新\n- 优化体验") = AndroidRelease(
        version = version,
        code = code,
        notes = notes,
        bytes = 24L * 1024 * 1024,
        publishedAt = "2026-12-26T09:00:00Z",
    )

    @Test
    fun backgroundCheckOnlyFetchesMetadataNeverDownloadsSilently() = runTest {
        val store = InMemoryUpdatePreferencesStore()
        val v230 = release("2.3.0", 20300)
        val gateway = FakeUpdateGateway(latestRelease = v230)

        val updates = AppUpdates(
            scope = this,
            store = store,
            gateway = gateway,
            currentVersionName = "2.2.10",
            autoCheckOnInit = true,
        )
        advanceUntilIdle()

        assertEquals(1, gateway.fetchCalls)
        assertEquals(0, gateway.downloadCalls)
        assertEquals(UpdateState.Available(v230, fromManualCheck = false), updates.state)
        assertTrue(updates.hasPendingUpdateBadge)
    }

    @Test
    fun deferForSessionClosesPromptNowAndRemindsAgainOnNextLaunch() = runTest {
        val store = InMemoryUpdatePreferencesStore()
        val v230 = release("2.3.0", 20300)
        val gateway = FakeUpdateGateway(latestRelease = v230)

        val firstSession = AppUpdates(
            scope = this,
            store = store,
            gateway = gateway,
            currentVersionName = "2.2.10",
            autoCheckOnInit = true,
        )
        advanceUntilIdle()
        assertTrue(firstSession.state is UpdateState.Available)

        // User taps "暂不更新"
        firstSession.deferForSession()
        assertEquals(UpdateState.Idle, firstSession.state)
        assertEquals(0L, store.ignoredVersionCode)
        assertNull(store.ignoredVersionName)
        assertEquals(20300L, firstSession.dismissedSessionCode)
        // Badge remains visible so user can still open update from Settings.
        assertTrue(firstSession.hasPendingUpdateBadge)

        // Another automatic check in the same session stays quiet.
        firstSession.checkLatest(manual = false)
        advanceUntilIdle()
        assertEquals(UpdateState.Idle, firstSession.state)

        // Next cold launch (fresh AppUpdates instance sharing the persisted store) reminds again.
        val nextLaunch = AppUpdates(
            scope = this,
            store = store,
            gateway = gateway,
            currentVersionName = "2.2.10",
            autoCheckOnInit = true,
        )
        advanceUntilIdle()
        assertEquals(UpdateState.Available(v230, fromManualCheck = false), nextLaunch.state)
    }

    @Test
    fun ignorePersistsUntilHigherVersionAndManualCheckStillShowsRelease() = runTest {
        val store = InMemoryUpdatePreferencesStore()
        val v230 = release("2.3.0", 20300)
        val v231 = release("2.3.1", 20301)
        val gateway = FakeUpdateGateway(latestRelease = v230)

        val firstSession = AppUpdates(
            scope = this,
            store = store,
            gateway = gateway,
            currentVersionName = "2.2.10",
            autoCheckOnInit = true,
        )
        advanceUntilIdle()
        assertTrue(firstSession.state is UpdateState.Available)

        // User taps "忽略此版本"
        firstSession.ignore()
        assertEquals(UpdateState.Idle, firstSession.state)
        assertEquals(20300L, store.ignoredVersionCode)
        assertEquals("2.3.0", store.ignoredVersionName)
        assertFalse(firstSession.hasPendingUpdateBadge)

        // Next launch with same version: stays quiet and badge stays off.
        val secondLaunch = AppUpdates(
            scope = this,
            store = store,
            gateway = gateway,
            currentVersionName = "2.2.10",
            autoCheckOnInit = true,
        )
        advanceUntilIdle()
        assertEquals(UpdateState.Idle, secondLaunch.state)
        assertFalse(secondLaunch.hasPendingUpdateBadge)

        // Manual check from Settings still shows the ignored release so user can review/install anytime.
        secondLaunch.checkLatest(manual = true)
        advanceUntilIdle()
        assertEquals(UpdateState.Available(v230, fromManualCheck = true), secondLaunch.state)
        secondLaunch.deferForSession()

        // Higher version published -> automatically resumes prompt and badge.
        gateway.latestRelease = v231
        val thirdLaunch = AppUpdates(
            scope = this,
            store = store,
            gateway = gateway,
            currentVersionName = "2.2.10",
            autoCheckOnInit = true,
        )
        advanceUntilIdle()
        assertEquals(UpdateState.Available(v231, fromManualCheck = false), thirdLaunch.state)
        assertTrue(thirdLaunch.hasPendingUpdateBadge)
    }

    @Test
    fun defersPromptDuringRemoteStreamingAndPresentsUponReturningToMainScreen() = runTest {
        val store = InMemoryUpdatePreferencesStore()
        val v230 = release("2.3.0", 20300)
        val gateway = FakeUpdateGateway(latestRelease = v230)

        val updates = AppUpdates(
            scope = this,
            store = store,
            gateway = gateway,
            currentVersionName = "2.2.10",
            autoCheckOnInit = false,
        )

        // Enter active remote streaming session before check completes.
        updates.setStreamingActive(true)
        updates.checkLatest(manual = false)
        advanceUntilIdle()

        // Strict DND: no popup during streaming, badge lit and prompt queued.
        assertEquals(UpdateState.Idle, updates.state)
        assertTrue(updates.hasDeferredAutoPrompt)
        assertTrue(updates.hasPendingUpdateBadge)
        assertEquals(0, gateway.downloadCalls)

        // Exit streaming back to main screen -> deferred prompt pops immediately.
        updates.setStreamingActive(false)
        assertFalse(updates.hasDeferredAutoPrompt)
        assertEquals(UpdateState.Available(v230, fromManualCheck = false), updates.state)
    }

    @Test
    fun defersPromptInBackgroundAndBusyUiAndAvoidsRaceWhenTransitioningToStreaming() = runTest {
        val store = InMemoryUpdatePreferencesStore()
        val v230 = release("2.3.0", 20300)
        val gateway = FakeUpdateGateway(latestRelease = v230)

        val updates = AppUpdates(
            scope = this,
            store = store,
            gateway = gateway,
            currentVersionName = "2.2.10",
            autoCheckOnInit = false,
        )

        // App in background during check -> defer popup, keep badge.
        updates.setAppForeground(false)
        updates.checkLatest(manual = false)
        advanceUntilIdle()
        assertEquals(UpdateState.Idle, updates.state)
        assertTrue(updates.hasDeferredAutoPrompt)
        assertTrue(updates.hasPendingUpdateBadge)

        // Returning to foreground while connecting modal is busy -> still do not interrupt.
        updates.updatePresentationEnvironment(
            isStreaming = false,
            isAppForeground = true,
            isUiBusyForPrompt = true,
        )
        assertEquals(UpdateState.Idle, updates.state)
        assertTrue(updates.hasDeferredAutoPrompt)

        // Atomic transition from connecting overlay directly into streaming -> must not flash popup.
        updates.updatePresentationEnvironment(
            isStreaming = true,
            isUiBusyForPrompt = false,
        )
        assertEquals(UpdateState.Idle, updates.state)
        assertTrue(updates.hasDeferredAutoPrompt)

        // Leaving streaming cleanly triggers deferred prompt.
        updates.updatePresentationEnvironment(
            isStreaming = false,
            isUiBusyForPrompt = false,
        )
        assertEquals(UpdateState.Available(v230, fromManualCheck = false), updates.state)
    }

    @Test
    fun foregroundResumeReChecksOnlyAfterSixHourInterval() = runTest {
        var nowMs = 1_000_000L
        val store = InMemoryUpdatePreferencesStore()
        val gateway = FakeUpdateGateway(latestRelease = null)

        val updates = AppUpdates(
            scope = this,
            store = store,
            gateway = gateway,
            currentVersionName = "2.2.10",
            clock = { nowMs },
            autoCheckOnInit = true,
        )
        advanceUntilIdle()
        assertEquals(1, gateway.fetchCalls)

        // 2 hours later: returning to foreground does not re-check yet.
        updates.setAppForeground(false)
        nowMs += 2L * 60 * 60 * 1000
        updates.setAppForeground(true)
        advanceUntilIdle()
        assertEquals(1, gateway.fetchCalls)

        // 6 hours later: returning to foreground triggers metadata-only check.
        val v230 = release("2.3.0", 20300)
        gateway.latestRelease = v230
        updates.setAppForeground(false)
        nowMs += AppUpdates.AUTO_CHECK_INTERVAL_MS
        updates.setAppForeground(true)
        advanceUntilIdle()
        assertEquals(2, gateway.fetchCalls)
        assertEquals(0, gateway.downloadCalls)
        assertEquals(UpdateState.Available(v230, fromManualCheck = false), updates.state)
    }

    @Test
    fun supportsInPlaceDownloadProgressCancellationAndPermissionGate() = runTest {
        val store = InMemoryUpdatePreferencesStore()
        val v230 = release("2.3.0", 20300)
        val gateway = FakeUpdateGateway(
            latestRelease = v230,
            installPermissionGranted = false,
            downloadBlock = { _, onProgress, onInstallStarted, _ ->
                onProgress(25)
                delay(500)
                onProgress(80)
                delay(500)
                onProgress(100)
                onInstallStarted()
            },
        )

        val updates = AppUpdates(
            scope = this,
            store = store,
            gateway = gateway,
            currentVersionName = "2.2.10",
            autoCheckOnInit = true,
        )
        advanceUntilIdle()

        // Without install permission -> shows guidance message with retryRelease, never downloads.
        updates.download()
        val msg = updates.state as UpdateState.Message
        assertEquals(v230, msg.retryRelease)
        assertEquals(0, gateway.downloadCalls)

        // After granting permission -> starts downloading and tracks progress.
        gateway.installPermissionGranted = true
        updates.download()
        advanceTimeBy(100)
        val downloading = updates.state as UpdateState.Downloading
        assertEquals(v230, downloading.release)
        assertEquals(25, downloading.progress)
        assertEquals(1, gateway.downloadCalls)

        // Cancel mid-download -> returns to Idle without persisting ignore, badge stays available.
        updates.cancelDownload()
        advanceUntilIdle()
        assertEquals(UpdateState.Idle, updates.state)
        assertEquals(0L, store.ignoredVersionCode)
        assertTrue(updates.hasPendingUpdateBadge)

        // Re-open from Settings and finish full download+install -> clears badge.
        updates.openAvailableRelease()
        assertEquals(UpdateState.Available(v230, fromManualCheck = true), updates.state)
        updates.download()
        advanceUntilIdle()
        assertEquals(UpdateState.Idle, updates.state)
        assertNull(updates.availableRelease)
        assertFalse(updates.hasPendingUpdateBadge)
    }

    @Test
    fun manualCheckOnIgnoredVersionDeferredByStreamingStillPresentsAfterExit() = runTest {
        val v230 = release("2.3.0", 20300)
        val store = InMemoryUpdatePreferencesStore(
            ignoredVersionCode = v230.code,
            ignoredVersionName = v230.version,
        )
        val gateway = FakeUpdateGateway(latestRelease = v230)

        val updates = AppUpdates(
            scope = this,
            store = store,
            gateway = gateway,
            currentVersionName = "2.2.10",
            autoCheckOnInit = false,
        )

        updates.setStreamingActive(true)
        updates.checkLatest(manual = true)
        advanceUntilIdle()
        assertEquals(UpdateState.Idle, updates.state)
        assertTrue(updates.hasDeferredAutoPrompt)

        updates.setStreamingActive(false)
        assertFalse(updates.hasDeferredAutoPrompt)
        assertEquals(UpdateState.Available(v230, fromManualCheck = true), updates.state)
    }
}
