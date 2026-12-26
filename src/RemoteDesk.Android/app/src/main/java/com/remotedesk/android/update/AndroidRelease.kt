package com.remotedesk.android.update

import com.remotedesk.android.security.CryptoHexHelpers
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.boolean
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.long
import java.time.Instant
import java.time.OffsetDateTime
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

internal const val REPOSITORY = "ztmylv/remote-desk"
internal const val MAX_APK_BYTES = 256L * 1024 * 1024

internal data class AndroidRelease(
    val version: String,
    val code: Long,
    val notes: String,
    val bytes: Long,
    val publishedAt: String? = null,
    val htmlUrl: String = defaultReleasePageUrl(version),
) {
    val filename = "RemoteDesk-$version-android-arm64-preview.apk"
    val url = "https://github.com/$REPOSITORY/releases/download/v$version/$filename"

    val formattedPublishedDate: String?
        get() = formatPublishedDate(publishedAt)

    val formattedSize: String
        get() = formatFileSize(bytes)

    fun checksum(text: String): String {
        val fields = text.trim().split(Regex("[ \\t]+"))
        val digest = fields.first().lowercase()
        require(fields.size == 2 && fields[1].removePrefix("*") == filename &&
            CryptoHexHelpers.isLowerHex(digest, 64)) { "更新包的 SHA-256 文件无效。" }
        return digest
    }

    fun verifyPackage(
        expectedPackage: String,
        installedCode: Long,
        packageName: String,
        versionName: String?,
        versionCode: Long,
        installedSigners: Set<String>,
        apkSigners: Set<String>,
    ) {
        require(packageName == expectedPackage) { "更新包的应用包名不匹配。" }
        require(versionCode == code && versionName == version && versionCode > installedCode) {
            "更新包版本不匹配或不是新版本。"
        }
        require(installedSigners.isNotEmpty() && installedSigners == apkSigners) {
            "签名与当前应用不一致，已停止安装。请保留当前应用及本地数据。"
        }
    }

    companion object {
        // Match resolveAppVersionCode in app/build.gradle.kts. Accept stable tags only.
        private val tagPattern = Regex("v([1-9][0-9]{0,4})\\.(0|[1-9][0-9]?)\\.(0|[1-9][0-9]?)")
        private val datePrefixPattern = Regex("^(\\d{4}-\\d{2}-\\d{2}).*")
        private val localDateFormatter = DateTimeFormatter.ofPattern("yyyy-MM-dd", Locale.US)

        fun defaultReleasePageUrl(version: String): String =
            "https://github.com/$REPOSITORY/releases/tag/v$version"

        fun resolveTrustedReleasePageUrl(rawUrl: String?, version: String): String {
            val fallback = defaultReleasePageUrl(version)
            val candidate = rawUrl?.trim().orEmpty()
            if (candidate.isEmpty() || candidate.any { it.isWhitespace() || it.isISOControl() }) {
                return fallback
            }
            val trustedPrefix = "https://github.com/$REPOSITORY/"
            return if (candidate.startsWith(trustedPrefix)) candidate else fallback
        }

        fun formatPublishedDate(rawIso: String?, zoneId: ZoneId = ZoneId.systemDefault()): String? {
            val trimmed = rawIso?.trim()?.takeUnless { it.isEmpty() || it.equals("null", ignoreCase = true) }
                ?: return null
            val instant = runCatching { Instant.parse(trimmed) }.getOrNull()
                ?: runCatching { OffsetDateTime.parse(trimmed).toInstant() }.getOrNull()
            if (instant != null) {
                return localDateFormatter.format(instant.atZone(zoneId))
            }
            return datePrefixPattern.matchEntire(trimmed)?.groupValues?.get(1)
        }

        fun formatFileSize(bytes: Long): String {
            if (bytes <= 0L) return "未知大小"
            val mb = bytes / 1048576.0
            if (mb >= 1.0) {
                return String.format(Locale.US, "%.1f MB", mb)
            }
            val kb = (bytes / 1024.0).coerceAtLeast(1.0)
            return String.format(Locale.US, "%.0f KB", kb)
        }

        fun parseLatest(raw: String, currentCode: Long): AndroidRelease? {
            val root = Json.parseToJsonElement(raw).jsonObject
            require(!root.getValue("draft").jsonPrimitive.boolean && !root.getValue("prerelease").jsonPrimitive.boolean)
            val tag = root.getValue("tag_name").jsonPrimitive.content
            val parts = requireNotNull(tagPattern.matchEntire(tag)).destructured
            val (major, minor, patch) = parts
            val code = major.toLong() * 10000 + minor.toLong() * 100 + patch.toLong()
            if (code <= currentCode) return null
            val version = tag.drop(1)
            val assets = root.getValue("assets").jsonArray.map { it.jsonObject }
            val publishedAt = (
                root["published_at"]?.jsonPrimitive?.content
                    ?: root["created_at"]?.jsonPrimitive?.content
                )?.takeUnless { it.isBlank() || it == "null" }?.trim()
            val htmlUrl = resolveTrustedReleasePageUrl(
                root["html_url"]?.jsonPrimitive?.content?.takeUnless { it == "null" },
                version,
            )
            val release = AndroidRelease(
                version = version,
                code = code,
                notes = root["body"]?.jsonPrimitive?.content?.takeUnless { it == "null" }?.trim()?.take(5000).orEmpty(),
                bytes = 0,
                publishedAt = publishedAt,
                htmlUrl = htmlUrl,
            )
            fun size(name: String): Long {
                val asset = assets.singleOrNull { it["name"]?.jsonPrimitive?.content == name }
                require(asset?.get("state")?.jsonPrimitive?.content == "uploaded") {
                    "新版 Android 安装包尚未发布完整，请稍后再试。"
                }
                return asset!!.getValue("size").jsonPrimitive.long
            }
            val bytes = size(release.filename)
            require(bytes in 1..MAX_APK_BYTES && size(release.filename + ".sha256") in 1..4096)
            return release.copy(bytes = bytes)
        }
    }
}
