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
