package com.remotedesk.android.policies

import android.content.ContentResolver
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.OpenableColumns
import com.remotedesk.android.models.HardwareMetricsSnapshot
import com.remotedesk.android.models.RemoteProcessInfo
import com.remotedesk.android.models.ThumbnailBlockedReasons
import java.util.Locale
import java.util.UUID
import kotlin.math.round

enum class ProcessSortOrder(val label: String) {
    CPU("CPU"),
    GPU("GPU"),
    MEMORY("内存"),
    NAME("名称"),
}

data class SharedFileItem(
    val uriString: String,
    val displayName: String,
    val mimeType: String? = null,
    val sizeBytes: Long? = null,
)

data class ShareIntentPayload(
    val id: String = UUID.randomUUID().toString(),
    val files: List<SharedFileItem> = emptyList(),
    val sharedText: String? = null,
    val subject: String? = null,
) {
    val isEmpty: Boolean
        get() = files.isEmpty() && sharedText.isNullOrBlank()

    val hasFiles: Boolean
        get() = files.isNotEmpty()

    val hasTextOnly: Boolean
        get() = files.isEmpty() && !sharedText.isNullOrBlank()
}

/**
 * Cross-platform Phase 2 Lite Console security, chunk sizing, filename sanitization,
 * HTTP Range helpers, and Share Intent payload parsing.
 * Protected process whitelist mirrors C# `LiteConsolePolicy.cs` 1:1.
 */
object LiteConsolePolicy {
    // Host feature toggle defaults (terminal MUST default to false).
    const val DEFAULT_FILES_ENABLED: Boolean = true
    const val DEFAULT_PROCESSES_ENABLED: Boolean = true
    const val DEFAULT_TERMINAL_ENABLED: Boolean = false
    const val DEFAULT_LIVE_THUMBNAIL_ENABLED: Boolean = true

    // Thumbnail constraints.
    const val DEFAULT_THUMBNAIL_MAX_WIDTH: Int = 480
    const val MIN_THUMBNAIL_MAX_WIDTH: Int = 120
    const val MAX_THUMBNAIL_MAX_WIDTH: Int = 960
    const val DEFAULT_THUMBNAIL_QUALITY: Int = 65
    const val MIN_THUMBNAIL_QUALITY: Int = 25
    const val MAX_THUMBNAIL_QUALITY: Int = 90

    // Chunked file transfer constraints (4 MiB default).
    const val DEFAULT_CHUNK_SIZE_BYTES: Int = 4 * 1024 * 1024
    const val MIN_CHUNK_SIZE_BYTES: Int = 256 * 1024
    const val MAX_CHUNK_SIZE_BYTES: Int = 4 * 1024 * 1024
    const val MAX_CHUNKED_UPLOAD_BYTES: Long = 64L * 1024L * 1024L * 1024L

    // Terminal geometry constraints.
    const val DEFAULT_TERMINAL_COLS: Int = 120
    const val MIN_TERMINAL_COLS: Int = 20
    const val MAX_TERMINAL_COLS: Int = 400
    const val DEFAULT_TERMINAL_ROWS: Int = 32
    const val MIN_TERMINAL_ROWS: Int = 8
    const val MAX_TERMINAL_ROWS: Int = 120

    const val MAX_GPU_NAME_LENGTH: Int = 128
    const val MAX_FILE_NAME_LENGTH: Int = 180

