package com.remotedesk.android.models

import kotlinx.serialization.KSerializer
import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException
import kotlinx.serialization.descriptors.PrimitiveKind
import kotlinx.serialization.descriptors.PrimitiveSerialDescriptor
import kotlinx.serialization.descriptors.SerialDescriptor
import kotlinx.serialization.encoding.Decoder
import kotlinx.serialization.encoding.Encoder
import kotlinx.serialization.json.JsonDecoder
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonPrimitive

object AgentIpcConstants {
    const val DEFAULT_AGENT_PORT: Int = 47999
    const val ERROR_SUNSHINE_REPROVISIONED_RETRY: String = "SUNSHINE_REPROVISIONED_RETRY"
    const val AGENT_VERSION: String = com.remotedesk.android.BuildConfig.VERSION_NAME
}

object AgentEventTypes {
    const val PHYSICAL_INPUT_DETECTED: String = "physical_input_detected"
    const val PRIVACY_FORCE_DISMISSED: String = "privacy_force_dismissed"
}

object PrivacyIntrusionInputKinds {
    const val MOUSE: String = "mouse"
    const val KEYBOARD: String = "keyboard"
    const val HOTKEY: String = "hotkey"
}

object PrivacyBackgroundConstants {
    const val DEFAULT_COUNTDOWN_MINUTES: Int = 25
    const val MIN_COUNTDOWN_MINUTES: Int = 1
    const val MAX_COUNTDOWN_MINUTES: Int = 1440
    const val MAX_TITLE_LENGTH: Int = 120
    const val MAX_SUBTITLE_LENGTH: Int = 200
    const val MAX_SUB_MODE_LENGTH: Int = 32

    const val ERROR_UNSUPPORTED_HOST: String = "UNSUPPORTED_HOST"
    const val ERROR_LINUX_UNSUPPORTED: String = "LINUX_PRIVACY_BACKGROUND_UNSUPPORTED"
    const val ERROR_INVALID_BACKDROP_MODE: String = "INVALID_BACKDROP_MODE"
    const val ERROR_INVALID_THEME_ID: String = "INVALID_PRIVACY_THEME"
    const val ERROR_INVALID_SUB_MODE: String = "INVALID_PRIVACY_SUBMODE"
    const val ERROR_INVALID_COUNTDOWN: String = "INVALID_COUNTDOWN_MINUTES"
}

object PrivacyThemeIds {
    const val CLOCK_BADGE: String = "clock_badge"
    const val SYSTEM_UPDATE: String = "system_update"
    const val GEEK_TERMINAL: String = "geek_terminal"
    const val POMODORO_BOARD: String = "pomodoro_board"

    val ALL: List<String> = listOf(
        CLOCK_BADGE,
        SYSTEM_UPDATE,
        GEEK_TERMINAL,
        POMODORO_BOARD,
    )

    const val GEEK_SUB_MODE_BUILD_LOG: String = "build_log"
    const val GEEK_SUB_MODE_MATRIX_RAIN: String = "matrix_rain"

    const val SYSTEM_UPDATE_SUB_MODE_AUTO: String = "auto"
    const val SYSTEM_UPDATE_SUB_MODE_WINDOWS: String = "windows"
    const val SYSTEM_UPDATE_SUB_MODE_MACOS: String = "macos"

    const val CLOCK_SUB_MODE_24H: String = "24h"
    const val CLOCK_SUB_MODE_12H: String = "12h"

    const val POMODORO_SUB_MODE_FOCUS: String = "focus"
    const val POMODORO_SUB_MODE_AWAY: String = "away"
    const val POMODORO_SUB_MODE_MEETING: String = "meeting"

    fun normalizeThemeIdOrDefault(raw: String?): String {
        val trimmed = raw?.trim()?.lowercase() ?: return CLOCK_BADGE
        return ALL.firstOrNull { it == trimmed } ?: CLOCK_BADGE
    }
}

@Serializable(with = PrivacyBackdropModeSerializer::class)
enum class PrivacyBackdropMode(val wireName: String, val intValue: Int) {
    SolidBlack("SolidBlack", 0),
    CustomMedia("CustomMedia", 1),
    BuiltInTheme("BuiltInTheme", 2);

