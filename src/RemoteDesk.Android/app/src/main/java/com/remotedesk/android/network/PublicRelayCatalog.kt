package com.remotedesk.android.network

import com.remotedesk.android.BuildConfig
import com.remotedesk.android.models.DirectP2PConfig
import com.remotedesk.android.models.EasyTierConfig
import com.remotedesk.android.update.REPOSITORY
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import okhttp3.OkHttpClient
import okhttp3.Request
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.net.URI
import java.util.concurrent.TimeUnit

@Serializable
data class PublicRelayPeerEntry(
    val url: String,
    val label: String,
    val region: String? = null,
    val enabledByDefault: Boolean = true,
)

@Serializable
data class PublicRelayCache(
    val peers: List<PublicRelayPeerEntry> = emptyList(),
    val fetchedAtUtc: Long = 0L,
    val sourceUrl: String? = null,
)

data class PublicRelayRefreshResult(
    val succeeded: Boolean,
    val usedFallback: Boolean,
    val peers: List<PublicRelayPeerEntry>,
    val fetchedAtUtc: Long,
    val sourceUrl: String?,
    val errorMessage: String? = null,
)

object PublicRelayCatalog {
    const val CATALOG_VERSION = 1
    const val DEFAULT_CATALOG_BRANCH = "main"
    const val DEFAULT_CATALOG_RELATIVE_PATH = "docs/public-peers.json"
    private const val MAX_REMOTE_PEERS = 16
    private const val MAX_REMOTE_PAYLOAD_BYTES = 64 * 1024
    private const val MAX_LABEL_LENGTH = 64
    private const val MAX_REGION_LENGTH = 16
    private const val DEFAULT_TIMEOUT_SECONDS = 8L

    private val repoRegex = Regex("^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$")
    private val json = Json { ignoreUnknownKeys = true }

    private val sharedHttpClient: OkHttpClient by lazy {
        OkHttpClient.Builder()
            .connectTimeout(DEFAULT_TIMEOUT_SECONDS, TimeUnit.SECONDS)
            .readTimeout(DEFAULT_TIMEOUT_SECONDS, TimeUnit.SECONDS)
            .writeTimeout(DEFAULT_TIMEOUT_SECONDS, TimeUnit.SECONDS)
            .followRedirects(true)
            .followSslRedirects(true)
            .build()
    }

    val builtinPeers: List<PublicRelayPeerEntry> = listOf(
        PublicRelayPeerEntry(
            url = "tcp://public.easytier.cn:11010",
            label = "EasyTier 官方公共节点 (TCP)",
            region = "CN",
            enabledByDefault = true,
        ),
        PublicRelayPeerEntry(
            url = "udp://public.easytier.cn:11010",
            label = "EasyTier 官方公共节点 (UDP)",
            region = "CN",
            enabledByDefault = true,
        ),
        PublicRelayPeerEntry(
            url = "tcp://public.easytier.top:11010",
            label = "EasyTier 备用公共节点 (TCP)",
            region = "CN",
            enabledByDefault = true,
        ),
    )

    val builtinPeerUrls: List<String> = builtinPeers.map { it.url }

    @Serializable
    private data class RemoteCatalogDocument(
        val version: Int? = null,
        val updatedAt: String? = null,
        val peers: List<RemoteCatalogPeerItem?>? = null,
    )

    @Serializable
    private data class RemoteCatalogPeerItem(
        val url: String? = null,
        val label: String? = null,
        val region: String? = null,
        val enabledByDefault: Boolean? = null,
    )

    fun normalizeRepository(updateRepository: String?): String {
        val trimmed = updateRepository?.trim().orEmpty()
            .removePrefix("https://github.com/")
            .removePrefix("http://github.com/")
            .removeSuffix(".git")
            .trim('/')
        return if (trimmed.isNotEmpty() && repoRegex.matches(trimmed)) {
            trimmed
        } else {
            REPOSITORY
        }
    }

    fun buildRemoteCatalogUrls(
        updateRepository: String? = null,
        downloadMirrorPrefix: String? = null,
    ): List<String> {
        val normalizedRepo = normalizeRepository(updateRepository)
        val rawUrl = "https://raw.githubusercontent.com/$normalizedRepo/$DEFAULT_CATALOG_BRANCH/$DEFAULT_CATALOG_RELATIVE_PATH"
        val githubRawUrl = "https://github.com/$normalizedRepo/raw/$DEFAULT_CATALOG_BRANCH/$DEFAULT_CATALOG_RELATIVE_PATH"

        val candidates = mutableListOf<String>()
        val seen = HashSet<String>()

        fun addCandidate(url: String?) {
            if (!url.isNullOrBlank() && seen.add(url.lowercase())) {
                candidates.add(url)
            }
        }

        if (!downloadMirrorPrefix.isNullOrBlank()) {
            val mirroredRaw = applyMirrorForRawOrGitHub(rawUrl, downloadMirrorPrefix)
            if (!mirroredRaw.equals(rawUrl, ignoreCase = true)) {
                addCandidate(mirroredRaw)
            }
            val mirroredGithub = applyMirrorForRawOrGitHub(githubRawUrl, downloadMirrorPrefix)
            if (!mirroredGithub.equals(githubRawUrl, ignoreCase = true)) {
                addCandidate(mirroredGithub)
            }
        }

        addCandidate(rawUrl)
        return candidates
    }