    private val PROTECTED_PROCESS_NAMES: Set<String> = setOf(
        // RemoteDesk & core bundled engines (all platforms)
        "remotedesk",
        "remotedeskagent",
        "remotedesk.linux",
        "remotedesk.agent.linux",
        "remotedeskapp",
        "remotedesk-agent",
        "remotedesk-session-bridge",
        "easytier-core",
        "easytier-cli",
        "easytier",
        "sunshine",

        // Windows core system & security processes
        "system",
        "registry",
        "idle",
        "system idle process",
        "memory compression",
        "secure system",
        "smss",
        "csrss",
        "wininit",
        "winlogon",
        "services",
        "lsass",
        "lsaiso",
        "svchost",
        "dwm",
        "explorer",
        "fontdrvhost",
        "sihost",
        "ctfmon",
        "taskhostw",
        "runtimebroker",
        "dllhost",
        "conhost",
        "wudfhost",
        "audiodg",
        "spoolsv",
        "msmpeng",
        "securityhealthservice",
        "nissrv",
        "searchindexer",
        "wmiprvse",
        "logonui",
        "userinit",
        "lsm",

        // Linux core system & desktop session processes
        "systemd",
        "init",
        "kthreadd",
        "systemd-journald",
        "systemd-udevd",
        "systemd-logind",
        "systemd-resolved",
        "systemd-networkd",
        "dbus-daemon",
        "dbus-broker",
        "polkitd",
        "sshd",
        "login",
        "agetty",
        "getty",
        "gdm",
        "gdm3",
        "gdm-session-worker",
        "sddm",
        "lightdm",
        "xorg",
        "xwayland",
        "gnome-shell",
        "kwin_wayland",
        "kwin_x11",
        "plasmashell",
        "pipewire",
        "wireplumber",
        "pulseaudio",
        "networkmanager",
        "wpa_supplicant",
        "cron",
        "rsyslogd",
        "snapd",

        // macOS core system & UI processes
        "launchd",
        "kernel_task",
        "windowserver",
        "loginwindow",
        "syslogd",
        "configd",
        "coreaudiod",
        "coreservicesd",
        "distnoted",
        "fseventsd",
        "mds",
        "mds_stores",
        "notifyd",
        "opendirectoryd",
        "powerd",
        "securityd",
        "trustd",
        "usereventagent",
        "cfprefsd",
        "dock",
        "finder",
        "systemuiserver",
        "controlcenter",
        "bluetoothd",
        "airportd",
        "mdnsresponder",
    )

    private val WINDOWS_RESERVED_BASENAMES: Set<String> = setOf(
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    )

    private val INVALID_FILENAME_CHARS: Set<Char> = setOf('<', '>', ':', '"', '/', '\\', '|', '?', '*')

    fun normalizeProcessName(rawName: String?): String {
        if (rawName.isNullOrBlank()) return ""
        val trimmed = rawName.trim()
        val slashIdx = maxOf(trimmed.lastIndexOf('/'), trimmed.lastIndexOf('\\'))
        var leaf = if (slashIdx >= 0) trimmed.substring(slashIdx + 1) else trimmed
        leaf = leaf.trim()
        if (leaf.endsWith(".exe", ignoreCase = true)) {
            leaf = leaf.dropLast(4)
        }
        return leaf.lowercase(Locale.ROOT)
    }

    fun isProtectedPid(pid: Int, selfPid: Int? = null): Boolean {
        if (pid <= 4) return true
        if (selfPid != null && selfPid > 0 && pid == selfPid) return true
        return false
    }

    fun isProtectedProcess(processName: String?, pid: Int, selfPid: Int? = null): Boolean {
        if (isProtectedPid(pid, selfPid)) return true
        val normalized = normalizeProcessName(processName)
        if (normalized.isEmpty()) return false
        return normalized in PROTECTED_PROCESS_NAMES
    }

    fun sortProcesses(
        processes: List<RemoteProcessInfo>,
        sortOrder: ProcessSortOrder,
    ): List<RemoteProcessInfo> = when (sortOrder) {
        ProcessSortOrder.CPU -> processes.sortedWith(
            compareByDescending<RemoteProcessInfo> { it.cpuPercent.takeIf(Double::isFinite) ?: 0.0 }
                .thenByDescending { it.memoryMb.takeIf(Double::isFinite) ?: 0.0 }
                .thenByDescending { it.gpuPercent?.takeIf(Double::isFinite) ?: -1.0 }
                .thenByDescending { it.gpuMemoryMb?.takeIf(Double::isFinite) ?: -1.0 }
                .thenBy(String.CASE_INSENSITIVE_ORDER) { it.name }
                .thenBy { it.pid },
        )

        ProcessSortOrder.GPU -> processes.sortedWith(
            compareByDescending<RemoteProcessInfo> { it.gpuPercent?.takeIf(Double::isFinite) ?: -1.0 }
                .thenByDescending { it.gpuMemoryMb?.takeIf(Double::isFinite) ?: -1.0 }
                .thenByDescending { it.cpuPercent.takeIf(Double::isFinite) ?: 0.0 }
                .thenByDescending { it.memoryMb.takeIf(Double::isFinite) ?: 0.0 }
                .thenBy(String.CASE_INSENSITIVE_ORDER) { it.name }
                .thenBy { it.pid },
        )

        ProcessSortOrder.MEMORY -> processes.sortedWith(
            compareByDescending<RemoteProcessInfo> { it.memoryMb.takeIf(Double::isFinite) ?: 0.0 }
                .thenByDescending { it.cpuPercent.takeIf(Double::isFinite) ?: 0.0 }
                .thenByDescending { it.gpuPercent?.takeIf(Double::isFinite) ?: -1.0 }
                .thenByDescending { it.gpuMemoryMb?.takeIf(Double::isFinite) ?: -1.0 }
                .thenBy(String.CASE_INSENSITIVE_ORDER) { it.name }
                .thenBy { it.pid },
        )

        ProcessSortOrder.NAME -> processes.sortedWith(
            compareBy<RemoteProcessInfo, String>(String.CASE_INSENSITIVE_ORDER) { it.name }
                .thenBy { it.pid },
        )
    }