    companion object {
        fun tryParse(raw: String?): PrivacyBackdropMode? {
            if (raw.isNullOrBlank()) return null
            val normalized = raw.trim().replace("_", "").replace("-", "").lowercase()
            return when (normalized) {
                "solidblack", "0" -> SolidBlack
                "custommedia", "1" -> CustomMedia
                "builtintheme", "2" -> BuiltInTheme
                else -> null
            }
        }

        fun fromInt(value: Int): PrivacyBackdropMode? =
            entries.firstOrNull { it.intValue == value }
    }
}

object PrivacyBackdropModeSerializer : KSerializer<PrivacyBackdropMode> {
    override val descriptor: SerialDescriptor =
        PrimitiveSerialDescriptor("PrivacyBackdropMode", PrimitiveKind.STRING)

    override fun serialize(encoder: Encoder, value: PrivacyBackdropMode) {
        encoder.encodeString(value.wireName)
    }

    override fun deserialize(decoder: Decoder): PrivacyBackdropMode {
        if (decoder is JsonDecoder) {
            val primitive = decoder.decodeJsonElement().jsonPrimitive
            if (primitive.isString) {
                return PrivacyBackdropMode.tryParse(primitive.content)
                    ?: throw SerializationException("无效的防窥遮罩模式: ${primitive.content}")
            }
            val intVal = primitive.intOrNull
            if (intVal != null) {
                return PrivacyBackdropMode.fromInt(intVal)
                    ?: throw SerializationException("无效的防窥遮罩模式数值: $intVal")
            }
            throw SerializationException("无效的防窥遮罩模式: ${primitive.content}")
        }
        val raw = decoder.decodeString()
        return PrivacyBackdropMode.tryParse(raw)
            ?: throw SerializationException("无效的防窥遮罩模式: $raw")
    }
}

@Serializable
data class AgentPeerInfoDto(
    val deviceKey: String,
    val hostname: String,
    val sunshineReady: Boolean,
    val sunshinePort: Int,
    val securityPinRequired: Boolean,
    val agentVersion: String? = null,
    val isBeingControlled: Boolean = false,
    val isControllingOther: Boolean = false,
    val controlledByName: String? = null,
    val supportsLiteConsole: Boolean? = null,
    val liteConsoleFilesEnabled: Boolean? = null,
    val liteConsoleProcessesEnabled: Boolean? = null,
    val liteConsoleTerminalEnabled: Boolean? = null,
    val liveThumbnailEnabled: Boolean? = null,
    val consolePinRequired: Boolean? = null,
)

@Serializable
data class AgentSessionClaimRequestDto(
    val sessionId: String,
    val controllerDeviceKey: String,
    val controllerName: String,
)

@Serializable
data class AgentSessionClaimResponseDto(
    val ok: Boolean,
    val error: String? = null,
    val message: String? = null,
    val unsupported: Boolean = false,
)

@Serializable
data class AgentSessionReleaseRequestDto(
    val sessionId: String,
)

@Serializable
data class AgentPairRequestDto(
    val pin: String,
    val clientName: String,
    val securityPin: String? = null,
)

@Serializable
data class AgentPairResponseDto(
    val ok: Boolean,
    val error: String? = null,
    val message: String? = null,
)

@Serializable
data class AgentClipboardDto(
    val sequence: Long,
    val kind: String,
    val text: String? = null,
    val imageBase64: String? = null,
    val sha256: String? = null,
)

@Serializable
data class AgentClipboardSetRequestDto(
    val kind: String,
    val text: String? = null,
    val imageBase64: String? = null,
)

@Serializable
data class AgentClipboardSetResponseDto(
    val ok: Boolean,
    val sha256: String? = null,
    val error: String? = null,
    val message: String? = null,
)

@Serializable
data class AgentFileUploadResultDto(
    val ok: Boolean,
    val fileName: String? = null,
    val savedPath: String? = null,
    val sizeBytes: Long = 0L,
    val sha256: String? = null,
    val error: String? = null,
    val message: String? = null,
)

@Serializable
data class DisplayModeInfo(
    val width: Int,
    val height: Int,
    val refreshRate: Int,
)

@Serializable
data class AgentDisplayStateDto(
    val current: DisplayModeInfo,
    val supported: List<DisplayModeInfo>,
    val overrideActive: Boolean,
    val original: DisplayModeInfo? = null,
    val privacyEnabled: Boolean? = null,
)

