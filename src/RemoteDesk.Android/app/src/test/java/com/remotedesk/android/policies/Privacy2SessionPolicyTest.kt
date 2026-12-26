package com.remotedesk.android.policies

import com.remotedesk.android.models.AgentEventEnvelopeDto
import com.remotedesk.android.models.AgentEventTypes
import com.remotedesk.android.models.PrivacyBackgroundConstants
import com.remotedesk.android.models.PrivacyIntrusionEventDto
import com.remotedesk.android.models.PrivacyIntrusionInputKinds
import com.remotedesk.android.models.PrivacyThemeIds
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class Privacy2SessionPolicyTest {

    private fun makePhysicalInputEvent(
        seq: Long,
        deviceKey: String? = "host-abc",
        inputKind: String = PrivacyIntrusionInputKinds.MOUSE,
        privacyEnabled: Boolean? = true,
    ) = AgentEventEnvelopeDto(
        sequence = seq,
        eventType = AgentEventTypes.PHYSICAL_INPUT_DETECTED,
        occurredAtUtc = 1766700000L + seq,
        deviceKey = deviceKey,
        intrusion = PrivacyIntrusionEventDto(
            eventType = AgentEventTypes.PHYSICAL_INPUT_DETECTED,
            inputKind = inputKind,
            autoLocked = false,
            occurredAtUtc = 1766700000L + seq,
            privacyEnabled = privacyEnabled,
        ),
    )

    private fun makeForceDismissEvent(
        seq: Long,
        deviceKey: String? = "host-abc",
        autoLocked: Boolean = false,
    ) = AgentEventEnvelopeDto(
        sequence = seq,
        eventType = AgentEventTypes.PRIVACY_FORCE_DISMISSED,
        occurredAtUtc = 1766700100L + seq,
        deviceKey = deviceKey,
        intrusion = PrivacyIntrusionEventDto(
            eventType = AgentEventTypes.PRIVACY_FORCE_DISMISSED,
            inputKind = PrivacyIntrusionInputKinds.HOTKEY,
            autoLocked = autoLocked,
            occurredAtUtc = 1766700100L + seq,
            privacyEnabled = false,
        ),
    )

    @Test
    fun staleGenerationAndClosingSessionEventsAreDropped() {
        val guard = PrivacyEventSessionGuard(expectedDeviceKey = "host-abc")
        guard.onSessionGenerationStarted(2)

        val stale = guard.evaluate(
            eventGeneration = 1,
            isSessionClosing = false,
            hasActiveSession = true,
            envelope = makeForceDismissEvent(seq = 1),
        )
        assertFalse(stale.accepted)
        assertEquals("stale_generation", stale.dropReason)
        assertNull(stale.alert)
        assertNull(stale.syncedPrivacyEnabled)

        val closing = guard.evaluate(
            eventGeneration = 2,
            isSessionClosing = true,
            hasActiveSession = true,
            envelope = makeForceDismissEvent(seq = 2),
        )
        assertFalse(closing.accepted)
        assertEquals("session_closing", closing.dropReason)

        val inactive = guard.evaluate(
            eventGeneration = 2,
            isSessionClosing = false,
            hasActiveSession = false,
            envelope = makeForceDismissEvent(seq = 3),
        )
        assertFalse(inactive.accepted)
        assertEquals("no_active_session", inactive.dropReason)
    }

    @Test
    fun mismatchedDeviceKeyPreventsCrossDeviceEventCrosstalk() {
        val guard = PrivacyEventSessionGuard(expectedDeviceKey = "host-abc")
        guard.onSessionGenerationStarted(1)

        val wrongDevice = guard.evaluate(
            eventGeneration = 1,
            isSessionClosing = false,
            hasActiveSession = true,
            envelope = makePhysicalInputEvent(seq = 1, deviceKey = "host-other"),
        )
        assertFalse(wrongDevice.accepted)
        assertEquals("device_key_mismatch", wrongDevice.dropReason)

        // Case-insensitive match should succeed
        val rightDevice = guard.evaluate(
            eventGeneration = 1,
            isSessionClosing = false,
            hasActiveSession = true,
            envelope = makePhysicalInputEvent(seq = 2, deviceKey = "HOST-ABC"),
        )
        assertTrue(rightDevice.accepted)
        assertNotNull(rightDevice.alert)
    }

    @Test
    fun duplicateSequencesAreSuppressedAndResetOnNewGeneration() {
        val guard = PrivacyEventSessionGuard(expectedDeviceKey = "host-abc")
        guard.onSessionGenerationStarted(1)

        val first = guard.evaluate(1, false, true, makePhysicalInputEvent(seq = 5))
        assertTrue(first.accepted)

        val dup = guard.evaluate(1, false, true, makePhysicalInputEvent(seq = 5))
        assertFalse(dup.accepted)
        assertEquals("duplicate_sequence", dup.dropReason)

        val older = guard.evaluate(1, false, true, makePhysicalInputEvent(seq = 4))
        assertFalse(older.accepted)
        assertEquals("duplicate_sequence", older.dropReason)

        // New generation resets sequence watermark cleanly
        guard.onSessionGenerationStarted(2)
        val afterReconnect = guard.evaluate(2, false, true, makePhysicalInputEvent(seq = 1))
        assertTrue(afterReconnect.accepted)
    }

    @Test
    fun physicalInputAndForceDismissProduceExpectedSeverityAndPrivacySync() {
        val guard = PrivacyEventSessionGuard(expectedDeviceKey = "host-abc")
        guard.onSessionGenerationStarted(1)

        val touch = guard.evaluate(
            eventGeneration = 1,
            isSessionClosing = false,
            hasActiveSession = true,
            envelope = makePhysicalInputEvent(seq = 1, inputKind = PrivacyIntrusionInputKinds.KEYBOARD, privacyEnabled = null),
        )
        assertTrue(touch.accepted)
        assertEquals(PrivacyAlertSeverity.WARNING, touch.alert?.severity)
        assertTrue(touch.alert!!.title.contains("键盘"))
        assertNull(touch.syncedPrivacyEnabled)

        val dismiss = guard.evaluate(
            eventGeneration = 1,
            isSessionClosing = false,
            hasActiveSession = true,
            envelope = makeForceDismissEvent(seq = 2, autoLocked = true),
        )
        assertTrue(dismiss.accepted)
        assertEquals(PrivacyAlertSeverity.CRITICAL, dismiss.alert?.severity)
        assertTrue(dismiss.alert!!.autoLocked)
        assertTrue(dismiss.alert!!.title.contains("自动锁屏"))
        assertEquals(false, dismiss.syncedPrivacyEnabled)

        val unknownFuture = guard.evaluate(
            eventGeneration = 1,
            isSessionClosing = false,
            hasActiveSession = true,
            envelope = AgentEventEnvelopeDto(sequence = 3, eventType = "future_v24_terminal_notice", deviceKey = "host-abc"),
        )
        assertFalse(unknownFuture.accepted)
        assertEquals("unhandled_event_type", unknownFuture.dropReason)
    }

    @Test
    fun themeCatalogCoversAllFourBuiltInThemesAndSanitizesInputs() {
        assertEquals(
            listOf(
                PrivacyThemeIds.CLOCK_BADGE,
                PrivacyThemeIds.SYSTEM_UPDATE,
                PrivacyThemeIds.GEEK_TERMINAL,
                PrivacyThemeIds.POMODORO_BOARD,
            ),
            Privacy2ThemeCatalog.themes.map { it.themeId },
        )

        assertEquals(PrivacyThemeIds.CLOCK_BADGE, Privacy2ThemeCatalog.findTheme("unknown_skin").themeId)
        assertEquals(PrivacyBackgroundConstants.MIN_COUNTDOWN_MINUTES, Privacy2ThemeCatalog.clampCountdownMinutes(0))
        assertEquals(PrivacyBackgroundConstants.MAX_COUNTDOWN_MINUTES, Privacy2ThemeCatalog.clampCountdownMinutes(9999))
        assertEquals(45, Privacy2ThemeCatalog.clampCountdownMinutes(45))

        assertEquals("Hello World", Privacy2ThemeCatalog.sanitizeTitle("  Hello\n\tWorld  "))
        assertEquals(
            PrivacyBackgroundConstants.MAX_TITLE_LENGTH,
            Privacy2ThemeCatalog.sanitizeTitle("A".repeat(250)).length,
        )
        assertEquals(
            PrivacyBackgroundConstants.MAX_SUBTITLE_LENGTH,
            Privacy2ThemeCatalog.sanitizeSubtitle("B".repeat(350)).length,
        )
    }
}