    fun formatProcessGpuMemory(gpuMemoryMb: Double?): String? {
        val memMb = gpuMemoryMb?.takeIf { it.isFinite() && it >= 0.0 } ?: return null
        return if (memMb >= 1024.0) {
            String.format(Locale.US, "%.1f GB", memMb / 1024.0)
        } else {
            String.format(Locale.US, "%.0f MB", memMb)
        }
    }

    fun formatProcessGpuUsage(gpuPercent: Double?, gpuMemoryMb: Double?): String? {
        val pct = gpuPercent?.takeIf { it.isFinite() && it >= 0.0 }?.coerceAtMost(100.0)
        val memMb = gpuMemoryMb?.takeIf { it.isFinite() && it >= 0.0 }
        return when {
            pct != null && memMb != null && memMb > 0.0 -> {
                val memText = formatProcessGpuMemory(memMb)!!
                String.format(Locale.US, "GPU %.1f%% · %s", pct, memText)
            }
            pct != null -> String.format(Locale.US, "GPU %.1f%%", pct)
            memMb != null -> "GPU ${formatProcessGpuMemory(memMb)}"
            else -> null
        }
    }

    fun sanitizeFileName(rawName: String?, fallback: String = "shared_file"): String {
        val safeFallback = fallback.ifBlank { "shared_file" }
        if (rawName.isNullOrBlank()) return safeFallback

        val trimmed = rawName.trim()
        val slashIdx = maxOf(trimmed.lastIndexOf('/'), trimmed.lastIndexOf('\\'))
        val leaf = if (slashIdx >= 0) trimmed.substring(slashIdx + 1) else trimmed

        val cleanedBuilder = StringBuilder(leaf.length)
        for (ch in leaf) {
            if (ch.code < 0x20 || ch.code == 0x7F) continue
            cleanedBuilder.append(if (ch in INVALID_FILENAME_CHARS) '_' else ch)
        }

        var cleaned = cleanedBuilder.toString().trim().trimEnd('.', ' ')
        if (cleaned.isEmpty() || cleaned == "." || cleaned == "..") {
            return safeFallback
        }

        val dotIdx = cleaned.lastIndexOf('.')
        val stem = if (dotIdx > 0) cleaned.substring(0, dotIdx) else cleaned
        val ext = if (dotIdx > 0) cleaned.substring(dotIdx) else ""
        if (stem.uppercase(Locale.ROOT) in WINDOWS_RESERVED_BASENAMES) {
            cleaned = "_$stem$ext"
        }

        if (cleaned.length > MAX_FILE_NAME_LENGTH) {
            val safeExt = if (ext.length <= 24) ext else ""
            val maxStemLen = (MAX_FILE_NAME_LENGTH - safeExt.length).coerceAtLeast(1)
            cleaned = cleaned.take(maxStemLen).trimEnd('.', ' ') + safeExt
        }

        return cleaned.ifBlank { safeFallback }
    }

    fun normalizeThumbnailMaxWidth(raw: Int?): Int =
        if (raw == null || raw <= 0) {
            DEFAULT_THUMBNAIL_MAX_WIDTH
        } else {
            raw.coerceIn(MIN_THUMBNAIL_MAX_WIDTH, MAX_THUMBNAIL_MAX_WIDTH)
        }