    fun parseRemoteCatalogJson(jsonText: String?): List<PublicRelayPeerEntry> {
        if (jsonText.isNullOrBlank()) return emptyList()

        val document = try {
            json.decodeFromString<RemoteCatalogDocument>(jsonText)
        } catch (_: Exception) {
            return emptyList()
        }

        if (document.version != null && document.version != CATALOG_VERSION) {
            return emptyList()
        }

        val rawPeers = document.peers
        if (rawPeers.isNullOrEmpty()) return emptyList()

        val result = mutableListOf<PublicRelayPeerEntry>()
        val seen = HashSet<String>()

        for (item in rawPeers) {
            val rawUrl = item?.url?.trim()
            if (rawUrl.isNullOrEmpty()) continue

            val validatedUrl = try {
                EasyTierConfig.validatePeerUrl(rawUrl)
            } catch (_: Exception) {
                continue
            }

            if (validatedUrl.isEmpty() || !seen.add(validatedUrl.lowercase())) continue

            val label = sanitizeText(item.label, MAX_LABEL_LENGTH) ?: validatedUrl
            val region = sanitizeText(item.region, MAX_REGION_LENGTH)
            val enabledByDefault = item.enabledByDefault ?: true

            result.add(
                PublicRelayPeerEntry(
                    url = validatedUrl,
                    label = label,
                    region = region,
                    enabledByDefault = enabledByDefault,
                ),
            )
            if (result.size >= MAX_REMOTE_PEERS) break
        }

        return result
    }

    suspend fun fetchRemotePeers(
        updateRepository: String? = null,
        downloadMirrorPrefix: String? = null,
        httpClient: OkHttpClient? = null,
    ): PublicRelayRefreshResult = withContext(Dispatchers.IO) {
        val now = System.currentTimeMillis() / 1000L
        val client = httpClient ?: sharedHttpClient
        val candidateUrls = buildRemoteCatalogUrls(updateRepository, downloadMirrorPrefix)
        var lastError: String? = null

        for (url in candidateUrls) {
            try {
                val request = Request.Builder()
                    .url(url)
                    .get()
                    .header("Accept", "application/json")
                    .header("User-Agent", "RemoteDesk-Android/${BuildConfig.VERSION_NAME}")
                    .build()

                client.newCall(request).awaitResponse().use { response ->
                    if (!response.isSuccessful) {
                        lastError = "HTTP ${response.code}"
                        return@use
                    }

                    val body = response.body
                    if (body == null) {
                        lastError = "远程节点清单内容为空。"
                        return@use
                    }

                    val contentLength = body.contentLength()
                    if (contentLength > MAX_REMOTE_PAYLOAD_BYTES) {
                        lastError = "远程节点清单体积超出限制。"
                        return@use
                    }

                    val text = readLimitedUtf8(body.byteStream(), MAX_REMOTE_PAYLOAD_BYTES)
                    if (text == null) {
                        lastError = "远程节点清单体积超出限制。"
                        return@use
                    }

                    val parsed = parseRemoteCatalogJson(text)
                    if (parsed.isEmpty()) {
                        lastError = "远程节点清单未包含有效的公共引导节点。"
                        return@use
                    }

                    return@withContext PublicRelayRefreshResult(
                        succeeded = true,
                        usedFallback = false,
                        peers = parsed,
                        fetchedAtUtc = now,
                        sourceUrl = url,
                        errorMessage = null,
                    )
                }
            } catch (e: CancellationException) {
                throw e
            } catch (e: IOException) {
                lastError = "网络请求失败：${e.message ?: "连接异常"}"
            } catch (e: Exception) {
                lastError = "读取公共节点清单失败：${e.message ?: "未知错误"}"
            }
        }

        PublicRelayRefreshResult(
            succeeded = false,
            usedFallback = true,
            peers = builtinPeers,
            fetchedAtUtc = now,
            sourceUrl = null,
            errorMessage = if (lastError.isNullOrBlank()) {
                "无法获取远程公共节点清单，已回退内置节点。"
            } else {
                "刷新公共节点失败（$lastError），已回退内置节点。"
            },
        )
    }

    fun mergeEffectivePeerUrls(
        config: DirectP2PConfig,
        cache: PublicRelayCache? = null,
        maxCount: Int = EasyTierConfig.MAX_EFFECTIVE_PEER_URLS,
    ): List<String> {
        val cachedUrls = cache?.peers
            ?.filter { it.enabledByDefault }
            ?.map { it.url }

        return mergeEffectivePeerUrls(
            useBuiltinPublicPeers = config.useBuiltinPublicPeers,
            customPeerUrls = config.peerUrls,
            cachedRemotePublicPeerUrls = cachedUrls,
            maxCount = maxCount,
        )
    }