@Serializable
data class AgentDisplayApplyRequestDto(
    val width: Int,
    val height: Int,
    val refreshRate: Int,
    val sessionId: String? = null,
)

@Serializable
data class AgentDisplayApplyResultDto(
    val ok: Boolean,
    val changed: Boolean,
    val applied: DisplayModeInfo? = null,
    val original: DisplayModeInfo? = null,
    val error: String? = null,
    val message: String? = null,
)

@Serializable
data class AgentPrivacyRequestDto(
    val enabled: Boolean,
)

@Serializable
data class AgentPrivacyResultDto(
    val ok: Boolean,
    val enabled: Boolean,
    val error: String? = null,
    val message: String? = null,
)

@Serializable
data class PrivacyIntrusionEventDto(
    val eventType: String = "",
    val inputKind: String = "",
    val autoLocked: Boolean = false,
    val occurredAtUtc: Long = 0L,
    val privacyEnabled: Boolean? = null,
    val message: String? = null,
)

@Serializable
data class AgentEventEnvelopeDto(
    val sequence: Long = 0L,
    val eventType: String = "",
    val occurredAtUtc: Long = 0L,
    val deviceKey: String? = null,
    val intrusion: PrivacyIntrusionEventDto? = null,
    val payloadJson: String? = null,
)

@Serializable
data class PrivacyThemeConfigDto(
    val supported: Boolean = false,
    val mode: PrivacyBackdropMode = PrivacyBackdropMode.SolidBlack,
    val themeId: String = PrivacyThemeIds.CLOCK_BADGE,
    val title: String? = null,
    val subtitle: String? = null,
    val countdownMinutes: Int = PrivacyBackgroundConstants.DEFAULT_COUNTDOWN_MINUTES,
    val countdownStartedAtUtc: Long? = null,
    val subMode: String? = null,
    val hasCustomMedia: Boolean = false,
    val updatedUtc: Long = 0L,
    val error: String? = null,
    val message: String? = null,
)

@Serializable
data class PrivacyThemeUpdateRequestDto(
    val mode: PrivacyBackdropMode? = null,
    val themeId: String? = null,
    val title: String? = null,
    val subtitle: String? = null,
    val countdownMinutes: Int? = null,
    val countdownStartedAtUtc: Long? = null,
    val subMode: String? = null,
    val resetCountdown: Boolean = false,
)

@Serializable
data class PrivacyThemeResultDto(
    val ok: Boolean,
    val theme: PrivacyThemeConfigDto? = null,
    val error: String? = null,
    val message: String? = null,
)

@Serializable
data class PrivacySecuritySettingsDto(
    val supported: Boolean = false,
    val autoLockOnForceDismiss: Boolean = false,
    val intrusionAlertEnabled: Boolean = true,
    val updatedUtc: Long = 0L,
    val error: String? = null,
    val message: String? = null,
)

@Serializable
data class PrivacySecurityUpdateRequestDto(
    val autoLockOnForceDismiss: Boolean? = null,
    val intrusionAlertEnabled: Boolean? = null,
)

@Serializable
data class PrivacySecurityResultDto(
    val ok: Boolean,
    val settings: PrivacySecuritySettingsDto? = null,
    val error: String? = null,
    val message: String? = null,
)

@Serializable
data class AgentPowerRequestDto(
    val action: String,
)

@Serializable
data class AgentPowerResultDto(
    val ok: Boolean,
    val action: String,
    val error: String? = null,
    val message: String? = null,
)

// MARK: - Phase 2 (v2.4) Lite Console Wire Models

object LiteConsoleHeaders {
    const val CONSOLE_TOKEN = "X-RemoteDesk-Console-Token"
    const val DEVICE_KEY = "X-RemoteDesk-Device-Key"
    const val CHUNK_SHA256 = "X-RemoteDesk-Chunk-Sha256"
    const val THUMBNAIL_WIDTH = "X-RemoteDesk-Thumbnail-Width"
    const val THUMBNAIL_HEIGHT = "X-RemoteDesk-Thumbnail-Height"
    const val FILE_SIZE = "X-RemoteDesk-File-Size"
}

