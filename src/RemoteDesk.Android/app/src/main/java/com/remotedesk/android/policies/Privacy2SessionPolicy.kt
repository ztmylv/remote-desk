package com.remotedesk.android.policies

import com.remotedesk.android.models.AgentEventEnvelopeDto
import com.remotedesk.android.models.AgentEventTypes
import com.remotedesk.android.models.PrivacyBackgroundConstants
import com.remotedesk.android.models.PrivacyIntrusionInputKinds
import com.remotedesk.android.models.PrivacyThemeIds
import java.util.UUID

enum class PrivacyAlertSeverity {
    WARNING,
    CRITICAL,
}

data class PrivacyIntrusionAlert(
    val id: String = UUID.randomUUID().toString(),
    val sequence: Long,
    val eventType: String,
    val inputKind: String,
    val severity: PrivacyAlertSeverity,
    val title: String,
    val detail: String,
    val autoLocked: Boolean,
    val occurredAtUtc: Long,
)

data class PrivacyEventEvaluation(
    val accepted: Boolean,
    val alert: PrivacyIntrusionAlert? = null,
    val syncedPrivacyEnabled: Boolean? = null,
    val dropReason: String? = null,
)

/**
 * Guards SSE privacy events against cross-session, cross-device, stale-generation,
 * and duplicate-sequence crosstalk.
 */
class PrivacyEventSessionGuard(
    private val expectedDeviceKey: String? = null,
) {
    private var activeGeneration: Int = 0
    private var lastProcessedSequence: Long = 0L

    fun onSessionGenerationStarted(generation: Int) {
        activeGeneration = generation
        lastProcessedSequence = 0L
    }

    fun evaluate(
        eventGeneration: Int,
        isSessionClosing: Boolean,
        hasActiveSession: Boolean,
        envelope: AgentEventEnvelopeDto,
    ): PrivacyEventEvaluation {
        if (isSessionClosing) {
            return PrivacyEventEvaluation(accepted = false, dropReason = "session_closing")
        }
        if (!hasActiveSession) {
            return PrivacyEventEvaluation(accepted = false, dropReason = "no_active_session")
        }
        if (eventGeneration != activeGeneration) {
            return PrivacyEventEvaluation(accepted = false, dropReason = "stale_generation")
        }

        val expectedKey = expectedDeviceKey?.trim().orEmpty()
        val incomingKey = envelope.deviceKey?.trim().orEmpty()
        if (expectedKey.isNotEmpty() && incomingKey.isNotEmpty() && !expectedKey.equals(incomingKey, ignoreCase = true)) {
            return PrivacyEventEvaluation(accepted = false, dropReason = "device_key_mismatch")
        }

        if (envelope.sequence > 0L && envelope.sequence <= lastProcessedSequence) {
            return PrivacyEventEvaluation(accepted = false, dropReason = "duplicate_sequence")
        }
        if (envelope.sequence > 0L) {
            lastProcessedSequence = envelope.sequence
        }

        val intrusion = envelope.intrusion
        val effectiveType = envelope.eventType.trim().ifEmpty { intrusion?.eventType?.trim().orEmpty() }
        val inputKind = intrusion?.inputKind?.trim().orEmpty()
        val autoLocked = intrusion?.autoLocked == true
        val occurredAt = intrusion?.occurredAtUtc?.takeIf { it > 0L } ?: envelope.occurredAtUtc
        val hostMessage = intrusion?.message?.trim()?.takeIf { it.isNotEmpty() }

        return when (effectiveType) {
            AgentEventTypes.PHYSICAL_INPUT_DETECTED -> {
                val inputLabel = formatInputKindLabel(inputKind)
                val alert = PrivacyIntrusionAlert(
                    sequence = envelope.sequence,
                    eventType = effectiveType,
                    inputKind = inputKind,
                    severity = PrivacyAlertSeverity.WARNING,
                    title = "检测到被控端物理${inputLabel}触碰",
                    detail = hostMessage ?: "防窥期间检测到被控电脑本地物理输入操作，请注意周边环境。",
                    autoLocked = autoLocked,
                    occurredAtUtc = occurredAt,
                )
                PrivacyEventEvaluation(
                    accepted = true,
                    alert = alert,
                    syncedPrivacyEnabled = intrusion?.privacyEnabled,
                )
            }

            AgentEventTypes.PRIVACY_FORCE_DISMISSED -> {
                val title = if (autoLocked) {
                    "防窥已被本地强行解除（电脑已自动锁屏）"
                } else {
                    "防窥已被本地强行解除！"
                }
                val alert = PrivacyIntrusionAlert(
                    sequence = envelope.sequence,
                    eventType = effectiveType,
                    inputKind = inputKind.ifEmpty { PrivacyIntrusionInputKinds.HOTKEY },
                    severity = PrivacyAlertSeverity.CRITICAL,
                    title = title,
                    detail = hostMessage ?: "被控端触发了 Ctrl+Alt+End 紧急解除，防窥遮罩已自动同步为关闭。",
                    autoLocked = autoLocked,
                    occurredAtUtc = occurredAt,
                )
                PrivacyEventEvaluation(
                    accepted = true,
                    alert = alert,
                    syncedPrivacyEnabled = false,
                )
            }

            else -> PrivacyEventEvaluation(accepted = false, dropReason = "unhandled_event_type")
        }
    }

    companion object {
        fun formatInputKindLabel(inputKind: String): String = when (inputKind.trim().lowercase()) {
            PrivacyIntrusionInputKinds.MOUSE -> "鼠标"
            PrivacyIntrusionInputKinds.KEYBOARD -> "键盘"
            PrivacyIntrusionInputKinds.HOTKEY -> "快捷键"
            else -> "键鼠"
        }
    }
}

