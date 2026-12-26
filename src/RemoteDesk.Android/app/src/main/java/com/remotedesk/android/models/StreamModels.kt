package com.remotedesk.android.models

import com.remotedesk.android.policies.StreamViewportMapper
import kotlinx.serialization.Serializable

@Serializable
enum class StreamQualityPreset(val wireValue: String) {
    Ultra120("Ultra120"),
    High2K("High2K"),
    Saver("Saver"),
    Custom("Custom"),
}

@Serializable
enum class VideoCodecPreference(val wireValue: String) {
    Auto("Auto"),
    H265("H265"),
    H264("H264"),
    Av1("Av1"),
}

@Serializable
enum class ControlInputMode {
    OfficeFreePointer,
    GameRelativeLock,
}

@Serializable
data class StreamOptions(
    val preset: StreamQualityPreset,
    val width: Int,
    val height: Int,
    val fps: Int,
    val bitrateMbps: Int,
    val codec: VideoCodecPreference,
    val hardwareDecoding: Boolean,
    val fullColorRange: Boolean = true,
    val enable10Bit: Boolean = false,
    val enableYuv444: Boolean = false,
    val sharpeningPercent: Int = DEFAULT_SHARPENING_PERCENT,
) {
    val resolutionArgument: String get() = "${width}x${height}"
    val bitrateKbps: Int get() = bitrateMbps * 1000

    val codecArgument: String
        get() = when (codec) {
            VideoCodecPreference.Auto -> "auto"
            VideoCodecPreference.H264 -> "H.264"
            VideoCodecPreference.H265 -> "HEVC"
            VideoCodecPreference.Av1 -> "AV1"
        }

    val decoderArgument: String
        get() = if (hardwareDecoding) "hardware" else "software"

    fun validate(): StreamOptions {
        if (width < MIN_WIDTH || width > MAX_WIDTH) {
            throw RemoteDeskException.OutOfRange("分辨率宽度必须在 $MIN_WIDTH 到 $MAX_WIDTH 之间。")
        }
        if (height < MIN_HEIGHT || height > MAX_HEIGHT) {
            throw RemoteDeskException.OutOfRange("分辨率高度必须在 $MIN_HEIGHT 到 $MAX_HEIGHT 之间。")
        }
        if (fps < MIN_FPS || fps > MAX_FPS) {
            throw RemoteDeskException.OutOfRange("帧率必须在 $MIN_FPS 到 $MAX_FPS FPS 之间。")
        }
        if (bitrateMbps < MIN_BITRATE_MBPS || bitrateMbps > MAX_BITRATE_MBPS) {
            throw RemoteDeskException.OutOfRange("码率必须在 $MIN_BITRATE_MBPS 到 $MAX_BITRATE_MBPS Mbps 之间。")
        }
        if (sharpeningPercent < MIN_SHARPENING_PERCENT || sharpeningPercent > MAX_SHARPENING_PERCENT) {
            throw RemoteDeskException.OutOfRange("锐化强度必须在 $MIN_SHARPENING_PERCENT 到 $MAX_SHARPENING_PERCENT 之间。")
        }
        return this
    }

    companion object {
        const val MIN_WIDTH = 640
        const val MAX_WIDTH = 7680
        const val MIN_HEIGHT = 480
        const val MAX_HEIGHT = 4320
        const val MIN_FPS = 30
        const val MAX_FPS = 240
        const val MIN_BITRATE_MBPS = 2
        const val MAX_BITRATE_MBPS = 150
        const val MIN_SHARPENING_PERCENT = 0
        const val MAX_SHARPENING_PERCENT = 100
        const val DEFAULT_SHARPENING_PERCENT = 30

        fun fromPreset(preset: StreamQualityPreset): StreamOptions = when (preset) {
            StreamQualityPreset.Ultra120 -> StreamOptions(
                preset = StreamQualityPreset.Ultra120,
                width = 1920,
                height = 1080,
                fps = 120,
                bitrateMbps = 45,
                codec = VideoCodecPreference.H265,
                hardwareDecoding = true,
                fullColorRange = true,
                enable10Bit = false,
                enableYuv444 = false,
                sharpeningPercent = DEFAULT_SHARPENING_PERCENT,
            )
            StreamQualityPreset.High2K -> StreamOptions(
                preset = StreamQualityPreset.High2K,
                width = 2560,
                height = 1440,
                fps = 60,
                bitrateMbps = 35,
                codec = VideoCodecPreference.H265,
                hardwareDecoding = true,
                fullColorRange = true,
                enable10Bit = false,
                enableYuv444 = false,
                sharpeningPercent = DEFAULT_SHARPENING_PERCENT,
            )
            StreamQualityPreset.Saver -> StreamOptions(
                preset = StreamQualityPreset.Saver,
                width = 1920,
                height = 1080,
                fps = 60,
                bitrateMbps = 12,
                codec = VideoCodecPreference.H264,
                hardwareDecoding = true,
                fullColorRange = true,
                enable10Bit = false,
                enableYuv444 = false,
                sharpeningPercent = 20,
            )
            StreamQualityPreset.Custom -> StreamOptions(
                preset = StreamQualityPreset.Custom,
                width = 2560,
                height = 1440,
                fps = 60,
                bitrateMbps = 35,
                codec = VideoCodecPreference.H265,
                hardwareDecoding = true,
                fullColorRange = true,
                enable10Bit = false,
                enableYuv444 = false,
                sharpeningPercent = DEFAULT_SHARPENING_PERCENT,
            )
        }

        fun create(
            preset: StreamQualityPreset,
            width: Int,
            height: Int,
            fps: Int,
            bitrateMbps: Int,
            codec: VideoCodecPreference,
            hardwareDecoding: Boolean,
            fullColorRange: Boolean = true,
            enable10Bit: Boolean = false,
            enableYuv444: Boolean = false,
            sharpeningPercent: Int = DEFAULT_SHARPENING_PERCENT,
        ): StreamOptions = StreamOptions(
            preset = preset,
            width = width,
            height = height,
            fps = fps,
            bitrateMbps = bitrateMbps,
            codec = codec,
            hardwareDecoding = hardwareDecoding,
            fullColorRange = fullColorRange,
            enable10Bit = enable10Bit,
            enableYuv444 = enableYuv444,
            sharpeningPercent = sharpeningPercent,
        ).validate()

        fun normalize(options: StreamOptions?): StreamOptions {
            if (options == null) return fromPreset(StreamQualityPreset.High2K)
            return StreamOptions(
                preset = options.preset,
                width = options.width.coerceIn(MIN_WIDTH, MAX_WIDTH),
                height = options.height.coerceIn(MIN_HEIGHT, MAX_HEIGHT),
                fps = options.fps.coerceIn(MIN_FPS, MAX_FPS),
                bitrateMbps = options.bitrateMbps.coerceIn(MIN_BITRATE_MBPS, MAX_BITRATE_MBPS),
                codec = options.codec,
                hardwareDecoding = options.hardwareDecoding,
                fullColorRange = options.fullColorRange,
                enable10Bit = options.enable10Bit,
                enableYuv444 = options.enableYuv444,
                sharpeningPercent = options.sharpeningPercent.coerceIn(MIN_SHARPENING_PERCENT, MAX_SHARPENING_PERCENT),
            )
        }
    }
}

