package com.remotedesk.android.update

import android.content.Context
import android.content.pm.PackageInfo
import android.content.pm.PackageManager
import com.remotedesk.android.BuildConfig
import com.remotedesk.android.security.CryptoHexHelpers
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.ResponseBody
import java.io.File
import java.io.InputStream
import java.io.OutputStream
import java.security.MessageDigest
import java.util.concurrent.TimeUnit

internal class UpdateClient {
    private val http = OkHttpClient.Builder()
        .followSslRedirects(false)
        .connectTimeout(10, TimeUnit.SECONDS)
        .readTimeout(25, TimeUnit.SECONDS)
        .build()

    private suspend fun <T> get(url: String, consume: (ResponseBody) -> T): T = withContext(Dispatchers.IO) {
        val request = Request.Builder().url(url)
            .header("User-Agent", "RemoteDesk-Android/" + BuildConfig.VERSION_NAME).build()
        val call = http.newCall(request)
        // Keep cancellation connected to the socket while streaming the body too.
        val watcher = launch(start = CoroutineStart.UNDISPATCHED) {
            try { awaitCancellation() } finally { call.cancel() }
        }
        try {
            call.execute().use { response ->
                check(response.isSuccessful) { "GitHub 返回 HTTP ${response.code}，请稍后重试。" }
                consume(requireNotNull(response.body))
            }
        } finally {
            watcher.cancel()
        }
    }

    private suspend fun text(url: String, limit: Long) = get(url) { body ->
        val source = body.source()
        require(!source.request(limit + 1)) { "更新信息超出大小限制。" }
        source.readUtf8()
    }

    suspend fun latest(): AndroidRelease? {
        val raw = text("https://api.github.com/repos/$REPOSITORY/releases/latest", 2_000_000)
        return AndroidRelease.parseLatest(raw, BuildConfig.VERSION_CODE.toLong())
    }

    @Suppress("DEPRECATION")
    suspend fun download(context: Context, release: AndroidRelease, file: File, progress: (Int) -> Unit) {
        val expected = release.checksum(text(release.url + ".sha256", 4096))
        get(release.url) { body ->
            file.outputStream().use { out ->
                copyVerified(body.byteStream(), out, release.bytes, expected, progress)
            }
        }
        withContext(Dispatchers.IO) {
            ensureActive()
            val pm = context.packageManager
            val flags = PackageManager.GET_SIGNING_CERTIFICATES
            val installed = pm.getPackageInfo(context.packageName, flags)
            val apk = requireNotNull(pm.getPackageArchiveInfo(file.path, flags)) { "无法验证安装包，请重新下载。" }
            fun PackageInfo.signers() = signingInfo?.apkContentsSigners.orEmpty()
                .map { CryptoHexHelpers.sha256Hex(it.toByteArray()) }.toSet()
            release.verifyPackage(
                context.packageName, installed.longVersionCode, apk.packageName,
                apk.versionName, apk.longVersionCode, installed.signers(), apk.signers(),
            )
        }
    }
}

internal fun copyVerified(
    input: InputStream, output: OutputStream, size: Long, expected: String, progress: (Int) -> Unit,
) {
    val digest = MessageDigest.getInstance("SHA-256")
    val buffer = ByteArray(64 * 1024)
    var total = 0L
    var last = -1
    while (true) {
        val count = input.read(buffer)
        if (count < 0) break
        total += count
        require(total <= size) { "安装包超出预期大小。" }
        digest.update(buffer, 0, count)
        output.write(buffer, 0, count)
        val percent = (total * 100 / size).toInt()
        if (percent != last) {
            progress(percent)
            last = percent
        }
    }
    require(total == size && CryptoHexHelpers.toLowerHex(digest.digest()) == expected) {
        "安装包不完整或 SHA-256 校验失败，请重新下载。"
    }
}