data class PrivacyThemeOption(
    val themeId: String,
    val displayName: String,
    val shortDesc: String,
    val defaultTitlePlaceholder: String,
    val defaultSubtitlePlaceholder: String,
    val subModes: List<Pair<String, String>>,
)

object Privacy2ThemeCatalog {
    val themes: List<PrivacyThemeOption> = listOf(
        PrivacyThemeOption(
            themeId = PrivacyThemeIds.CLOCK_BADGE,
            displayName = "极简时钟铭牌",
            shortDesc = "1 Hz 大时钟与电子状态铭牌",
            defaultTitlePlaceholder = "远程计算运行中，请勿断电",
            defaultSubtitlePlaceholder = "离开座位中 · 如需联系请发消息",
            subModes = listOf(
                PrivacyThemeIds.CLOCK_SUB_MODE_24H to "24 小时制",
                PrivacyThemeIds.CLOCK_SUB_MODE_12H to "12 小时制",
            ),
        ),
        PrivacyThemeOption(
            themeId = PrivacyThemeIds.SYSTEM_UPDATE,
            displayName = "柔和系统更新",
            shortDesc = "仿 Windows / macOS 更新进度提示",
            defaultTitlePlaceholder = "正在配置系统更新",
            defaultSubtitlePlaceholder = "请勿关闭电脑，这可能需要几分钟",
            subModes = listOf(
                PrivacyThemeIds.SYSTEM_UPDATE_SUB_MODE_AUTO to "自动匹配 OS",
                PrivacyThemeIds.SYSTEM_UPDATE_SUB_MODE_WINDOWS to "Windows 风格",
                PrivacyThemeIds.SYSTEM_UPDATE_SUB_MODE_MACOS to "macOS 风格",
            ),
        ),
        PrivacyThemeOption(
            themeId = PrivacyThemeIds.GEEK_TERMINAL,
            displayName = "极客终端 / 数字雨",
            shortDesc = "低帧率矢量编译日志流或低亮数字雨",
            defaultTitlePlaceholder = "正在执行构建与训练任务",
            defaultSubtitlePlaceholder = "请勿中断当前终端会话",
            subModes = listOf(
                PrivacyThemeIds.GEEK_SUB_MODE_BUILD_LOG to "编译日志流",
                PrivacyThemeIds.GEEK_SUB_MODE_MATRIX_RAIN to "低亮数字雨",
            ),
        ),
        PrivacyThemeOption(
            themeId = PrivacyThemeIds.POMODORO_BOARD,
            displayName = "专注番茄钟",
            shortDesc = "倒计时圆环与状态标签，支持热调时长",
            defaultTitlePlaceholder = "专注番茄钟",
            defaultSubtitlePlaceholder = "深度工作中，预计很快回来",
            subModes = listOf(
                PrivacyThemeIds.POMODORO_SUB_MODE_FOCUS to "专注中",
                PrivacyThemeIds.POMODORO_SUB_MODE_AWAY to "外出中",
                PrivacyThemeIds.POMODORO_SUB_MODE_MEETING to "会议中",
            ),
        ),
    )

    val countdownPresets: List<Int> = listOf(15, 25, 45, 60)

    fun findTheme(themeId: String?): PrivacyThemeOption {
        val normalized = PrivacyThemeIds.normalizeThemeIdOrDefault(themeId)
        return themes.first { it.themeId == normalized }
    }

    fun clampCountdownMinutes(minutes: Int): Int =
        minutes.coerceIn(
            PrivacyBackgroundConstants.MIN_COUNTDOWN_MINUTES,
            PrivacyBackgroundConstants.MAX_COUNTDOWN_MINUTES,
        )

    fun sanitizeTitle(raw: String): String =
        raw.replace(Regex("[\\p{Cntrl}]+"), " ").trim().take(PrivacyBackgroundConstants.MAX_TITLE_LENGTH)

    fun sanitizeSubtitle(raw: String): String =
        raw.replace(Regex("[\\p{Cntrl}]+"), " ").trim().take(PrivacyBackgroundConstants.MAX_SUBTITLE_LENGTH)
}