@Serializable
data class StreamMetrics(
    val receivedFps: Double = 0.0,
    val renderedFps: Double = 0.0,
    val decodeTimeMs: Double = 0.0,
    val rttMs: Int = 0,
    val rttVarianceMs: Int = 0,
    val bitrateKbps: Int = 0,
    val droppedFrames: Int = 0,
    val videoWidth: Int = 0,
    val videoHeight: Int = 0,
    val activeCodec: Int = StreamViewportMapper.NATIVE_PREF_CODEC_H264,
    val hwAccelerated: Boolean = false,
    val activeBitDepth: Int = 8,
    val activeChroma444: Boolean = false,
    val activeFullRange: Boolean = false,
    val activeHdr: Boolean = false,
) {
    val codecDisplayName: String
        get() = when (activeCodec) {
            StreamViewportMapper.NATIVE_PREF_CODEC_AV1 -> "AV1"
            StreamViewportMapper.NATIVE_PREF_CODEC_HEVC -> "HEVC"
            else -> "H.264"
        }

    val qualitySummaryTag: String
        get() {
            val depth = if (activeBitDepth == 10) "10bit" else "8bit"
            val chroma = if (activeChroma444) "4:4:4" else "4:2:0"
            val range = if (activeFullRange) "Full" else "Limited"
            val hdr = if (activeHdr) " · HDR" else ""
            val render = if (hwAccelerated) "HW" else "SW"
            return "$depth $chroma $range$hdr · $render"
        }
}

sealed class RemoteSessionState {
    data object Idle : RemoteSessionState()
    data class Connecting(val stage: String) : RemoteSessionState()
    data object Connected : RemoteSessionState()
    data object PoorConnection : RemoteSessionState()
    data class Reconnecting(val reason: String) : RemoteSessionState()
    data class Disconnected(val errorCode: Int, val message: String) : RemoteSessionState()
    data class Failed(val message: String) : RemoteSessionState()
}

object RecorderConstants {
    const val EVENT_REPLAY_SAVED: Int = 1
    const val EVENT_RECORDING_STOPPED: Int = 2
    const val EVENT_SCREENSHOT_SAVED: Int = 3
    const val EVENT_ERROR: Int = 4