object LiteConsoleErrorCodes {
    const val BAD_REQUEST = "BAD_REQUEST"
    const val INVALID_REQUEST = "INVALID_REQUEST"
    const val INVALID_PATH = "INVALID_PATH"
    const val INVALID_CHUNK = "INVALID_CHUNK"
    const val CHUNK_CHECKSUM_MISMATCH = "CHUNK_CHECKSUM_MISMATCH"
    const val CHECKSUM_MISMATCH = "CHECKSUM_MISMATCH"
    const val CONSOLE_PIN_REQUIRED = "CONSOLE_PIN_REQUIRED"
    const val CONSOLE_TOKEN_INVALID = "CONSOLE_TOKEN_INVALID"
    const val INVALID_SECURITY_PIN = "INVALID_SECURITY_PIN"
    const val FEATURE_DISABLED = "FEATURE_DISABLED"
    const val PROTECTED_PROCESS = "PROTECTED_PROCESS"
    const val ACCESS_DENIED = "ACCESS_DENIED"
    const val NOT_FOUND = "NOT_FOUND"
    const val PATH_NOT_FOUND = "PATH_NOT_FOUND"
    const val FILE_NOT_FOUND = "FILE_NOT_FOUND"
    const val UPLOAD_NOT_FOUND = "UPLOAD_NOT_FOUND"
    const val UPLOAD_INCOMPLETE = "UPLOAD_INCOMPLETE"
    const val PROCESS_NOT_FOUND = "PROCESS_NOT_FOUND"
    const val PAYLOAD_TOO_LARGE = "PAYLOAD_TOO_LARGE"
    const val RANGE_NOT_SATISFIABLE = "RANGE_NOT_SATISFIABLE"
    const val THUMBNAIL_BLOCKED = "THUMBNAIL_BLOCKED"
    const val NOT_IMPLEMENTED = "NOT_IMPLEMENTED"
    const val TOO_MANY_SESSIONS = "TOO_MANY_SESSIONS"
}

object ThumbnailBlockedReasons {
    const val PRIVACY_ACTIVE = "privacy_active"
    const val DESKTOP_LOCKED = "desktop_locked"
    const val NO_USER_SESSION = "no_user_session"
    const val DISABLED = "disabled"
}

object TerminalMessageTypes {
    // Client -> Host
    const val INPUT = "input"
    const val RESIZE = "resize"
    const val SIGNAL = "signal"
    const val CLOSE = "close"

    // Host -> Client
    const val READY = "ready"
    const val OUTPUT = "output"
    const val EXIT = "exit"
    const val ERROR = "error"
}

@Serializable
data class AgentMetricsResponseDto(
    val ok: Boolean,
    val metrics: HardwareMetricsSnapshot? = null,
    val errorCode: String? = null,
    val error: String? = null,
    val message: String? = null,
)

@Serializable
data class AgentThumbnailBlockedDto(
    val ok: Boolean = false,
    val errorCode: String? = null,
    val error: String? = null,
    val blockedReason: String? = null,
    val message: String? = null,
)

sealed class ThumbnailResult {
    data class Success(
        val jpegBytes: ByteArray,
        val width: Int,
        val height: Int,
    ) : ThumbnailResult()

    data class Blocked(
        val reason: String,
        val message: String,
        val errorCode: String = LiteConsoleErrorCodes.THUMBNAIL_BLOCKED,
    ) : ThumbnailResult()

    data class Unsupported(
        val message: String,
    ) : ThumbnailResult()

    data class Error(
        val errorCode: String? = null,
        val message: String,
    ) : ThumbnailResult()
}

@Serializable
data class ConsoleAuthRequest(
    val securityPin: String? = null,
    val controllerDeviceKey: String,
    val controllerDeviceName: String? = null,
)

@Serializable
data class ConsoleAuthResponse(
    val ok: Boolean,
    val token: String? = null,
    val expiresAtUtc: Long = 0L,
    val pinRequired: Boolean = false,
    val errorCode: String? = null,
    val error: String? = null,
    val message: String? = null,
) {
    val effectiveErrorCode: String?
        get() = errorCode?.takeIf { it.isNotBlank() } ?: error?.takeIf { it.isNotBlank() }
}