    fun mergeEffectivePeerUrls(
        useBuiltinPublicPeers: Boolean,
        customPeerUrls: Iterable<String>? = null,
        cachedRemotePublicPeerUrls: Iterable<String>? = null,
        maxCount: Int = EasyTierConfig.MAX_EFFECTIVE_PEER_URLS,
    ): List<String> {
        val cap = maxCount.coerceIn(1, EasyTierConfig.MAX_EFFECTIVE_PEER_URLS)
        val result = mutableListOf<String>()
        val seen = HashSet<String>()

        fun appendValid(source: Iterable<String>?) {
            if (source == null || result.size >= cap) return
            for (raw in source) {
                if (result.size >= cap) break
                val trimmed = raw.trim()
                if (trimmed.isEmpty()) continue
                val validated = try {
                    EasyTierConfig.validatePeerUrl(trimmed)
                } catch (_: Exception) {
                    continue
                }
                if (validated.isNotEmpty() && seen.add(validated.lowercase())) {
                    result.add(validated)
                }
            }
        }

        // Custom / user-pinned peers always take highest priority.
        appendValid(customPeerUrls)

        if (useBuiltinPublicPeers) {
            appendValid(cachedRemotePublicPeerUrls)
            appendValid(builtinPeerUrls)
        }

        return result
    }

    fun isKnownPublicPeerUrl(url: String?, cache: PublicRelayCache? = null): Boolean {
        if (url.isNullOrBlank()) return false
        val trimmed = url.trim()
        if (builtinPeers.any { it.url.equals(trimmed, ignoreCase = true) }) {
            return true
        }
        if (cache?.peers?.any { it.url.equals(trimmed, ignoreCase = true) } == true) {
            return true
        }
        return false
    }

    fun usesPublicRelayPeers(config: DirectP2PConfig?, cache: PublicRelayCache? = null): Boolean {
        if (config == null) return false
        if (config.useBuiltinPublicPeers) return true
        val peers = config.peerUrls ?: return false
        return peers.any { isKnownPublicPeerUrl(it, cache) }
    }

    fun getActivePublicPeers(cache: PublicRelayCache?): List<PublicRelayPeerEntry> {
        val cached = cache?.peers
        return if (!cached.isNullOrEmpty()) cached else builtinPeers
    }

    internal fun applyMirrorForRawOrGitHub(url: String, mirrorPrefix: String?): String {
        if (url.isBlank() || mirrorPrefix.isNullOrBlank()) return url

        val sourceUri = try {
            URI(url)
        } catch (_: Exception) {
            return url
        }

        val sourceScheme = sourceUri.scheme?.lowercase()
        val sourceHost = sourceUri.host?.lowercase()
        if (sourceScheme != "https" ||
            sourceUri.port != -1 ||
            sourceUri.userInfo != null ||
            (sourceHost != "github.com" && sourceHost != "raw.githubusercontent.com")
        ) {
            return url
        }

        val trimmedPrefix = mirrorPrefix.trim()
        if (trimmedPrefix.any { it.isWhitespace() || it.isISOControl() }) {
            return url
        }

        val mirrorUri = try {
            URI(trimmedPrefix)
        } catch (_: Exception) {
            return url
        }

        val mirrorScheme = mirrorUri.scheme?.lowercase()
        val mirrorHost = mirrorUri.host?.lowercase()
        if (mirrorScheme != "https" ||
            mirrorHost.isNullOrBlank() ||
            mirrorUri.userInfo != null ||
            mirrorUri.query != null ||
            mirrorUri.fragment != null ||
            mirrorHost == "github.com" ||
            mirrorHost == "raw.githubusercontent.com"
        ) {
            return url
        }

        val normalizedPrefix = if (trimmedPrefix.endsWith("/")) trimmedPrefix else "$trimmedPrefix/"
        val rewritten = normalizedPrefix + url
        val rewrittenUri = try {
            URI(rewritten)
        } catch (_: Exception) {
            return url
        }

        if (!rewrittenUri.scheme.equals("https", ignoreCase = true) ||
            !rewrittenUri.host.equals(mirrorUri.host, ignoreCase = true)
        ) {
            return url
        }

        return rewritten
    }

    private fun sanitizeText(raw: String?, maxLength: Int): String? {
        if (raw.isNullOrBlank()) return null
        val cleaned = raw.trim().filter { !it.isISOControl() }.trim()
        if (cleaned.isEmpty()) return null
        return if (cleaned.length > maxLength) cleaned.substring(0, maxLength) else cleaned
    }

    private fun readLimitedUtf8(stream: java.io.InputStream, maxBytes: Int): String? {
        stream.use { input ->
            val out = ByteArrayOutputStream()
            val buf = ByteArray(4096)
            var total = 0
            while (true) {
                val read = input.read(buf)
                if (read <= 0) break
                total += read
                if (total > maxBytes) return null
                out.write(buf, 0, read)
            }
            return out.toString(Charsets.UTF_8.name())
        }
    }
}