    const val OK: Int = 0
    const val ERR_INVALID_ARG: Int = -1
    const val ERR_NOT_STREAMING: Int = -2
    const val ERR_NO_KEYFRAME: Int = -3
    const val ERR_ALREADY_RECORDING: Int = -4
    const val ERR_NOT_RECORDING: Int = -5
    const val ERR_NO_FRAME: Int = -6
    const val ERR_IO: Int = -7
    const val ERR_CODEC: Int = -8
    const val ERR_BUSY: Int = -9

    const val STATUS_FIELD_COUNT: Int = 9

    fun describeError(errorCode: Int, detail: String? = null): String {
        val cleanDetail = detail?.trim().orEmpty()
        return when (errorCode) {
            OK -> "操作完成"
            ERR_INVALID_ARG -> "参数或导出路径无效。"
            ERR_NOT_STREAMING -> "当前未处于活动串流或回放缓冲未开启。"
            ERR_NO_KEYFRAME -> "尚未缓冲到关键帧，请稍候 1–2 秒后重试。"
            ERR_ALREADY_RECORDING -> "当前正在录制中。"
            ERR_NOT_RECORDING -> "当前没有正在进行的录制。"
            ERR_NO_FRAME -> "尚未获取到可截取的视频画面。"
            ERR_IO -> if (cleanDetail.isNotEmpty()) "写入媒体文件失败：$cleanDetail" else "写入媒体文件失败，请检查存储空间。"
            ERR_CODEC -> if (cleanDetail.isNotEmpty()) "媒体编码/封装失败：$cleanDetail" else "媒体编码/封装失败。"
            ERR_BUSY -> "已有导出任务正在执行，请稍后再试。"
            else -> if (cleanDetail.isNotEmpty()) cleanDetail else "录制引擎返回错误（$errorCode）。"
        }
    }
}

object ReplaySettingsPolicy {
    const val DEFAULT_ENABLED: Boolean = false
    const val DEFAULT_DURATION_SECONDS: Int = 60
    const val DEFAULT_MAX_MEMORY_MB: Int = 384
    const val MIN_MAX_MEMORY_MB: Int = 64
    const val MAX_MAX_MEMORY_MB: Int = 1024

    val SUPPORTED_DURATIONS: List<Int> = listOf(30, 60, 120)
    val MEMORY_LIMIT_CHOICES_MB: List<Int> = listOf(128, 256, 384, 512)

    fun normalizeDurationSeconds(raw: Int?): Int {
        if (raw == null || raw <= 0) return DEFAULT_DURATION_SECONDS
        if (raw in SUPPORTED_DURATIONS) return raw
        return when {
            raw <= 45 -> 30
            raw <= 90 -> 60
            else -> 120
        }
    }

    fun normalizeMaxMemoryMb(raw: Int?): Int {
        if (raw == null || raw <= 0) return DEFAULT_MAX_MEMORY_MB
        return raw.coerceIn(MIN_MAX_MEMORY_MB, MAX_MAX_MEMORY_MB)
    }

    fun formatDurationLabel(seconds: Int): String = "${normalizeDurationSeconds(seconds)}s"
}

data class RecorderEvent(
    val eventType: Int,
    val errorCode: Int,
    val outputPath: String,
    val message: String,
    val durationMs: Long,
    val fileSizeBytes: Long,
) {
    val isSuccess: Boolean get() = errorCode == RecorderConstants.OK
}

data class RecorderStatus(
    val replayEnabled: Boolean = false,
    val replayDurationSec: Int = ReplaySettingsPolicy.DEFAULT_DURATION_SECONDS,
    val replayMaxMemoryMb: Int = ReplaySettingsPolicy.DEFAULT_MAX_MEMORY_MB,
    val isRecording: Boolean = false,
    val isExporting: Boolean = false,
    val replayBufferedMs: Long = 0L,
    val replayMemoryBytes: Long = 0L,
    val recordingDurationMs: Long = 0L,
    val recordingBytes: Long = 0L,
) {
    companion object {
        fun fromNativeFields(fields: LongArray): RecorderStatus? {
            if (fields.size < RecorderConstants.STATUS_FIELD_COUNT) return null
            return RecorderStatus(
                replayEnabled = fields[0] != 0L,
                replayDurationSec = ReplaySettingsPolicy.normalizeDurationSeconds(fields[1].toInt()),
                replayMaxMemoryMb = ReplaySettingsPolicy.normalizeMaxMemoryMb(fields[2].toInt()),
                isRecording = fields[3] != 0L,
                isExporting = fields[4] != 0L,
                replayBufferedMs = fields[5].coerceAtLeast(0L),
                replayMemoryBytes = fields[6].coerceAtLeast(0L),
                recordingDurationMs = fields[7].coerceAtLeast(0L),
                recordingBytes = fields[8].coerceAtLeast(0L),
            )
        }
    }
}