@Serializable
data class RemoteFileLocation(
    val name: String,
    val path: String,
    val kind: String = "",
)

@Serializable
data class RemoteFileEntry(
    val name: String,
    val path: String,
    val isDirectory: Boolean = false,
    val sizeBytes: Long = 0L,
    val modifiedAtUtc: Long = 0L,
    val isHidden: Boolean = false,
)

@Serializable
data class RemoteFileListResponse(
    val ok: Boolean,
    val currentPath: String? = null,
    val parentPath: String? = null,
    val roots: List<RemoteFileLocation> = emptyList(),
    val quickLinks: List<RemoteFileLocation> = emptyList(),
    val entries: List<RemoteFileEntry> = emptyList(),
    val errorCode: String? = null,
    val error: String? = null,
    val message: String? = null,
) {
    val effectiveErrorCode: String?
        get() = errorCode?.takeIf { it.isNotBlank() } ?: error?.takeIf { it.isNotBlank() }
}

@Serializable
data class ChunkUploadInitRequest(
    val destinationDir: String? = null,
    val fileName: String,
    val totalBytes: Long,
    val sha256: String,
    val chunkSize: Int? = null,
    val overwrite: Boolean = false,
)

@Serializable
data class ChunkUploadInitResponse(
    val ok: Boolean,
    val uploadId: String? = null,
    val chunkSize: Int = 0,
    val totalChunks: Int = 0,
    val receivedChunkIndices: List<Int> = emptyList(),
    val alreadyExists: Boolean = false,
    val errorCode: String? = null,
    val error: String? = null,
    val message: String? = null,
) {
    val effectiveErrorCode: String?
        get() = errorCode?.takeIf { it.isNotBlank() } ?: error?.takeIf { it.isNotBlank() }
}

@Serializable
data class ChunkUploadChunkResponse(
    val ok: Boolean,
    val uploadId: String? = null,
    val index: Int = 0,
    val receivedBytes: Long = 0L,
    val errorCode: String? = null,
    val error: String? = null,
    val message: String? = null,
) {
    val effectiveErrorCode: String?
        get() = errorCode?.takeIf { it.isNotBlank() } ?: error?.takeIf { it.isNotBlank() }
}

@Serializable
data class ChunkUploadCommitRequest(
    val uploadId: String,
)

@Serializable
data class ChunkUploadCommitResponse(
    val ok: Boolean,
    val savedPath: String? = null,
    val fileName: String? = null,
    val sizeBytes: Long = 0L,
    val sha256: String? = null,
    val errorCode: String? = null,
    val error: String? = null,
    val message: String? = null,
) {
    val effectiveErrorCode: String?
        get() = errorCode?.takeIf { it.isNotBlank() } ?: error?.takeIf { it.isNotBlank() }
}

@Serializable
data class RemoteProcessInfo(
    val pid: Int,
    val name: String,
    val cpuPercent: Double = 0.0,
    val memoryMb: Double = 0.0,
    val userName: String? = null,
    val isProtected: Boolean = false,
    val gpuPercent: Double? = null,
    val gpuMemoryMb: Double? = null,
)

@Serializable
data class RemoteProcessListResponse(
    val ok: Boolean,
    val processes: List<RemoteProcessInfo> = emptyList(),
    val errorCode: String? = null,
    val error: String? = null,
    val message: String? = null,
) {
    val effectiveErrorCode: String?
        get() = errorCode?.takeIf { it.isNotBlank() } ?: error?.takeIf { it.isNotBlank() }
}

@Serializable
data class RemoteProcessKillRequest(
    val pid: Int,
    val force: Boolean = false,
)

@Serializable
data class RemoteProcessKillResponse(
    val ok: Boolean,
    val pid: Int = 0,
    val errorCode: String? = null,
    val error: String? = null,
    val message: String? = null,
) {
    val effectiveErrorCode: String?
        get() = errorCode?.takeIf { it.isNotBlank() } ?: error?.takeIf { it.isNotBlank() }
}

@Serializable
data class TerminalMessage(
    val type: String,
    val data: String? = null,
    val cols: Int? = null,
    val rows: Int? = null,
    val signal: String? = null,
    val shell: String? = null,
    val exitCode: Int? = null,
    val code: String? = null,
    val message: String? = null,
)
