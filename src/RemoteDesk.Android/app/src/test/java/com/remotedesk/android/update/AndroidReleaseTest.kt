package com.remotedesk.android.update

import com.remotedesk.android.security.CryptoHexHelpers
import org.junit.Assert.*
import org.junit.Test
import java.io.ByteArrayOutputStream
import java.time.ZoneOffset

class AndroidReleaseTest {
    private val name = "RemoteDesk-2.2.10-android-arm64-preview.apk"
    private val metadata = """{
        "tag_name":"v2.2.10", "body":"改进连接", "draft":false, "prerelease":false,
        "assets":[
            {"name":"Desktop.zip", "state":"uploaded","size":55},
            {"name":"$name","size":12,"state":"uploaded","browser_download_url":"http://other.test/file.apk"},
            {"name":"$name.sha256","state":"uploaded","size":109}
        ]
    }"""
    private val release = AndroidRelease.parseLatest(metadata, 20209)!!

    @Test fun comparesNumericVersionsAndConstructsTrustedUrl() {
        assertEquals(20210L, release.code)
        assertEquals(12L, release.bytes)
        assertEquals("改进连接", release.notes)
        assertEquals("https://github.com/ztmylv/remote-desk/releases/download/v2.2.10/$name", release.url)
        assertNull(release.publishedAt)
        assertEquals("https://github.com/ztmylv/remote-desk/releases/tag/v2.2.10", release.htmlUrl)
        assertNull(AndroidRelease.parseLatest(metadata, 20210))
        assertNull(AndroidRelease.parseLatest(metadata, 20300))
    }

    @Test fun parsesPublishedDateAndTrustedReleasePageUrl() {
        val withMeta = """{
            "tag_name":"v2.3.0",
            "published_at":"2026-12-26T08:30:00Z",
            "html_url":"https://github.com/ztmylv/remote-desk/releases/tag/v2.3.0",
            "body":"## 新增\n- 更新弹窗",
            "draft":false,
            "prerelease":false,
            "assets":[
                {"name":"RemoteDesk-2.3.0-android-arm64-preview.apk","size":26214400,"state":"uploaded"},
                {"name":"RemoteDesk-2.3.0-android-arm64-preview.apk.sha256","size":109,"state":"uploaded"}
            ]
        }"""
        val parsed = AndroidRelease.parseLatest(withMeta, 20210)!!
        assertEquals("2026-12-26T08:30:00Z", parsed.publishedAt)
        assertEquals("2026-12-26", AndroidRelease.formatPublishedDate(parsed.publishedAt, ZoneOffset.UTC))
        assertEquals("25.0 MB", parsed.formattedSize)
        assertEquals("https://github.com/ztmylv/remote-desk/releases/tag/v2.3.0", parsed.htmlUrl)
    }

    @Test fun fallsBackToTrustedHtmlUrlWhenUntrusted() {
        val untrusted = """{
            "tag_name":"v2.3.0",
            "created_at":"2026-12-25T10:00:00Z",
            "html_url":"https://evil.example/releases/tag/v2.3.0",
            "body":"更新",
            "draft":false,
            "prerelease":false,
            "assets":[
                {"name":"RemoteDesk-2.3.0-android-arm64-preview.apk","size":2048,"state":"uploaded"},
                {"name":"RemoteDesk-2.3.0-android-arm64-preview.apk.sha256","size":109,"state":"uploaded"}
            ]
        }"""
        val parsed = AndroidRelease.parseLatest(untrusted, 20210)!!
        assertEquals("https://github.com/ztmylv/remote-desk/releases/tag/v2.3.0", parsed.htmlUrl)
        assertEquals("2026-12-25T10:00:00Z", parsed.publishedAt)
        assertEquals("2 KB", parsed.formattedSize)
        assertNull(AndroidRelease.formatPublishedDate("invalid-date"))
        assertEquals("2026-12-25", AndroidRelease.formatPublishedDate("2026-12-25"))
    }

    @Test fun rejectsMissingChecksumAndUnexpectedTags() {
        for (bad in listOf(
            metadata.replace(".sha256", ".txt"),
            metadata.replace("uploaded", "new"),
            metadata.replace("v2.2.10", "v2.2.10-rc1"),
            metadata.replace("2.2.10", "2.2.100"),
            metadata.replace("false", "true"),
            metadata.replace(":12,", ":999999999,"),
        )) assertThrows(IllegalArgumentException::class.java) { AndroidRelease.parseLatest(bad, 1) }
    }

    @Test fun checksumMustReferToExactAsset() {
        val hash = "a3".repeat(32)
        assertEquals(hash, release.checksum("$hash  $name\n"))
        for (bad in listOf("$hash  other.apk", "abcd  $name", "$hash  $name\n$hash  $name")) {
            assertThrows(IllegalArgumentException::class.java) { release.checksum(bad) }
        }
    }

    @Test fun enforcesPackageVersionAndSigningIdentity() {
        fun verify(pkg: String = "app", name: String = "2.2.10", code: Long = 20210,
                   current: Long = 20209, keys: Set<String> = setOf("release")) {
            release.verifyPackage("app", current, pkg, name, code, setOf("release"), keys)
        }
        verify()
        assertThrows(IllegalArgumentException::class.java) { verify(pkg = "other") }
        assertThrows(IllegalArgumentException::class.java) { verify(current = 20210) }
        assertThrows(IllegalArgumentException::class.java) { verify(code = 20211) }
        assertThrows(IllegalArgumentException::class.java) { verify(name = "2.3.0") }
        assertThrows(IllegalArgumentException::class.java) { verify(keys = setOf("debug")) }
        assertThrows(IllegalArgumentException::class.java) { verify(keys = emptySet()) }
    }

    @Test fun streamsWithProgressAndRejectsDamagedOrIncompleteFiles() {
        val data = ByteArray(170000) { it.toByte() }
        val hash = CryptoHexHelpers.sha256Hex(data)
        val progress = mutableListOf<Int>()
        val output = ByteArrayOutputStream()
        copyVerified(data.inputStream(), output, data.size.toLong(), hash) { progress += it }
        assertArrayEquals(data, output.toByteArray())
        assertTrue(progress.size > 1)
        assertEquals(100, progress.last())
        for (size in listOf(data.size - 1, data.size + 1, data.size)) {
            assertThrows(IllegalArgumentException::class.java) {
                copyVerified(data.inputStream(), ByteArrayOutputStream(), size.toLong(),
                    if (size == data.size) "0".repeat(64) else hash) {}
            }
        }
    }
}