    fun normalizeThumbnailQuality(raw: Int?): Int =
        if (raw == null || raw <= 0) {
            DEFAULT_THUMBNAIL_QUALITY
        } else {
            raw.coerceIn(MIN_THUMBNAIL_QUALITY, MAX_THUMBNAIL_QUALITY)
        }

    fun normalizeChunkSize(raw: Int?): Int =
        if (raw == null || raw <= 0) {
            DEFAULT_CHUNK_SIZE_BYTES
        } else {
            raw.coerceIn(MIN_CHUNK_SIZE_BYTES, MAX_CHUNK_SIZE_BYTES)
        }

    fun calculateTotalChunks(totalBytes: Long, chunkSize: Int = DEFAULT_CHUNK_SIZE_BYTES): Int {
        if (totalBytes <= 0L) return 0
        val normalized = normalizeChunkSize(chunkSize).toLong()
        return ((totalBytes + normalized - 1L) / normalized).toInt()
    }

    fun calculateChunkOffsetAndLength(
        index: Int,
        totalBytes: Long,
        chunkSize: Int = DEFAULT_CHUNK_SIZE_BYTES,
    ): Pair<Long, Int> {
        val normalized = normalizeChunkSize(chunkSize).toLong()
        val offset = index.toLong() * normalized
        val remaining = (totalBytes - offset).coerceAtLeast(0L)
        val length = minOf(normalized, remaining).toInt()
        return offset to length
    }

    fun normalizeTerminalSize(cols: Int?, rows: Int?): Pair<Int, Int> {
        val c = if (cols == null || cols <= 0) DEFAULT_TERMINAL_COLS else cols.coerceIn(MIN_TERMINAL_COLS, MAX_TERMINAL_COLS)
        val r = if (rows == null || rows <= 0) DEFAULT_TERMINAL_ROWS else rows.coerceIn(MIN_TERMINAL_ROWS, MAX_TERMINAL_ROWS)
        return c to r
    }

    fun buildHttpRangeHeader(startByte: Long, endByte: Long? = null): String? {
        if (startByte < 0L) return null
        if (endByte != null) {
            if (endByte < startByte) return null
            return "bytes=$startByte-$endByte"
        }
        return "bytes=$startByte-"
    }

    fun parseContentRangeTotalBytes(contentRangeHeader: String?): Long? {
        if (contentRangeHeader.isNullOrBlank()) return null
        val slashIdx = contentRangeHeader.lastIndexOf('/')
        if (slashIdx < 0 || slashIdx == contentRangeHeader.lastIndex) return null
        val totalPart = contentRangeHeader.substring(slashIdx + 1).trim()
        if (totalPart == "*") return null
        return totalPart.toLongOrNull()?.takeIf { it >= 0L }
    }

    fun describeThumbnailBlockedReason(reason: String?, serverMessage: String?): String {
        if (!serverMessage.isNullOrBlank()) return serverMessage
        return when (reason?.trim()?.lowercase(Locale.ROOT)) {
            ThumbnailBlockedReasons.PRIVACY_ACTIVE -> "被控端当前处于防窥模式，已保护屏幕画面。"
            ThumbnailBlockedReasons.DESKTOP_LOCKED -> "被控端当前已锁屏，已拒绝截取实时缩略图。"
            ThumbnailBlockedReasons.NO_USER_SESSION -> "被控端当前无活跃桌面会话。"
            ThumbnailBlockedReasons.DISABLED -> "被控端已关闭实时桌面缩略图。"
            else -> "实时桌面缩略图暂不可用。"
        }
    }

