package com.remotedesk.android.storage

import com.remotedesk.android.models.RecorderConstants
import com.remotedesk.android.models.RecorderStatus
import com.remotedesk.android.models.ReplaySettingsPolicy
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class ReplaySettingsAndStoreTest {
    @Rule
    @JvmField
    val tempFolder = TemporaryFolder()

    @Test
    fun replayDurationAndMemoryNormalizationEnforcesBoundaries() {
        assertEquals(60, ReplaySettingsPolicy.normalizeDurationSeconds(null))
        assertEquals(60, ReplaySettingsPolicy.normalizeDurationSeconds(0))
        assertEquals(60, ReplaySettingsPolicy.normalizeDurationSeconds(-30))
        assertEquals(30, ReplaySettingsPolicy.normalizeDurationSeconds(15))
        assertEquals(30, ReplaySettingsPolicy.normalizeDurationSeconds(30))
        assertEquals(30, ReplaySettingsPolicy.normalizeDurationSeconds(45))
        assertEquals(60, ReplaySettingsPolicy.normalizeDurationSeconds(46))
        assertEquals(60, ReplaySettingsPolicy.normalizeDurationSeconds(60))
        assertEquals(60, ReplaySettingsPolicy.normalizeDurationSeconds(90))
        assertEquals(120, ReplaySettingsPolicy.normalizeDurationSeconds(91))
        assertEquals(120, ReplaySettingsPolicy.normalizeDurationSeconds(120))
        assertEquals(120, ReplaySettingsPolicy.normalizeDurationSeconds(600))

        assertEquals(384, ReplaySettingsPolicy.normalizeMaxMemoryMb(null))
        assertEquals(384, ReplaySettingsPolicy.normalizeMaxMemoryMb(0))
        assertEquals(384, ReplaySettingsPolicy.normalizeMaxMemoryMb(-100))
        assertEquals(64, ReplaySettingsPolicy.normalizeMaxMemoryMb(16))
        assertEquals(64, ReplaySettingsPolicy.normalizeMaxMemoryMb(64))
        assertEquals(256, ReplaySettingsPolicy.normalizeMaxMemoryMb(256))
        assertEquals(1024, ReplaySettingsPolicy.normalizeMaxMemoryMb(1024))
        assertEquals(1024, ReplaySettingsPolicy.normalizeMaxMemoryMb(8192))
    }

    @Test
    fun legacySettingsWithoutReplayFieldsLoadSafeDefaults() {
        val file = tempFolder.newFile("legacy_settings.json")
        file.writeText("""{"useDarkTheme":true,"autoSyncClipboard":false}""")

        val store = SettingsStore(file)
        val loaded = store.load()
        assertFalse(loaded.replayBufferEnabled)
        assertEquals(60, loaded.replayDurationSeconds)
        assertEquals(384, loaded.replayMaxMemoryMb)
        assertTrue(loaded.useDarkTheme)
        assertFalse(loaded.autoSyncClipboard)
    }

    @Test
    fun outOfRangeReplaySettingsAreNormalizedOnLoadAndSave() {
        val file = tempFolder.newFile("corrupt_replay.json")
        file.writeText(
            """
            {
              "replayBufferEnabled": true,
              "replayDurationSeconds": 999,
              "replayMaxMemoryMb": 12
            }
            """.trimIndent(),
        )

        val store = SettingsStore(file)
        val loaded = store.load()
        assertTrue(loaded.replayBufferEnabled)
        assertEquals(120, loaded.replayDurationSeconds)
        assertEquals(64, loaded.replayMaxMemoryMb)

        // Saving out-of-range values also normalizes before persisting
        store.save(
            AppSettings(
                replayBufferEnabled = true,
                replayDurationSeconds = 10,
                replayMaxMemoryMb = 9999,
            ),
        )
        val reloaded = store.load()
        assertTrue(reloaded.replayBufferEnabled)
        assertEquals(30, reloaded.replayDurationSeconds)
        assertEquals(1024, reloaded.replayMaxMemoryMb)
    }

    @Test
    fun recorderStatusNativeFieldsAndFormattingHelpersWorkCorrectly() {
        assertNull(RecorderStatus.fromNativeFields(longArrayOf(1, 60, 384)))

        val status = RecorderStatus.fromNativeFields(
            longArrayOf(
                1L,             // replay_enabled
                120L,           // replay_duration_sec
                512L,           // replay_max_memory_mb
                1L,             // is_recording
                0L,             // is_exporting
                45_000L,        // replay_buffered_ms
                128_000_000L,   // replay_memory_bytes
                83_500L,        // recording_duration_ms
                64_000_000L,    // recording_bytes
            ),
        )
        assertNotNull(status)
        assertTrue(status!!.replayEnabled)
        assertEquals(120, status.replayDurationSec)
        assertEquals(512, status.replayMaxMemoryMb)
        assertTrue(status.isRecording)
        assertFalse(status.isExporting)
        assertEquals(45_000L, status.replayBufferedMs)
        assertEquals(128_000_000L, status.replayMemoryBytes)
        assertEquals(83_500L, status.recordingDurationMs)
        assertEquals(64_000_000L, status.recordingBytes)

        assertEquals("00:00", MediaExportStore.formatDurationClock(0L))
        assertEquals("01:23", MediaExportStore.formatDurationClock(83_500L))
        assertEquals("1:01:05", MediaExportStore.formatDurationClock(3_665_000L))
        assertEquals("512 B", MediaExportStore.formatByteSize(512L))
        assertEquals("1.5 MB", MediaExportStore.formatByteSize(1_572_864L))
        assertTrue(RecorderConstants.describeError(RecorderConstants.ERR_NO_KEYFRAME).contains("关键帧"))
        assertTrue(RecorderConstants.describeError(RecorderConstants.ERR_NOT_STREAMING).isNotBlank())
    }
}