    fun sanitizeHardwareMetrics(raw: HardwareMetricsSnapshot?): HardwareMetricsSnapshot? {
        if (raw == null) return null

        fun clampPct(v: Double?): Double? =
            if (v != null && v.isFinite()) round(v.coerceIn(0.0, 100.0) * 10.0) / 10.0 else null

        fun nonNeg(v: Long?): Long? =
            if (v != null && v >= 0L) v else null

        val temp = raw.gpuTempC?.takeIf { it.isFinite() }?.let {
            round(it.coerceIn(-50.0, 200.0) * 10.0) / 10.0
        }

        val gpuName = raw.gpuName
            ?.trim()
            ?.filter { !it.isISOControl() }
            ?.trim()
            ?.take(MAX_GPU_NAME_LENGTH)
            ?.ifEmpty { null }

        val sanitized = HardwareMetricsSnapshot(
            cpuPercent = clampPct(raw.cpuPercent),
            memoryUsedMb = nonNeg(raw.memoryUsedMb),
            memoryTotalMb = nonNeg(raw.memoryTotalMb),
            memoryPercent = clampPct(raw.memoryPercent),
            gpuPercent = clampPct(raw.gpuPercent),
            gpuMemoryUsedMb = nonNeg(raw.gpuMemoryUsedMb),
            gpuMemoryTotalMb = nonNeg(raw.gpuMemoryTotalMb),
            gpuTempC = temp,
            gpuName = gpuName,
            sampledAtUtc = nonNeg(raw.sampledAtUtc),
        )

        val hasAny = sanitized.cpuPercent != null ||
            sanitized.memoryUsedMb != null ||
            sanitized.memoryTotalMb != null ||
            sanitized.memoryPercent != null ||
            sanitized.gpuPercent != null ||
            sanitized.gpuMemoryUsedMb != null ||
            sanitized.gpuMemoryTotalMb != null ||
            sanitized.gpuTempC != null ||
            sanitized.gpuName != null ||
            sanitized.sampledAtUtc != null
        return if (hasAny) sanitized else null
    }

    fun formatByteSize(bytes: Long): String {
        val safe = bytes.coerceAtLeast(0L)
        return when {
            safe < 1024L -> "$safe B"
            safe < 1024L * 1024L -> String.format(Locale.US, "%.1f KB", safe / 1024.0)
            safe < 1024L * 1024L * 1024L -> String.format(Locale.US, "%.1f MB", safe / (1024.0 * 1024.0))
            else -> String.format(Locale.US, "%.2f GB", safe / (1024.0 * 1024.0 * 1024.0))
        }
    }

    fun inferFallbackFileName(uriString: String, mimeType: String?): String {
        val decodedSegment = uriString
            .substringBefore('?')
            .substringBefore('#')
            .substringAfterLast('/')
            .trim()
        if (decodedSegment.isNotEmpty() && decodedSegment.contains('.')) {
            return sanitizeFileName(decodedSegment)
        }
        val ext = when (mimeType?.lowercase(Locale.ROOT)) {
            "image/jpeg", "image/jpg" -> ".jpg"
            "image/png" -> ".png"
            "image/webp" -> ".webp"
            "image/heic" -> ".heic"
            "video/mp4" -> ".mp4"
            "video/quicktime" -> ".mov"
            "application/pdf" -> ".pdf"
            "text/plain" -> ".txt"
            "application/zip" -> ".zip"
            else -> ""
        }
        return sanitizeFileName("shared_file$ext")
    }

    /**
     * Pure-Kotlin Share Intent parser (JVM-testable without Robolectric).
     */
    fun parseSharePayload(
        action: String?,
        mimeType: String?,
        singleStreamUri: String?,
        multipleStreamUris: List<String>?,
        extraText: String?,
        extraSubject: String? = null,
        resolveMeta: (String) -> Pair<String?, Long?> = { null to null },
    ): ShareIntentPayload? {
        if (action != Intent.ACTION_SEND && action != Intent.ACTION_SEND_MULTIPLE) {
            return null
        }

        val rawUris = buildList {
            if (action == Intent.ACTION_SEND && !singleStreamUri.isNullOrBlank()) {
                add(singleStreamUri.trim())
            } else if (action == Intent.ACTION_SEND_MULTIPLE && !multipleStreamUris.isNullOrEmpty()) {
                multipleStreamUris.forEach { u ->
                    val trimmed = u.trim()
                    if (trimmed.isNotEmpty()) add(trimmed)
                }
            }
        }.distinct()

        val files = rawUris.mapIndexed { idx, uriStr ->
            val (queriedName, queriedSize) = try {
                resolveMeta(uriStr)
            } catch (_: Exception) {
                null to null
            }
            val fallbackName = if (rawUris.size > 1) {
                val base = inferFallbackFileName(uriStr, mimeType)
                val dot = base.lastIndexOf('.')
                if (dot > 0) "${base.substring(0, dot)}_${idx + 1}${base.substring(dot)}" else "${base}_${idx + 1}"
            } else {
                inferFallbackFileName(uriStr, mimeType)
            }
            val safeName = if (!queriedName.isNullOrBlank()) {
                sanitizeFileName(queriedName, fallback = fallbackName)
            } else {
                fallbackName
            }
            SharedFileItem(
                uriString = uriStr,
                displayName = safeName,
                mimeType = mimeType,
                sizeBytes = queriedSize?.takeIf { it >= 0L },
            )
        }

        val cleanText = extraText?.takeIf { it.isNotBlank() }
        val cleanSubject = extraSubject?.trim()?.takeIf { it.isNotEmpty() }

        val payload = ShareIntentPayload(
            files = files,
            sharedText = cleanText,
            subject = cleanSubject,
        )
        return if (payload.isEmpty) null else payload
    }

    /**
     * Extracts a [ShareIntentPayload] from an Android [Intent] (`ACTION_SEND` / `ACTION_SEND_MULTIPLE`).
     */
    fun extractSharePayloadFromIntent(
        intent: Intent?,
        contentResolver: ContentResolver,
    ): ShareIntentPayload? {
        if (intent == null) return null
        val action = intent.action ?: return null
        if (action != Intent.ACTION_SEND && action != Intent.ACTION_SEND_MULTIPLE) {
            return null
        }

        @Suppress("DEPRECATION")
        val singleUri: Uri? = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            intent.getParcelableExtra(Intent.EXTRA_STREAM, Uri::class.java)
        } else {
            intent.getParcelableExtra(Intent.EXTRA_STREAM)
        }

        @Suppress("DEPRECATION")
        val multiUris: List<Uri>? = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            intent.getParcelableArrayListExtra(Intent.EXTRA_STREAM, Uri::class.java)
        } else {
            intent.getParcelableArrayListExtra(Intent.EXTRA_STREAM)
        }

        // Also check ClipData if EXTRA_STREAM was omitted by some Android OEM share sheets
        val clipUris = mutableListOf<String>()
        if (singleUri == null && multiUris.isNullOrEmpty()) {
            val clip = intent.clipData
            if (clip != null) {
                for (i in 0 until clip.itemCount) {
                    clip.getItemAt(i)?.uri?.toString()?.let { clipUris.add(it) }
                }
            }
        }

        val resolvedSingle = singleUri?.toString() ?: clipUris.firstOrNull()
        val resolvedMultiple = when {
            !multiUris.isNullOrEmpty() -> multiUris.map { it.toString() }
            clipUris.isNotEmpty() -> clipUris
            else -> null
        }

        return parseSharePayload(
            action = action,
            mimeType = intent.type,
            singleStreamUri = resolvedSingle,
            multipleStreamUris = resolvedMultiple,
            extraText = intent.getStringExtra(Intent.EXTRA_TEXT),
            extraSubject = intent.getStringExtra(Intent.EXTRA_SUBJECT),
            resolveMeta = { uriStr ->
                queryUriMetadata(contentResolver, Uri.parse(uriStr))
            },
        )
    }

    fun queryUriMetadata(contentResolver: ContentResolver, uri: Uri): Pair<String?, Long?> {
        var displayName: String? = null
        var sizeBytes: Long? = null
        try {
            contentResolver.query(
                uri,
                arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE),
                null,
                null,
                null,
            )?.use { cursor ->
                if (cursor.moveToFirst()) {
                    val nameIdx = cursor.getColumnIndex(OpenableColumns.DISPLAY_NAME)
                    if (nameIdx >= 0 && !cursor.isNull(nameIdx)) {
                        displayName = cursor.getString(nameIdx)
                    }
                    val sizeIdx = cursor.getColumnIndex(OpenableColumns.SIZE)
                    if (sizeIdx >= 0 && !cursor.isNull(sizeIdx)) {
                        val s = cursor.getLong(sizeIdx)
                        if (s >= 0L) sizeBytes = s
                    }
                }
            }
        } catch (_: Exception) {
        }
        return displayName to sizeBytes
    }
}
