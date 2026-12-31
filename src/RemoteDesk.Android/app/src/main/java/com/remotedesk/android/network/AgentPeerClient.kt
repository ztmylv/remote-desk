package com.remotedesk.android.network

import android.content.Context
import android.net.Uri
import com.remotedesk.android.models.AgentClipboardDto
import com.remotedesk.android.models.AgentClipboardSetRequestDto
import com.remotedesk.android.models.AgentClipboardSetResponseDto
import com.remotedesk.android.models.AgentDisplayApplyRequestDto
import com.remotedesk.android.models.AgentDisplayApplyResultDto
import com.remotedesk.android.models.AgentDisplayStateDto
import com.remotedesk.android.models.AgentEventEnvelopeDto
import com.remotedesk.android.models.AgentFileUploadResultDto
import com.remotedesk.android.models.AgentMetricsResponseDto
import com.remotedesk.android.models.AgentPairRequestDto
import com.remotedesk.android.models.AgentPairResponseDto
import com.remotedesk.android.models.AgentPeerInfoDto
import com.remotedesk.android.models.AgentPowerRequestDto
import com.remotedesk.android.models.AgentPowerResultDto
import com.remotedesk.android.models.AgentPrivacyRequestDto
import com.remotedesk.android.models.AgentPrivacyResultDto
import com.remotedesk.android.models.AgentSessionClaimRequestDto
import com.remotedesk.android.models.AgentSessionClaimResponseDto
import com.remotedesk.android.models.AgentSessionReleaseRequestDto
import com.remotedesk.android.models.AgentThumbnailBlockedDto
import com.remotedesk.android.models.ChunkUploadChunkResponse
import com.remotedesk.android.models.ChunkUploadCommitRequest
import com.remotedesk.android.models.ChunkUploadCommitResponse
import com.remotedesk.android.models.ChunkUploadInitRequest
import com.remotedesk.android.models.ChunkUploadInitResponse
import com.remotedesk.android.models.ConsoleAuthRequest
import com.remotedesk.android.models.ConsoleAuthResponse
import com.remotedesk.android.models.DeviceProfile
import com.remotedesk.android.models.HardwareMetricsSnapshot
import com.remotedesk.android.models.LiteConsoleErrorCodes
import com.remotedesk.android.models.LiteConsoleHeaders
import com.remotedesk.android.models.PrivacyBackgroundConstants
import com.remotedesk.android.models.PrivacySecurityResultDto
import com.remotedesk.android.models.PrivacySecuritySettingsDto
import com.remotedesk.android.models.PrivacySecurityUpdateRequestDto
import com.remotedesk.android.models.PrivacyThemeConfigDto
import com.remotedesk.android.models.PrivacyThemeResultDto
import com.remotedesk.android.models.PrivacyThemeUpdateRequestDto
import com.remotedesk.android.models.RemoteFileListResponse
import com.remotedesk.android.models.RemoteProcessInfo
import com.remotedesk.android.models.RemoteProcessKillRequest
import com.remotedesk.android.models.RemoteProcessKillResponse
import com.remotedesk.android.models.RemoteProcessListResponse
import com.remotedesk.android.models.TerminalMessage
import com.remotedesk.android.models.TerminalMessageTypes
import com.remotedesk.android.models.ThumbnailResult
import com.remotedesk.android.policies.LiteConsolePolicy
import com.remotedesk.android.security.AgentHmacAuth
import com.remotedesk.android.security.CryptoHexHelpers
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.isActive
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.decodeFromString
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.Proxy
import java.net.SocketTimeoutException
import java.net.URLEncoder
import java.security.MessageDigest
import java.util.Base64
import java.util.concurrent.TimeUnit
import kotlin.math.roundToLong

data class AgentInfoResult(
    val ok: Boolean,
    val info: AgentPeerInfoDto? = null,
    val error: String? = null,
)

data class AgentClipboardResult(
    val ok: Boolean,
    val clipboard: AgentClipboardDto? = null,
    val error: String? = null,
)

data class AgentDisplayStateResult(
    val ok: Boolean,
    val display: AgentDisplayStateDto? = null,
    val error: String? = null,
)

data class AgentPrivacyThemeResult(
    val ok: Boolean,
    val theme: PrivacyThemeConfigDto? = null,
    val error: String? = null,
    val unsupported: Boolean = false,
)

data class AgentPrivacySecurityResult(
    val ok: Boolean,
    val settings: PrivacySecuritySettingsDto? = null,
    val error: String? = null,
    val unsupported: Boolean = false,
)

data class AgentMetricsResult(
    val ok: Boolean,
    val metrics: HardwareMetricsSnapshot? = null,
    val errorCode: String? = null,
    val error: String? = null,
    val unsupported: Boolean = false,
)

data class AgentFileListResult(
    val ok: Boolean,
    val response: RemoteFileListResponse? = null,
    val errorCode: String? = null,
    val error: String? = null,
    val statusCode: Int = 0,
    val requiresConsolePin: Boolean = false,
    val featureDisabled: Boolean = false,
    val unsupported: Boolean = false,
)

data class UploadProgress(
    val bytesTransferred: Long,
    val totalBytes: Long,
    val chunkIndex: Int,
    val totalChunks: Int,
    val phase: String,
) {
    val fraction: Float
        get() = if (totalBytes <= 0L) {
            if (phase == "done") 1f else 0f
        } else {
            (bytesTransferred.toDouble() / totalBytes.toDouble()).toFloat().coerceIn(0f, 1f)
        }
}

data class ChunkedUploadResult(
    val ok: Boolean,
    val savedPath: String? = null,
    val fileName: String? = null,
    val sizeBytes: Long = 0L,
    val sha256: String? = null,
    val uploadId: String? = null,
    val skippedChunks: Int = 0,
    val uploadedChunks: Int = 0,
    val errorCode: String? = null,
    val error: String? = null,
    val statusCode: Int = 0,
    val requiresConsolePin: Boolean = false,
    val featureDisabled: Boolean = false,
    val unsupported: Boolean = false,
)

data class DownloadProgress(
    val bytesReceived: Long,
    val totalBytes: Long,
) {
    val fraction: Float
        get() = if (totalBytes <= 0L) 0f else (bytesReceived.toDouble() / totalBytes.toDouble()).toFloat().coerceIn(0f, 1f)
}

data class FileDownloadResult(
    val ok: Boolean,
    val bytesDownloaded: Long = 0L,
    val totalBytes: Long = 0L,
    val resumedFromBytes: Long = 0L,
    val fileName: String? = null,
    val errorCode: String? = null,
    val error: String? = null,
    val statusCode: Int = 0,
    val requiresConsolePin: Boolean = false,
    val featureDisabled: Boolean = false,
    val unsupported: Boolean = false,
)

data class AgentProcessListResult(
    val ok: Boolean,
    val processes: List<RemoteProcessInfo> = emptyList(),
    val errorCode: String? = null,
    val error: String? = null,
    val statusCode: Int = 0,
    val requiresConsolePin: Boolean = false,
    val featureDisabled: Boolean = false,
    val unsupported: Boolean = false,
)

data class AgentProcessKillResult(
    val ok: Boolean,
    val pid: Int = 0,
    val errorCode: String? = null,
    val error: String? = null,
    val message: String? = null,
    val statusCode: Int = 0,
    val requiresConsolePin: Boolean = false,
    val featureDisabled: Boolean = false,
    val unsupported: Boolean = false,
)

interface TerminalSessionListener {
    fun onOpen()
    fun onMessage(message: TerminalMessage)
    fun onClosed(code: Int, reason: String)
    fun onFailure(statusCode: Int, errorCode: String?, message: String)
}

class TerminalWebSocketHandle internal constructor(
    private val webSocket: WebSocket,
    private val json: Json,
) {
    fun sendInput(data: String): Boolean {
        val payload = json.encodeToString(TerminalMessage(type = TerminalMessageTypes.INPUT, data = data))
        return webSocket.send(payload)
    }

    fun resize(cols: Int, rows: Int): Boolean {
        val (c, r) = LiteConsolePolicy.normalizeTerminalSize(cols, rows)
        val payload = json.encodeToString(TerminalMessage(type = TerminalMessageTypes.RESIZE, cols = c, rows = r))
        return webSocket.send(payload)
    }

    fun sendSignal(signal: String): Boolean {
        val payload = json.encodeToString(TerminalMessage(type = TerminalMessageTypes.SIGNAL, signal = signal))
        return webSocket.send(payload)
    }

    fun closeGracefully() {
        try {
            val payload = json.encodeToString(TerminalMessage(type = TerminalMessageTypes.CLOSE))
            webSocket.send(payload)
        } catch (_: Throwable) {
        }
        try {
            webSocket.close(1000, "client_close")
        } catch (_: Throwable) {
        }
    }

    fun cancel() {
        try {
            webSocket.cancel()
        } catch (_: Throwable) {
        }
    }
}

sealed class AgentEventStreamItem {
    data object Connected : AgentEventStreamItem()
    data class Heartbeat(val comment: String) : AgentEventStreamItem()
    data class Event(val envelope: AgentEventEnvelopeDto) : AgentEventStreamItem()
    data class Unsupported(val statusCode: Int, val message: String) : AgentEventStreamItem()
    data class Disconnected(val statusCode: Int, val error: String?) : AgentEventStreamItem()
}

sealed class AgentSseParsedLine {
    data class Heartbeat(val comment: String) : AgentSseParsedLine()
    data class Event(val envelope: AgentEventEnvelopeDto) : AgentSseParsedLine()
}

class AgentSseFrameParser(
    private val json: Json = Json {
        ignoreUnknownKeys = true
        encodeDefaults = true
    },
) {
    private val dataBuilder = StringBuilder()

    fun feedLine(rawLine: String): AgentSseParsedLine? {
        val line = rawLine.trimEnd('\r')
        if (line.isEmpty()) {
            return flushEvent()
        }
        if (line[0] == ':') {
            val comment = if (line.length > 1) line.substring(1).trim() else ""
            if (comment.startsWith("heartbeat", ignoreCase = true)) {
                return AgentSseParsedLine.Heartbeat(comment)
            }
            return null
        }
        if (line.startsWith("data:", ignoreCase = true)) {
            val value = if (line.length > 5 && line[5] == ' ') line.substring(6) else line.substring(5)
            if (dataBuilder.isNotEmpty()) {
                dataBuilder.append('\n')
            }
            dataBuilder.append(value)
        }
        return null
    }

    fun flushEvent(): AgentSseParsedLine.Event? {
        if (dataBuilder.isEmpty()) return null
        val payload = dataBuilder.toString()
        dataBuilder.setLength(0)
        val envelope = try {
            json.decodeFromString<AgentEventEnvelopeDto>(payload)
        } catch (_: Exception) {
            null
        } ?: return null
        return AgentSseParsedLine.Event(envelope)
    }

    fun reset() {
        dataBuilder.setLength(0)
    }
}

class AgentPeerClient(
    customClient: OkHttpClient? = null,
) {
    private val json = Json {
        ignoreUnknownKeys = true
        encodeDefaults = true
    }

    private val client: OkHttpClient = customClient ?: OkHttpClient.Builder()
        .proxy(Proxy.NO_PROXY)
        .connectTimeout(DEFAULT_REQUEST_TIMEOUT_MS, TimeUnit.MILLISECONDS)
        .readTimeout(DEFAULT_REQUEST_TIMEOUT_MS, TimeUnit.MILLISECONDS)
        .writeTimeout(DEFAULT_REQUEST_TIMEOUT_MS, TimeUnit.MILLISECONDS)
        .build()

    suspend fun getInfo(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        timeoutOverrideSeconds: Double? = null,
    ): AgentInfoResult {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val path = "/agent/v1/info"
            val req = buildSignedRequest(
                method = "GET",
                baseUrl = baseUrl,
                path = path,
                bodyBytes = ByteArray(0),
                authKey = agentAuthKey,
            )
            val callClient = clientWithTimeout(timeoutOverrideSeconds ?: DEFAULT_REQUEST_TIMEOUT_SECONDS)
            callClient.newCall(req).awaitResponse().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                if (!resp.isSuccessful) {
                    return AgentInfoResult(false, null, extractErrorMessage(bodyStr, resp.code))
                }
                val parsed = try {
                    json.decodeFromString<AgentPeerInfoDto>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                if (parsed != null) {
                    AgentInfoResult(true, parsed, null)
                } else {
                    AgentInfoResult(false, null, "目标节点返回了无效的状态响应。")
                }
            }
        } catch (_: SocketTimeoutException) {
            AgentInfoResult(false, null, "无法连接目标节点控制服务（连接超时）。")
        } catch (e: Exception) {
            AgentInfoResult(false, null, "无法连接目标节点控制服务（${e.message ?: "网络错误"}）。")
        }
    }

    suspend fun submitPairPin(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        pin: String,
        clientName: String,
        securityPin: String? = null,
    ): AgentPairResponseDto {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val path = "/agent/v1/pair"
            val bodyBytes = json.encodeToString(
                AgentPairRequestDto(pin = pin, clientName = clientName, securityPin = securityPin),
            ).toByteArray(Charsets.UTF_8)
            val req = buildSignedRequest(
                method = "POST",
                baseUrl = baseUrl,
                path = path,
                bodyBytes = bodyBytes,
                authKey = agentAuthKey,
            )
            clientWithTimeout(22.0).newCall(req).awaitResponse().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                val parsed = try {
                    json.decodeFromString<AgentPairResponseDto>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                if (parsed != null) return parsed
                if (resp.isSuccessful) {
                    return AgentPairResponseDto(ok = true, error = null, message = "配对请求已完成。")
                }
                AgentPairResponseDto(
                    ok = false,
                    error = "HTTP_${resp.code}",
                    message = "目标节点返回错误（HTTP ${resp.code}）。",
                )
            }
        } catch (e: Exception) {
            AgentPairResponseDto(
                ok = false,
                error = "NETWORK_ERROR",
                message = "无法连接到目标节点的自动配对服务：${e.message ?: "网络错误"}",
            )
        }
    }

    suspend fun claimSession(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        sessionId: String,
        controllerDeviceKey: String,
        controllerName: String,
    ): AgentSessionClaimResponseDto {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val path = "/agent/v1/session/claim"
            val bodyBytes = json.encodeToString(
                AgentSessionClaimRequestDto(
                    sessionId = sessionId,
                    controllerDeviceKey = controllerDeviceKey,
                    controllerName = controllerName,
                ),
            ).toByteArray(Charsets.UTF_8)
            val req = buildSignedRequest(
                method = "POST",
                baseUrl = baseUrl,
                path = path,
                bodyBytes = bodyBytes,
                authKey = agentAuthKey,
            )
            clientWithTimeout(DEFAULT_REQUEST_TIMEOUT_SECONDS).newCall(req).awaitResponse().use { resp ->
                if (resp.code == 404) {
                    return AgentSessionClaimResponseDto(ok = true, unsupported = true)
                }
                val bodyStr = resp.body?.string().orEmpty()
                val parsed = try {
                    json.decodeFromString<AgentSessionClaimResponseDto>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                if (resp.code == 409) {
                    return AgentSessionClaimResponseDto(
                        ok = false,
                        error = parsed?.error ?: "HOST_BUSY",
                        message = parsed?.message ?: "目标设备当前处于远控占用状态。",
                    )
                }
                if (!resp.isSuccessful) {
                    return AgentSessionClaimResponseDto(
                        ok = false,
                        error = parsed?.error ?: "HTTP_${resp.code}",
                        message = parsed?.message ?: extractErrorMessage(bodyStr, resp.code),
                    )
                }
                parsed ?: AgentSessionClaimResponseDto(ok = true)
            }
        } catch (e: Exception) {
            AgentSessionClaimResponseDto(
                ok = false,
                error = "NETWORK_ERROR",
                message = "无法确认目标设备会话状态：${e.message ?: "网络错误"}",
            )
        }
    }

    suspend fun releaseSession(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        sessionId: String,
    ) {
        sendSignedJson<AgentSessionReleaseRequestDto, AgentSessionClaimResponseDto>(
            method = "POST",
            targetHost = targetHost,
            agentPort = agentPort,
            path = "/agent/v1/session/release",
            payload = AgentSessionReleaseRequestDto(sessionId = sessionId),
            agentAuthKey = agentAuthKey,
            timeoutSeconds = 4.0,
        )
    }

    suspend fun getClipboard(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
    ): AgentClipboardResult {
        val (ok, data, err) = sendSignedJson<EmptyBody, AgentClipboardDto>(
            method = "GET",
            targetHost = targetHost,
            agentPort = agentPort,
            path = "/agent/v1/clipboard",
            payload = null,
            agentAuthKey = agentAuthKey,
            timeoutSeconds = DEFAULT_REQUEST_TIMEOUT_SECONDS,
        )
        return AgentClipboardResult(ok = ok, clipboard = data, error = err)
    }

    suspend fun setClipboard(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        payload: AgentClipboardSetRequestDto,
    ): AgentClipboardSetResponseDto {
        val (ok, data, err) = sendSignedJson<AgentClipboardSetRequestDto, AgentClipboardSetResponseDto>(
            method = "POST",
            targetHost = targetHost,
            agentPort = agentPort,
            path = "/agent/v1/clipboard",
            payload = payload,
            agentAuthKey = agentAuthKey,
            timeoutSeconds = 15.0,
        )
        return data ?: AgentClipboardSetResponseDto(
            ok = ok,
            sha256 = null,
            error = if (ok) null else "NETWORK_ERROR",
            message = err,
        )
    }

    suspend fun uploadFile(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        localFile: File,
    ): AgentFileUploadResultDto {
        if (!localFile.exists() || !localFile.isFile) {
            return AgentFileUploadResultDto(ok = false, error = "FILE_NOT_FOUND", message = "找不到要发送的本地文件。")
        }
        val fileSize = localFile.length()
        if (fileSize > MAX_UPLOAD_BYTES) {
            return AgentFileUploadResultDto(ok = false, error = "FILE_TOO_LARGE", message = "单次发送文件不能超过 200 MB。")
        }

        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val path = "/agent/v1/files/upload"
            val leafName = localFile.name
            val encodedName = Base64.getEncoder().encodeToString(leafName.toByteArray(Charsets.UTF_8))
            val sha256Hex = computeStreamingSha256(localFile)

            val ts = System.currentTimeMillis() / 1000L
            val nonce = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(12))
            val sig = AgentHmacAuth.computeSignatureFromBodyHash(
                authKey = agentAuthKey,
                method = "POST",
                path = path,
                timestamp = ts,
                nonce = nonce,
                bodySha256Hex = sha256Hex,
            )

            val req = Request.Builder()
                .url(baseUrl + path)
                .post(localFile.readBytes().toRequestBody(OCTET_STREAM_MEDIA_TYPE))
                .header(AgentHmacAuth.HEADER_TIMESTAMP, ts.toString())
                .header(AgentHmacAuth.HEADER_NONCE, nonce)
                .header(AgentHmacAuth.HEADER_SIGNATURE, sig)
                .header(AgentHmacAuth.HEADER_FILE_NAME, encodedName)
                .header(AgentHmacAuth.HEADER_FILE_SHA256, sha256Hex)
                .build()

            clientWithTimeout(DEFAULT_UPLOAD_TIMEOUT_SECONDS).newCall(req).awaitResponse().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                val parsed = try {
                    json.decodeFromString<AgentFileUploadResultDto>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                if (parsed != null) return parsed
                if (resp.isSuccessful) {
                    return AgentFileUploadResultDto(
                        ok = true,
                        fileName = leafName,
                        sizeBytes = fileSize,
                        sha256 = sha256Hex,
                    )
                }
                AgentFileUploadResultDto(
                    ok = false,
                    error = "HTTP_${resp.code}",
                    message = extractErrorMessage(bodyStr, resp.code),
                )
            }
        } catch (e: Exception) {
            AgentFileUploadResultDto(
                ok = false,
                error = "UPLOAD_FAILED",
                message = "发送文件失败：${e.message ?: "网络错误"}",
            )
        }
    }

    suspend fun getDisplayState(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
    ): AgentDisplayStateResult {
        suspend fun probe(): AgentDisplayStateResult {
            val (ok, data, err) = sendSignedJson<EmptyBody, AgentDisplayStateDto>(
                method = "GET",
                targetHost = targetHost,
                agentPort = agentPort,
                path = "/agent/v1/display",
                payload = null,
                agentAuthKey = agentAuthKey,
                timeoutSeconds = DEFAULT_REQUEST_TIMEOUT_SECONDS,
            )
            return AgentDisplayStateResult(ok = ok, display = data, error = err)
        }
        val first = probe()
        // The Windows bridge can return an empty display while starting up.
        if (first.ok && first.display?.privacyEnabled == null && first.display?.supported?.isEmpty() == true) {
            delay(200)
            return probe()
        }
        return first
    }

    suspend fun applyDisplayMode(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        width: Int,
        height: Int,
        refreshRate: Int,
        sessionId: String? = null,
    ): AgentDisplayApplyResultDto {
        val (ok, data, err) = sendSignedJson<AgentDisplayApplyRequestDto, AgentDisplayApplyResultDto>(
            method = "POST",
            targetHost = targetHost,
            agentPort = agentPort,
            path = "/agent/v1/display/apply",
            payload = AgentDisplayApplyRequestDto(width, height, refreshRate, sessionId),
            agentAuthKey = agentAuthKey,
            timeoutSeconds = DEFAULT_REQUEST_TIMEOUT_SECONDS,
        )
        return data ?: AgentDisplayApplyResultDto(
            ok = ok,
            changed = false,
            error = if (ok) null else "NETWORK_ERROR",
            message = err,
        )
    }

    suspend fun restoreDisplayMode(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
    ): AgentDisplayApplyResultDto {
        val (ok, data, err) = sendSignedJson<EmptyBody, AgentDisplayApplyResultDto>(
            method = "POST",
            targetHost = targetHost,
            agentPort = agentPort,
            path = "/agent/v1/display/restore",
            payload = EmptyBody(),
            agentAuthKey = agentAuthKey,
            timeoutSeconds = DEFAULT_REQUEST_TIMEOUT_SECONDS,
        )
        return data ?: AgentDisplayApplyResultDto(
            ok = ok,
            changed = false,
            error = if (ok) null else "NETWORK_ERROR",
            message = err,
        )
    }

    suspend fun setPrivacyScreen(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        enabled: Boolean,
    ): AgentPrivacyResultDto {
        val (ok, data, err) = sendSignedJson<AgentPrivacyRequestDto, AgentPrivacyResultDto>(
            method = "POST",
            targetHost = targetHost,
            agentPort = agentPort,
            path = "/agent/v1/privacy",
            payload = AgentPrivacyRequestDto(enabled = enabled),
            agentAuthKey = agentAuthKey,
            timeoutSeconds = DEFAULT_REQUEST_TIMEOUT_SECONDS,
        )
        return data ?: AgentPrivacyResultDto(
            ok = ok,
            enabled = enabled,
            error = if (ok) null else "NETWORK_ERROR",
            message = err,
        )
    }

    suspend fun getPrivacyTheme(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
    ): AgentPrivacyThemeResult {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val path = "/agent/v1/privacy/theme"
            val req = buildSignedRequest(
                method = "GET",
                baseUrl = baseUrl,
                path = path,
                bodyBytes = ByteArray(0),
                authKey = agentAuthKey,
            )
            clientWithTimeout(DEFAULT_REQUEST_TIMEOUT_SECONDS).newCall(req).awaitResponse().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                val parsed = try {
                    json.decodeFromString<PrivacyThemeConfigDto>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                if (resp.code == 404 || resp.code == 501) {
                    val msg = parsed?.message ?: "目标节点版本较旧，不支持动态防窥主题配置。"
                    return AgentPrivacyThemeResult(
                        ok = false,
                        theme = (parsed ?: PrivacyThemeConfigDto()).copy(
                            supported = false,
                            error = parsed?.error ?: PrivacyBackgroundConstants.ERROR_UNSUPPORTED_HOST,
                            message = msg,
                        ),
                        error = msg,
                        unsupported = true,
                    )
                }
                if (!resp.isSuccessful) {
                    val err = parsed?.message ?: extractErrorMessage(bodyStr, resp.code)
                    return AgentPrivacyThemeResult(
                        ok = false,
                        theme = parsed ?: PrivacyThemeConfigDto(
                            supported = false,
                            error = "HTTP_${resp.code}",
                            message = err,
                        ),
                        error = err,
                    )
                }
                if (parsed != null) {
                    AgentPrivacyThemeResult(
                        ok = true,
                        theme = parsed,
                        error = if (parsed.supported) null else parsed.message,
                        unsupported = !parsed.supported,
                    )
                } else {
                    AgentPrivacyThemeResult(ok = false, error = "目标节点返回了无效的防窥主题配置。")
                }
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            AgentPrivacyThemeResult(ok = false, error = "查询目标节点防窥主题配置失败：${e.message ?: "网络错误"}")
        }
    }

    suspend fun setPrivacyTheme(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        request: PrivacyThemeUpdateRequestDto,
    ): PrivacyThemeResultDto {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val path = "/agent/v1/privacy/theme"
            val bodyBytes = json.encodeToString(request).toByteArray(Charsets.UTF_8)
            val req = buildSignedRequest(
                method = "PUT",
                baseUrl = baseUrl,
                path = path,
                bodyBytes = bodyBytes,
                authKey = agentAuthKey,
            )
            clientWithTimeout(DEFAULT_REQUEST_TIMEOUT_SECONDS).newCall(req).awaitResponse().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                val parsed = try {
                    json.decodeFromString<PrivacyThemeResultDto>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                if (resp.code == 404 || resp.code == 501) {
                    return (parsed ?: PrivacyThemeResultDto(ok = false)).copy(
                        ok = false,
                        error = parsed?.error ?: PrivacyBackgroundConstants.ERROR_UNSUPPORTED_HOST,
                        message = parsed?.message ?: "目标节点版本较旧，不支持动态防窥主题配置。",
                    )
                }
                if (parsed != null) return parsed
                if (resp.isSuccessful) {
                    PrivacyThemeResultDto(ok = true)
                } else {
                    PrivacyThemeResultDto(
                        ok = false,
                        error = "HTTP_${resp.code}",
                        message = extractErrorMessage(bodyStr, resp.code),
                    )
                }
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            PrivacyThemeResultDto(
                ok = false,
                error = "NETWORK_ERROR",
                message = "更新防窥主题配置失败：${e.message ?: "网络错误"}",
            )
        }
    }

    suspend fun getPrivacySecurity(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
    ): AgentPrivacySecurityResult {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val path = "/agent/v1/privacy/security"
            val req = buildSignedRequest(
                method = "GET",
                baseUrl = baseUrl,
                path = path,
                bodyBytes = ByteArray(0),
                authKey = agentAuthKey,
            )
            clientWithTimeout(DEFAULT_REQUEST_TIMEOUT_SECONDS).newCall(req).awaitResponse().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                val parsed = try {
                    json.decodeFromString<PrivacySecuritySettingsDto>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                if (resp.code == 404 || resp.code == 501) {
                    val msg = parsed?.message ?: "目标节点版本较旧，不支持防窥安全联动设置。"
                    return AgentPrivacySecurityResult(
                        ok = false,
                        settings = (parsed ?: PrivacySecuritySettingsDto()).copy(
                            supported = false,
                            error = parsed?.error ?: PrivacyBackgroundConstants.ERROR_UNSUPPORTED_HOST,
                            message = msg,
                        ),
                        error = msg,
                        unsupported = true,
                    )
                }
                if (!resp.isSuccessful) {
                    val err = parsed?.message ?: extractErrorMessage(bodyStr, resp.code)
                    return AgentPrivacySecurityResult(
                        ok = false,
                        settings = parsed ?: PrivacySecuritySettingsDto(
                            supported = false,
                            error = "HTTP_${resp.code}",
                            message = err,
                        ),
                        error = err,
                    )
                }
                if (parsed != null) {
                    AgentPrivacySecurityResult(
                        ok = true,
                        settings = parsed,
                        error = if (parsed.supported) null else parsed.message,
                        unsupported = !parsed.supported,
                    )
                } else {
                    AgentPrivacySecurityResult(ok = false, error = "目标节点返回了无效的防窥安全设置。")
                }
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            AgentPrivacySecurityResult(ok = false, error = "查询目标节点防窥安全设置失败：${e.message ?: "网络错误"}")
        }
    }

    suspend fun setPrivacySecurity(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        request: PrivacySecurityUpdateRequestDto,
    ): PrivacySecurityResultDto {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val path = "/agent/v1/privacy/security"
            val bodyBytes = json.encodeToString(request).toByteArray(Charsets.UTF_8)
            val req = buildSignedRequest(
                method = "PUT",
                baseUrl = baseUrl,
                path = path,
                bodyBytes = bodyBytes,
                authKey = agentAuthKey,
            )
            clientWithTimeout(DEFAULT_REQUEST_TIMEOUT_SECONDS).newCall(req).awaitResponse().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                val parsed = try {
                    json.decodeFromString<PrivacySecurityResultDto>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                if (resp.code == 404 || resp.code == 501) {
                    return (parsed ?: PrivacySecurityResultDto(ok = false)).copy(
                        ok = false,
                        error = parsed?.error ?: PrivacyBackgroundConstants.ERROR_UNSUPPORTED_HOST,
                        message = parsed?.message ?: "目标节点版本较旧，不支持防窥安全联动设置。",
                    )
                }
                if (parsed != null) return parsed
                if (resp.isSuccessful) {
                    PrivacySecurityResultDto(ok = true)
                } else {
                    PrivacySecurityResultDto(
                        ok = false,
                        error = "HTTP_${resp.code}",
                        message = extractErrorMessage(bodyStr, resp.code),
                    )
                }
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            PrivacySecurityResultDto(
                ok = false,
                error = "NETWORK_ERROR",
                message = "更新防窥安全设置失败：${e.message ?: "网络错误"}",
            )
        }
    }

    /**
     * Subscribes to the host's HMAC-authenticated SSE stream (`GET /agent/v1/events`) over
     * the existing 47999/tcp agent peer channel (zero extra EasyTier no_tun ports).
     * Cancelling the collecting coroutine immediately cancels the underlying OkHttp Call/socket.
     */
    fun subscribeEventsFlow(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        connectTimeoutSeconds: Double = DEFAULT_REQUEST_TIMEOUT_SECONDS,
        readTimeoutMs: Long = DEFAULT_SSE_READ_TIMEOUT_MS,
    ): Flow<AgentEventStreamItem> = flow {
        val baseUrl = buildBaseUrl(targetHost, agentPort)
        val path = "/agent/v1/events"
        val signed = buildSignedRequest(
            method = "GET",
            baseUrl = baseUrl,
            path = path,
            bodyBytes = ByteArray(0),
            authKey = agentAuthKey,
        )
        val req = signed.newBuilder()
            .header("Accept", "text/event-stream")
            .header("Cache-Control", "no-cache")
            .build()

        val connectMs = (connectTimeoutSeconds * 1000.0).roundToLong().coerceAtLeast(500L)
        val sseClient = client.newBuilder()
            .connectTimeout(connectMs, TimeUnit.MILLISECONDS)
            .readTimeout(readTimeoutMs.coerceAtLeast(0L), TimeUnit.MILLISECONDS)
            .writeTimeout(connectMs, TimeUnit.MILLISECONDS)
            .build()

        val call = sseClient.newCall(req)
        val cancelHandle = currentCoroutineContext()[Job]?.invokeOnCompletion {
            try {
                call.cancel()
            } catch (_: Throwable) {
            }
        }

        try {
            call.awaitResponse().use { resp ->
                val statusCode = resp.code
                if (statusCode == 404 || statusCode == 501) {
                    val rawErr = resp.body?.string().orEmpty()
                    emit(
                        AgentEventStreamItem.Unsupported(
                            statusCode = statusCode,
                            message = extractErrorMessage(rawErr, statusCode),
                        ),
                    )
                    return@flow
                }
                if (!resp.isSuccessful) {
                    val rawErr = resp.body?.string().orEmpty()
                    emit(
                        AgentEventStreamItem.Disconnected(
                            statusCode = statusCode,
                            error = extractErrorMessage(rawErr, statusCode),
                        ),
                    )
                    return@flow
                }

                emit(AgentEventStreamItem.Connected)

                val body = resp.body ?: run {
                    emit(AgentEventStreamItem.Disconnected(statusCode, "事件流响应体为空。"))
                    return@flow
                }

                val parser = AgentSseFrameParser(json)
                val source = body.source()
                while (currentCoroutineContext().isActive) {
                    val line = source.readUtf8Line() ?: break
                    when (val parsed = parser.feedLine(line)) {
                        is AgentSseParsedLine.Heartbeat -> emit(AgentEventStreamItem.Heartbeat(parsed.comment))
                        is AgentSseParsedLine.Event -> emit(AgentEventStreamItem.Event(parsed.envelope))
                        null -> Unit
                    }
                }
                if (currentCoroutineContext().isActive) {
                    parser.flushEvent()?.let { emit(AgentEventStreamItem.Event(it.envelope)) }
                }

                if (currentCoroutineContext().isActive) {
                    emit(AgentEventStreamItem.Disconnected(statusCode, null))
                }
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            if (!currentCoroutineContext().isActive) {
                throw CancellationException("SSE subscription cancelled", e)
            }
            emit(AgentEventStreamItem.Disconnected(0, "实时事件流连接中断：${e.message ?: "网络错误"}"))
        } finally {
            cancelHandle?.dispose()
            try {
                call.cancel()
            } catch (_: Throwable) {
            }
        }
    }.flowOn(Dispatchers.IO)

    suspend fun executePowerAction(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        action: String,
    ): AgentPowerResultDto {
        val (ok, data, err) = sendSignedJson<AgentPowerRequestDto, AgentPowerResultDto>(
            method = "POST",
            targetHost = targetHost,
            agentPort = agentPort,
            path = "/agent/v1/power",
            payload = AgentPowerRequestDto(action = action),
            agentAuthKey = agentAuthKey,
            timeoutSeconds = DEFAULT_REQUEST_TIMEOUT_SECONDS,
        )
        return data ?: AgentPowerResultDto(
            ok = ok,
            action = action,
            error = if (ok) null else "NETWORK_ERROR",
            message = err,
        )
    }

    // MARK: - Phase 2 (v2.4) Lite Console Endpoints

    suspend fun getMetrics(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        timeoutOverrideSeconds: Double = 5.0,
    ): AgentMetricsResult {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val path = "/agent/v1/metrics"
            val req = buildSignedRequest(
                method = "GET",
                baseUrl = baseUrl,
                path = path,
                bodyBytes = ByteArray(0),
                authKey = agentAuthKey,
            )
            clientWithTimeout(timeoutOverrideSeconds).newCall(req).awaitResponse().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                if (resp.code == 404 || resp.code == 501) {
                    return AgentMetricsResult(
                        ok = false,
                        errorCode = if (resp.code == 501) LiteConsoleErrorCodes.NOT_IMPLEMENTED else LiteConsoleErrorCodes.NOT_FOUND,
                        error = "目标节点版本较旧，不支持实时硬件指标。",
                        unsupported = true,
                    )
                }
                val parsed = try {
                    json.decodeFromString<AgentMetricsResponseDto>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                if (!resp.isSuccessful || parsed == null || !parsed.ok) {
                    val code = parsed?.errorCode ?: parsed?.error ?: "HTTP_${resp.code}"
                    return AgentMetricsResult(
                        ok = false,
                        errorCode = code,
                        error = parsed?.message ?: extractErrorMessage(bodyStr, resp.code),
                    )
                }
                AgentMetricsResult(
                    ok = true,
                    metrics = LiteConsolePolicy.sanitizeHardwareMetrics(parsed.metrics),
                )
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            AgentMetricsResult(ok = false, errorCode = "NETWORK_ERROR", error = "获取实时硬件指标失败：${e.message ?: "网络错误"}")
        }
    }

    suspend fun getThumbnail(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        maxWidth: Int = LiteConsolePolicy.DEFAULT_THUMBNAIL_MAX_WIDTH,
        quality: Int = LiteConsolePolicy.DEFAULT_THUMBNAIL_QUALITY,
        timeoutOverrideSeconds: Double = 6.0,
    ): ThumbnailResult {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val path = "/agent/v1/preview/thumbnail"
            val w = LiteConsolePolicy.normalizeThumbnailMaxWidth(maxWidth)
            val q = LiteConsolePolicy.normalizeThumbnailQuality(quality)
            val req = buildSignedRequest(
                method = "GET",
                baseUrl = baseUrl,
                path = path,
                query = "maxWidth=$w&quality=$q",
                bodyBytes = ByteArray(0),
                authKey = agentAuthKey,
            )
            clientWithTimeout(timeoutOverrideSeconds).newCall(req).awaitResponse().use { resp ->
                if (resp.code == 423 || resp.code == 409) {
                    val bodyStr = resp.body?.string().orEmpty()
                    val parsed = try {
                        json.decodeFromString<AgentThumbnailBlockedDto>(bodyStr)
                    } catch (_: Exception) {
                        null
                    }
                    val code = parsed?.errorCode ?: parsed?.error ?: LiteConsoleErrorCodes.THUMBNAIL_BLOCKED
                    if (resp.code == 423 || code == LiteConsoleErrorCodes.THUMBNAIL_BLOCKED) {
                        val reason = parsed?.blockedReason ?: "blocked"
                        return ThumbnailResult.Blocked(
                            reason = reason,
                            message = LiteConsolePolicy.describeThumbnailBlockedReason(reason, parsed?.message),
                            errorCode = code,
                        )
                    }
                    return ThumbnailResult.Error(code, parsed?.message ?: extractErrorMessage(bodyStr, resp.code))
                }
                if (resp.code == 404 || resp.code == 501) {
                    return ThumbnailResult.Unsupported("目标节点暂不支持实时缩略图。")
                }
                if (!resp.isSuccessful) {
                    val bodyStr = resp.body?.string().orEmpty()
                    val err = parseLiteError(bodyStr)
                    return ThumbnailResult.Error(
                        errorCode = err.first ?: "HTTP_${resp.code}",
                        message = err.second ?: extractErrorMessage(bodyStr, resp.code),
                    )
                }
                val bytes = resp.body?.bytes() ?: ByteArray(0)
                if (bytes.isEmpty()) {
                    return ThumbnailResult.Error("EMPTY_IMAGE", "缩略图数据为空。")
                }
                val width = resp.header(LiteConsoleHeaders.THUMBNAIL_WIDTH)?.toIntOrNull() ?: 0
                val height = resp.header(LiteConsoleHeaders.THUMBNAIL_HEIGHT)?.toIntOrNull() ?: 0
                ThumbnailResult.Success(jpegBytes = bytes, width = width, height = height)
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            ThumbnailResult.Error("NETWORK_ERROR", "获取桌面缩略图失败：${e.message ?: "网络错误"}")
        }
    }

    suspend fun authenticateConsole(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        securityPin: String?,
        controllerDeviceKey: String,
        controllerDeviceName: String? = null,
    ): ConsoleAuthResponse {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val path = "/agent/v1/console/auth"
            val bodyBytes = json.encodeToString(
                ConsoleAuthRequest(
                    securityPin = securityPin,
                    controllerDeviceKey = controllerDeviceKey,
                    controllerDeviceName = controllerDeviceName,
                ),
            ).toByteArray(Charsets.UTF_8)
            val req = buildSignedRequest(
                method = "POST",
                baseUrl = baseUrl,
                path = path,
                bodyBytes = bodyBytes,
                authKey = agentAuthKey,
            )
            clientWithTimeout(DEFAULT_REQUEST_TIMEOUT_SECONDS).newCall(req).awaitResponse().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                val parsed = try {
                    json.decodeFromString<ConsoleAuthResponse>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                if (parsed != null) return parsed
                if (resp.isSuccessful) {
                    ConsoleAuthResponse(ok = true, pinRequired = false)
                } else {
                    val code = when (resp.code) {
                        401 -> LiteConsoleErrorCodes.INVALID_SECURITY_PIN
                        404 -> LiteConsoleErrorCodes.NOT_FOUND
                        501 -> LiteConsoleErrorCodes.NOT_IMPLEMENTED
                        else -> "HTTP_${resp.code}"
                    }
                    ConsoleAuthResponse(
                        ok = false,
                        errorCode = code,
                        error = code,
                        message = extractErrorMessage(bodyStr, resp.code),
                    )
                }
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            ConsoleAuthResponse(
                ok = false,
                errorCode = "NETWORK_ERROR",
                error = "NETWORK_ERROR",
                message = "轻控制台认证失败：${e.message ?: "网络错误"}",
            )
        }
    }

    suspend fun listFiles(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        path: String? = null,
        consoleToken: String? = null,
        controllerDeviceKey: String? = null,
    ): AgentFileListResult {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val routePath = "/agent/v1/files/list"
            val query = path?.takeIf { it.isNotBlank() }?.let { "path=${urlEncode(it)}" }
            val req = buildSignedRequest(
                method = "GET",
                baseUrl = baseUrl,
                path = routePath,
                query = query,
                bodyBytes = ByteArray(0),
                authKey = agentAuthKey,
                consoleToken = consoleToken,
                controllerDeviceKey = controllerDeviceKey,
            )
            clientWithTimeout(15.0).newCall(req).awaitResponse().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                val parsed = try {
                    json.decodeFromString<RemoteFileListResponse>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                val code = parsed?.effectiveErrorCode
                val isPinError = resp.code == 401 && (
                    code == null ||
                        code == LiteConsoleErrorCodes.CONSOLE_PIN_REQUIRED ||
                        code == LiteConsoleErrorCodes.CONSOLE_TOKEN_INVALID
                    )
                val isDisabled = resp.code == 403 && code == LiteConsoleErrorCodes.FEATURE_DISABLED
                val isUnsupported = resp.code == 501 ||
                    (resp.code == 404 && (code == null || code == LiteConsoleErrorCodes.NOT_FOUND))

                if (!resp.isSuccessful || parsed == null || !parsed.ok) {
                    return AgentFileListResult(
                        ok = false,
                        response = parsed,
                        errorCode = code ?: "HTTP_${resp.code}",
                        error = parsed?.message ?: extractErrorMessage(bodyStr, resp.code),
                        statusCode = resp.code,
                        requiresConsolePin = isPinError,
                        featureDisabled = isDisabled,
                        unsupported = isUnsupported,
                    )
                }
                AgentFileListResult(
                    ok = true,
                    response = parsed,
                    statusCode = resp.code,
                )
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            AgentFileListResult(
                ok = false,
                errorCode = "NETWORK_ERROR",
                error = "获取远程目录列表失败：${e.message ?: "网络错误"}",
            )
        }
    }

    suspend fun uploadFileChunked(
        context: Context,
        uri: Uri,
        fileName: String,
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        destinationDir: String? = null,
        chunkSize: Int = LiteConsolePolicy.DEFAULT_CHUNK_SIZE_BYTES,
        overwrite: Boolean = false,
        consoleToken: String? = null,
        controllerDeviceKey: String? = null,
        onProgress: (UploadProgress) -> Unit = {},
    ): ChunkedUploadResult = uploadStreamChunked(
        targetHost = targetHost,
        agentPort = agentPort,
        agentAuthKey = agentAuthKey,
        fileName = fileName,
        destinationDir = destinationDir,
        chunkSize = chunkSize,
        overwrite = overwrite,
        consoleToken = consoleToken,
        controllerDeviceKey = controllerDeviceKey,
        openInputStream = {
            context.contentResolver.openInputStream(uri)
                ?: throw IOException("无法打开所选文件的内容流。")
        },
        onProgress = onProgress,
    )

    suspend fun uploadStreamChunked(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        fileName: String,
        destinationDir: String? = null,
        chunkSize: Int = LiteConsolePolicy.DEFAULT_CHUNK_SIZE_BYTES,
        overwrite: Boolean = false,
        consoleToken: String? = null,
        controllerDeviceKey: String? = null,
        openInputStream: () -> InputStream,
        onProgress: (UploadProgress) -> Unit = {},
    ): ChunkedUploadResult = withContext(Dispatchers.IO) {
        val sanitizedName = LiteConsolePolicy.sanitizeFileName(fileName)
        val requestedChunkSize = LiteConsolePolicy.normalizeChunkSize(chunkSize)

        try {
            // Pass 1: streaming SHA-256 + exact byte count (constant memory for GB-scale files).
            onProgress(UploadProgress(0L, 0L, 0, 0, "hashing"))
            val (totalBytes, fileSha256) = computeStreamSizeAndSha256(openInputStream)
            if (totalBytes > LiteConsolePolicy.MAX_CHUNKED_UPLOAD_BYTES) {
                return@withContext ChunkedUploadResult(
                    ok = false,
                    errorCode = LiteConsoleErrorCodes.PAYLOAD_TOO_LARGE,
                    error = "文件超过分片上传上限（64 GiB）。",
                    statusCode = 413,
                )
            }

            val baseUrl = buildBaseUrl(targetHost, agentPort)

            // Step 1: POST /agent/v1/files/upload/init
            val initBodyBytes = json.encodeToString(
                ChunkUploadInitRequest(
                    destinationDir = destinationDir?.takeIf { it.isNotBlank() },
                    fileName = sanitizedName,
                    totalBytes = totalBytes,
                    sha256 = fileSha256,
                    chunkSize = requestedChunkSize,
                    overwrite = overwrite,
                ),
            ).toByteArray(Charsets.UTF_8)
            val initReq = buildSignedRequest(
                method = "POST",
                baseUrl = baseUrl,
                path = "/agent/v1/files/upload/init",
                bodyBytes = initBodyBytes,
                authKey = agentAuthKey,
                consoleToken = consoleToken,
                controllerDeviceKey = controllerDeviceKey,
            )

            val initResp: ChunkUploadInitResponse
            val initStatusCode: Int
            clientWithTimeout(20.0).newCall(initReq).awaitResponse().use { resp ->
                initStatusCode = resp.code
                val bodyStr = resp.body?.string().orEmpty()
                val parsed = try {
                    json.decodeFromString<ChunkUploadInitResponse>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                if (!resp.isSuccessful || parsed == null || !parsed.ok || parsed.uploadId.isNullOrBlank()) {
                    val code = parsed?.effectiveErrorCode
                    return@withContext ChunkedUploadResult(
                        ok = false,
                        errorCode = code ?: "HTTP_$initStatusCode",
                        error = parsed?.message ?: extractErrorMessage(bodyStr, initStatusCode),
                        statusCode = initStatusCode,
                        requiresConsolePin = initStatusCode == 401 && (
                            code == null ||
                                code == LiteConsoleErrorCodes.CONSOLE_PIN_REQUIRED ||
                                code == LiteConsoleErrorCodes.CONSOLE_TOKEN_INVALID
                            ),
                        featureDisabled = initStatusCode == 403 && code == LiteConsoleErrorCodes.FEATURE_DISABLED,
                        unsupported = initStatusCode == 501 ||
                            (initStatusCode == 404 && (code == null || code == LiteConsoleErrorCodes.NOT_FOUND)),
                    )
                }
                initResp = parsed
            }

            val uploadId = initResp.uploadId!!
            val effectiveChunkSize = initResp.chunkSize.takeIf { it > 0 } ?: requestedChunkSize
            val totalChunks = if (initResp.totalChunks > 0 || totalBytes == 0L) {
                initResp.totalChunks
            } else {
                LiteConsolePolicy.calculateTotalChunks(totalBytes, effectiveChunkSize)
            }
            val receivedSet = initResp.receivedChunkIndices.toSet()

            var skippedChunks = 0
            var uploadedChunks = 0
            var bytesTransferred = 0L
            for (idx in receivedSet) {
                if (idx in 0 until totalChunks) {
                    val (_, len) = LiteConsolePolicy.calculateChunkOffsetAndLength(idx, totalBytes, effectiveChunkSize)
                    bytesTransferred += len.toLong()
                }
            }
            onProgress(UploadProgress(bytesTransferred, totalBytes, receivedSet.size, totalChunks, "uploading"))

            // Step 2: PUT /agent/v1/files/upload/chunk?uploadId=...&index=... for missing chunks
            if (totalChunks > 0 && receivedSet.size < totalChunks) {
                val chunkBuf = ByteArray(effectiveChunkSize)
                val uploadClient = clientWithTimeout(DEFAULT_UPLOAD_TIMEOUT_SECONDS)
                val encodedUploadId = urlEncode(uploadId)

                openInputStream().use { input ->
                    for (chunkIndex in 0 until totalChunks) {
                        currentCoroutineContext().ensureActive()
                        val (_, expectedLen) = LiteConsolePolicy.calculateChunkOffsetAndLength(
                            index = chunkIndex,
                            totalBytes = totalBytes,
                            chunkSize = effectiveChunkSize,
                        )
                        if (expectedLen <= 0) break

                        if (chunkIndex in receivedSet) {
                            skipExact(input, expectedLen.toLong())
                            skippedChunks += 1
                            continue
                        }

                        readExact(input, chunkBuf, expectedLen)
                        val chunkSha256 = sha256HexSlice(chunkBuf, expectedLen)
                        val ts = System.currentTimeMillis() / 1000L
                        val nonce = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(12))
                        val chunkPath = "/agent/v1/files/upload/chunk"
                        val sig = AgentHmacAuth.computeSignatureFromBodyHash(
                            authKey = agentAuthKey,
                            method = "PUT",
                            path = chunkPath,
                            timestamp = ts,
                            nonce = nonce,
                            bodySha256Hex = chunkSha256,
                        )

                        val chunkReqBuilder = Request.Builder()
                            .url("$baseUrl$chunkPath?uploadId=$encodedUploadId&index=$chunkIndex")
                            .put(chunkBuf.toRequestBody(OCTET_STREAM_MEDIA_TYPE, 0, expectedLen))
                            .header(AgentHmacAuth.HEADER_TIMESTAMP, ts.toString())
                            .header(AgentHmacAuth.HEADER_NONCE, nonce)
                            .header(AgentHmacAuth.HEADER_SIGNATURE, sig)
                            .header(LiteConsoleHeaders.CHUNK_SHA256, chunkSha256)
                        applyConsoleAuthHeaders(chunkReqBuilder, consoleToken, controllerDeviceKey)

                        uploadClient.newCall(chunkReqBuilder.build()).awaitResponse().use { resp ->
                            val bodyStr = resp.body?.string().orEmpty()
                            val parsed = try {
                                json.decodeFromString<ChunkUploadChunkResponse>(bodyStr)
                            } catch (_: Exception) {
                                null
                            }
                            if (!resp.isSuccessful || (parsed != null && !parsed.ok)) {
                                val code = parsed?.effectiveErrorCode
                                return@withContext ChunkedUploadResult(
                                    ok = false,
                                    uploadId = uploadId,
                                    skippedChunks = skippedChunks,
                                    uploadedChunks = uploadedChunks,
                                    errorCode = code ?: "HTTP_${resp.code}",
                                    error = parsed?.message ?: extractErrorMessage(bodyStr, resp.code),
                                    statusCode = resp.code,
                                    requiresConsolePin = resp.code == 401,
                                    featureDisabled = resp.code == 403 && code == LiteConsoleErrorCodes.FEATURE_DISABLED,
                                )
                            }
                        }

                        uploadedChunks += 1
                        bytesTransferred = (bytesTransferred + expectedLen.toLong()).coerceAtMost(totalBytes)
                        onProgress(
                            UploadProgress(
                                bytesTransferred = bytesTransferred,
                                totalBytes = totalBytes,
                                chunkIndex = chunkIndex + 1,
                                totalChunks = totalChunks,
                                phase = "uploading",
                            ),
                        )
                    }
                }
            } else {
                skippedChunks = totalChunks
            }

            // Step 3: POST /agent/v1/files/upload/commit
            currentCoroutineContext().ensureActive()
            onProgress(UploadProgress(totalBytes, totalBytes, totalChunks, totalChunks, "committing"))
            val commitBodyBytes = json.encodeToString(ChunkUploadCommitRequest(uploadId = uploadId))
                .toByteArray(Charsets.UTF_8)
            val commitReq = buildSignedRequest(
                method = "POST",
                baseUrl = baseUrl,
                path = "/agent/v1/files/upload/commit",
                bodyBytes = commitBodyBytes,
                authKey = agentAuthKey,
                consoleToken = consoleToken,
                controllerDeviceKey = controllerDeviceKey,
            )

            clientWithTimeout(DEFAULT_UPLOAD_TIMEOUT_SECONDS).newCall(commitReq).awaitResponse().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                val parsed = try {
                    json.decodeFromString<ChunkUploadCommitResponse>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                if (!resp.isSuccessful || parsed == null || !parsed.ok) {
                    val code = parsed?.effectiveErrorCode
                    return@withContext ChunkedUploadResult(
                        ok = false,
                        uploadId = uploadId,
                        skippedChunks = skippedChunks,
                        uploadedChunks = uploadedChunks,
                        errorCode = code ?: "HTTP_${resp.code}",
                        error = parsed?.message ?: extractErrorMessage(bodyStr, resp.code),
                        statusCode = resp.code,
                        requiresConsolePin = resp.code == 401,
                        featureDisabled = resp.code == 403 && code == LiteConsoleErrorCodes.FEATURE_DISABLED,
                    )
                }
                onProgress(UploadProgress(totalBytes, totalBytes, totalChunks, totalChunks, "done"))
                ChunkedUploadResult(
                    ok = true,
                    savedPath = parsed.savedPath,
                    fileName = parsed.fileName ?: sanitizedName,
                    sizeBytes = if (parsed.sizeBytes > 0L) parsed.sizeBytes else totalBytes,
                    sha256 = parsed.sha256 ?: fileSha256,
                    uploadId = uploadId,
                    skippedChunks = skippedChunks,
                    uploadedChunks = uploadedChunks,
                    statusCode = resp.code,
                )
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            ChunkedUploadResult(
                ok = false,
                errorCode = "UPLOAD_FAILED",
                error = "分片上传失败：${e.message ?: "网络或读取错误"}",
            )
        }
    }

    suspend fun downloadFileResumable(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        remotePath: String,
        targetFile: File,
        consoleToken: String? = null,
        controllerDeviceKey: String? = null,
        onProgress: (DownloadProgress) -> Unit = {},
    ): FileDownloadResult = withContext(Dispatchers.IO) {
        targetFile.parentFile?.mkdirs()
        val existingBytes = if (targetFile.exists() && targetFile.isFile) targetFile.length().coerceAtLeast(0L) else 0L
        downloadFileResumableInternal(
            targetHost = targetHost,
            agentPort = agentPort,
            agentAuthKey = agentAuthKey,
            remotePath = remotePath,
            resumeFromBytes = existingBytes,
            consoleToken = consoleToken,
            controllerDeviceKey = controllerDeviceKey,
            openOutputStream = { append -> FileOutputStream(targetFile, append) },
            onProgress = onProgress,
        )
    }

    suspend fun downloadFileResumableToStream(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        remotePath: String,
        outputStream: OutputStream,
        resumeFromBytes: Long = 0L,
        consoleToken: String? = null,
        controllerDeviceKey: String? = null,
        onProgress: (DownloadProgress) -> Unit = {},
    ): FileDownloadResult = withContext(Dispatchers.IO) {
        downloadFileResumableInternal(
            targetHost = targetHost,
            agentPort = agentPort,
            agentAuthKey = agentAuthKey,
            remotePath = remotePath,
            resumeFromBytes = resumeFromBytes.coerceAtLeast(0L),
            consoleToken = consoleToken,
            controllerDeviceKey = controllerDeviceKey,
            openOutputStream = { outputStream },
            closeStreamAfterWrite = false,
            onProgress = onProgress,
        )
    }

    private suspend fun downloadFileResumableInternal(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        remotePath: String,
        resumeFromBytes: Long,
        consoleToken: String?,
        controllerDeviceKey: String?,
        openOutputStream: (append: Boolean) -> OutputStream,
        closeStreamAfterWrite: Boolean = true,
        onProgress: (DownloadProgress) -> Unit,
    ): FileDownloadResult {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val routePath = "/agent/v1/files/download"
            val signed = buildSignedRequest(
                method = "GET",
                baseUrl = baseUrl,
                path = routePath,
                query = "path=${urlEncode(remotePath)}",
                bodyBytes = ByteArray(0),
                authKey = agentAuthKey,
                consoleToken = consoleToken,
                controllerDeviceKey = controllerDeviceKey,
            )
            val reqBuilder = signed.newBuilder()
            if (resumeFromBytes > 0L) {
                LiteConsolePolicy.buildHttpRangeHeader(resumeFromBytes)?.let {
                    reqBuilder.header("Range", it)
                }
            }

            val downloadClient = client.newBuilder()
                .connectTimeout(15, TimeUnit.SECONDS)
                .readTimeout(120, TimeUnit.SECONDS)
                .writeTimeout(30, TimeUnit.SECONDS)
                .build()

            downloadClient.newCall(reqBuilder.build()).awaitResponse().use { resp ->
                if (resp.code == 416) {
                    val totalFromRange = LiteConsolePolicy.parseContentRangeTotalBytes(resp.header("Content-Range"))
                    if (totalFromRange != null && resumeFromBytes == totalFromRange) {
                        onProgress(DownloadProgress(totalFromRange, totalFromRange))
                        return FileDownloadResult(
                            ok = true,
                            bytesDownloaded = 0L,
                            totalBytes = totalFromRange,
                            resumedFromBytes = resumeFromBytes,
                            statusCode = 200,
                        )
                    }
                    val bodyStr = resp.body?.string().orEmpty()
                    return FileDownloadResult(
                        ok = false,
                        errorCode = LiteConsoleErrorCodes.RANGE_NOT_SATISFIABLE,
                        error = extractErrorMessage(bodyStr, resp.code),
                        statusCode = resp.code,
                    )
                }

                if (!resp.isSuccessful && resp.code != 206) {
                    val bodyStr = resp.body?.string().orEmpty()
                    val (code, msg) = parseLiteError(bodyStr)
                    return FileDownloadResult(
                        ok = false,
                        errorCode = code ?: "HTTP_${resp.code}",
                        error = msg ?: extractErrorMessage(bodyStr, resp.code),
                        statusCode = resp.code,
                        requiresConsolePin = resp.code == 401,
                        featureDisabled = resp.code == 403 && code == LiteConsoleErrorCodes.FEATURE_DISABLED,
                        unsupported = resp.code == 501 ||
                            (resp.code == 404 && (code == null || code == LiteConsoleErrorCodes.NOT_FOUND)),
                    )
                }

                val isPartial = resp.code == 206 && resumeFromBytes > 0L
                val startOffset = if (isPartial) resumeFromBytes else 0L
                val contentLength = resp.body?.contentLength()?.takeIf { it >= 0L } ?: -1L
                val headerFileSize = resp.header(LiteConsoleHeaders.FILE_SIZE)?.toLongOrNull()
                val rangeTotal = LiteConsolePolicy.parseContentRangeTotalBytes(resp.header("Content-Range"))
                val totalBytes = headerFileSize
                    ?: rangeTotal
                    ?: if (contentLength >= 0L) startOffset + contentLength else 0L

                val bodyStream = resp.body?.byteStream()
                    ?: return FileDownloadResult(
                        ok = false,
                        errorCode = "EMPTY_RESPONSE",
                        error = "下载响应流为空。",
                        statusCode = resp.code,
                    )

                var downloadedInThisCall = 0L
                val buf = ByteArray(64 * 1024)
                val out = openOutputStream(isPartial)
                try {
                    bodyStream.use { input ->
                        while (true) {
                            currentCoroutineContext().ensureActive()
                            val read = input.read(buf)
                            if (read <= 0) break
                            out.write(buf, 0, read)
                            downloadedInThisCall += read.toLong()
                            onProgress(
                                DownloadProgress(
                                    bytesReceived = startOffset + downloadedInThisCall,
                                    totalBytes = totalBytes,
                                ),
                            )
                        }
                    }
                    out.flush()
                } finally {
                    if (closeStreamAfterWrite) {
                        try {
                            out.close()
                        } catch (_: Throwable) {
                        }
                    }
                }

                val finalTotal = if (totalBytes > 0L) totalBytes else startOffset + downloadedInThisCall
                onProgress(DownloadProgress(startOffset + downloadedInThisCall, finalTotal))
                FileDownloadResult(
                    ok = true,
                    bytesDownloaded = downloadedInThisCall,
                    totalBytes = finalTotal,
                    resumedFromBytes = startOffset,
                    statusCode = resp.code,
                )
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            FileDownloadResult(
                ok = false,
                errorCode = "DOWNLOAD_FAILED",
                error = "下载文件失败：${e.message ?: "网络错误"}",
            )
        }
    }

    suspend fun listProcesses(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        consoleToken: String? = null,
        controllerDeviceKey: String? = null,
    ): AgentProcessListResult {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val req = buildSignedRequest(
                method = "GET",
                baseUrl = baseUrl,
                path = "/agent/v1/processes",
                bodyBytes = ByteArray(0),
                authKey = agentAuthKey,
                consoleToken = consoleToken,
                controllerDeviceKey = controllerDeviceKey,
            )
            clientWithTimeout(12.0).newCall(req).awaitResponse().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                val parsed = try {
                    json.decodeFromString<RemoteProcessListResponse>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                val code = parsed?.effectiveErrorCode
                if (!resp.isSuccessful || parsed == null || !parsed.ok) {
                    return AgentProcessListResult(
                        ok = false,
                        errorCode = code ?: "HTTP_${resp.code}",
                        error = parsed?.message ?: extractErrorMessage(bodyStr, resp.code),
                        statusCode = resp.code,
                        requiresConsolePin = resp.code == 401,
                        featureDisabled = resp.code == 403 && code == LiteConsoleErrorCodes.FEATURE_DISABLED,
                        unsupported = resp.code == 501 ||
                            (resp.code == 404 && (code == null || code == LiteConsoleErrorCodes.NOT_FOUND)),
                    )
                }
                val normalized = parsed.processes.map { proc ->
                    proc.copy(
                        isProtected = proc.isProtected || LiteConsolePolicy.isProtectedProcess(proc.name, proc.pid),
                    )
                }
                AgentProcessListResult(ok = true, processes = normalized, statusCode = resp.code)
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            AgentProcessListResult(
                ok = false,
                errorCode = "NETWORK_ERROR",
                error = "获取进程列表失败：${e.message ?: "网络错误"}",
            )
        }
    }

    suspend fun killProcess(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        pid: Int,
        force: Boolean = false,
        consoleToken: String? = null,
        controllerDeviceKey: String? = null,
    ): AgentProcessKillResult {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val bodyBytes = json.encodeToString(RemoteProcessKillRequest(pid = pid, force = force))
                .toByteArray(Charsets.UTF_8)
            val req = buildSignedRequest(
                method = "POST",
                baseUrl = baseUrl,
                path = "/agent/v1/processes/kill",
                bodyBytes = bodyBytes,
                authKey = agentAuthKey,
                consoleToken = consoleToken,
                controllerDeviceKey = controllerDeviceKey,
            )
            clientWithTimeout(10.0).newCall(req).awaitResponse().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                val parsed = try {
                    json.decodeFromString<RemoteProcessKillResponse>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                val code = parsed?.effectiveErrorCode
                if (!resp.isSuccessful || parsed == null || !parsed.ok) {
                    return AgentProcessKillResult(
                        ok = false,
                        pid = pid,
                        errorCode = code ?: "HTTP_${resp.code}",
                        error = parsed?.message ?: extractErrorMessage(bodyStr, resp.code),
                        message = parsed?.message ?: extractErrorMessage(bodyStr, resp.code),
                        statusCode = resp.code,
                        requiresConsolePin = resp.code == 401,
                        featureDisabled = resp.code == 403 && code == LiteConsoleErrorCodes.FEATURE_DISABLED,
                        unsupported = resp.code == 501 ||
                            (resp.code == 404 && (code == null || code == LiteConsoleErrorCodes.NOT_FOUND)),
                    )
                }
                AgentProcessKillResult(
                    ok = true,
                    pid = parsed.pid.takeIf { it > 0 } ?: pid,
                    message = parsed.message ?: "已终止进程。",
                    statusCode = resp.code,
                )
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            AgentProcessKillResult(
                ok = false,
                pid = pid,
                errorCode = "NETWORK_ERROR",
                error = "终止进程失败：${e.message ?: "网络错误"}",
                message = "终止进程失败：${e.message ?: "网络错误"}",
            )
        }
    }

    fun openTerminalWebSocket(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        cols: Int = LiteConsolePolicy.DEFAULT_TERMINAL_COLS,
        rows: Int = LiteConsolePolicy.DEFAULT_TERMINAL_ROWS,
        consoleToken: String? = null,
        controllerDeviceKey: String? = null,
        listener: TerminalSessionListener,
    ): TerminalWebSocketHandle {
        val (normCols, normRows) = LiteConsolePolicy.normalizeTerminalSize(cols, rows)
        val formattedHost = DeviceProfile.formatHostForUri(targetHost)
        val path = "/agent/v1/terminal/ws"
        val ts = System.currentTimeMillis() / 1000L
        val nonce = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(12))
        val sig = AgentHmacAuth.computeSignature(
            authKey = agentAuthKey,
            method = "GET",
            path = path,
            timestamp = ts,
            nonce = nonce,
            body = ByteArray(0),
        )

        val queryParts = mutableListOf(
            "cols=$normCols",
            "rows=$normRows",
            "ts=$ts",
            "nonce=${urlEncode(nonce)}",
            "sig=$sig",
        )
        if (!consoleToken.isNullOrBlank()) {
            queryParts.add("consoleToken=${urlEncode(consoleToken)}")
        }
        if (!controllerDeviceKey.isNullOrBlank()) {
            queryParts.add("deviceKey=${urlEncode(controllerDeviceKey)}")
        }
        val wsUrl = "ws://$formattedHost:$agentPort$path?${queryParts.joinToString("&")}"

        val reqBuilder = Request.Builder()
            .url(wsUrl)
            .header(AgentHmacAuth.HEADER_TIMESTAMP, ts.toString())
            .header(AgentHmacAuth.HEADER_NONCE, nonce)
            .header(AgentHmacAuth.HEADER_SIGNATURE, sig)
        applyConsoleAuthHeaders(reqBuilder, consoleToken, controllerDeviceKey)

        val wsClient = client.newBuilder()
            .connectTimeout(10, TimeUnit.SECONDS)
            .readTimeout(0, TimeUnit.MILLISECONDS)
            .writeTimeout(15, TimeUnit.SECONDS)
            .pingInterval(20, TimeUnit.SECONDS)
            .build()

        val ws = wsClient.newWebSocket(
            reqBuilder.build(),
            object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: Response) {
                    listener.onOpen()
                }

                override fun onMessage(webSocket: WebSocket, text: String) {
                    val parsed = try {
                        json.decodeFromString<TerminalMessage>(text)
                    } catch (_: Exception) {
                        TerminalMessage(type = TerminalMessageTypes.OUTPUT, data = text)
                    }
                    listener.onMessage(parsed)
                }

                override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                    try {
                        webSocket.close(code, reason)
                    } catch (_: Throwable) {
                    }
                }

                override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                    listener.onClosed(code, reason)
                }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                    val statusCode = response?.code ?: 0
                    val bodyStr = try {
                        response?.body?.string().orEmpty()
                    } catch (_: Throwable) {
                        ""
                    }
                    val (parsedCode, parsedMsg) = parseLiteError(bodyStr)
                    val code = parsedCode ?: when (statusCode) {
                        401 -> LiteConsoleErrorCodes.CONSOLE_PIN_REQUIRED
                        403 -> LiteConsoleErrorCodes.FEATURE_DISABLED
                        404 -> LiteConsoleErrorCodes.NOT_FOUND
                        501 -> LiteConsoleErrorCodes.NOT_IMPLEMENTED
                        503 -> LiteConsoleErrorCodes.TOO_MANY_SESSIONS
                        else -> "WS_ERROR"
                    }
                    val message = parsedMsg ?: when (statusCode) {
                        403 -> "被控端未开启「迷你终端」开关，请在被控端设置中显式开启后再试。"
                        401 -> "需要验证轻控制台安全密码。"
                        404, 501 -> "目标节点暂不支持迷你终端。"
                        503 -> "被控端终端会话数已达上限，请稍后再试。"
                        else -> "终端连接失败：${t.message ?: "网络异常"}"
                    }
                    listener.onFailure(statusCode, code, message)
                }
            },
        )
        return TerminalWebSocketHandle(ws, json)
    }

    private suspend inline fun <reified P, reified R> sendSignedJson(
        method: String,
        targetHost: String,
        agentPort: Int,
        path: String,
        payload: P?,
        agentAuthKey: String,
        timeoutSeconds: Double,
    ): Triple<Boolean, R?, String?> {
        return try {
            val baseUrl = buildBaseUrl(targetHost, agentPort)
            val bodyBytes = if (payload != null) {
                json.encodeToString(payload).toByteArray(Charsets.UTF_8)
            } else {
                ByteArray(0)
            }
            val req = buildSignedRequest(
                method = method,
                baseUrl = baseUrl,
                path = path,
                bodyBytes = bodyBytes,
                authKey = agentAuthKey,
            )
            clientWithTimeout(timeoutSeconds).newCall(req).awaitResponse().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                val parsed = try {
                    json.decodeFromString<R>(bodyStr)
                } catch (_: Exception) {
                    null
                }
                if (!resp.isSuccessful) {
                    return Triple(false, parsed, extractErrorMessage(bodyStr, resp.code))
                }
                if (parsed != null) {
                    Triple(true, parsed, null)
                } else {
                    Triple(false, null, "目标节点返回了无效的响应数据。")
                }
            }
        } catch (e: Exception) {
            Triple(false, null, "请求节点接口失败：${e.message ?: "网络错误"}")
        }
    }

    private fun clientWithTimeout(timeoutSeconds: Double): OkHttpClient {
        val ms = (timeoutSeconds * 1000.0).roundToLong().coerceAtLeast(500L)
        if (ms == DEFAULT_REQUEST_TIMEOUT_MS) return client
        return client.newBuilder()
            .connectTimeout(ms, TimeUnit.MILLISECONDS)
            .readTimeout(ms, TimeUnit.MILLISECONDS)
            .writeTimeout(ms, TimeUnit.MILLISECONDS)
            .build()
    }

    private fun buildBaseUrl(targetHost: String, agentPort: Int): String {
        val formattedHost = DeviceProfile.formatHostForUri(targetHost)
        return "http://$formattedHost:$agentPort"
    }

    private fun buildSignedRequest(
        method: String,
        baseUrl: String,
        path: String,
        bodyBytes: ByteArray,
        authKey: String,
        query: String? = null,
        consoleToken: String? = null,
        controllerDeviceKey: String? = null,
    ): Request {
        val ts = System.currentTimeMillis() / 1000L
        val nonce = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(12))
        // Canonical HMAC string ALWAYS signs PATH_WITHOUT_QUERY.
        val sig = AgentHmacAuth.computeSignature(
            authKey = authKey,
            method = method,
            path = path,
            timestamp = ts,
            nonce = nonce,
            body = bodyBytes,
        )

        val fullUrl = if (!query.isNullOrEmpty()) "$baseUrl$path?$query" else "$baseUrl$path"
        val builder = Request.Builder()
            .url(fullUrl)
            .header(AgentHmacAuth.HEADER_TIMESTAMP, ts.toString())
            .header(AgentHmacAuth.HEADER_NONCE, nonce)
            .header(AgentHmacAuth.HEADER_SIGNATURE, sig)
        applyConsoleAuthHeaders(builder, consoleToken, controllerDeviceKey)

        when (method.uppercase()) {
            "GET" -> builder.get()
            "POST" -> {
                val media = if (bodyBytes.isNotEmpty()) JSON_MEDIA_TYPE else null
                builder.post(bodyBytes.toRequestBody(media))
            }
            else -> {
                val media = if (bodyBytes.isNotEmpty()) JSON_MEDIA_TYPE else null
                builder.method(method.uppercase(), bodyBytes.toRequestBody(media))
            }
        }
        return builder.build()
    }

    private fun applyConsoleAuthHeaders(
        builder: Request.Builder,
        consoleToken: String?,
        controllerDeviceKey: String?,
    ) {
        if (!consoleToken.isNullOrBlank()) {
            builder.header(LiteConsoleHeaders.CONSOLE_TOKEN, consoleToken)
        }
        if (!controllerDeviceKey.isNullOrBlank()) {
            builder.header(LiteConsoleHeaders.DEVICE_KEY, controllerDeviceKey)
        }
    }

    private fun parseLiteError(bodyStr: String): Pair<String?, String?> {
        if (bodyStr.isBlank()) return null to null
        val parsed = try {
            json.decodeFromString<LiteErrorWireDto>(bodyStr)
        } catch (_: Exception) {
            null
        } ?: return null to null
        val code = parsed.errorCode?.takeIf { it.isNotBlank() } ?: parsed.error?.takeIf { it.isNotBlank() }
        val msg = parsed.message?.takeIf { it.isNotBlank() }
        return code to msg
    }

    private fun urlEncode(value: String): String =
        URLEncoder.encode(value, "UTF-8").replace("+", "%20")

    private suspend fun computeStreamSizeAndSha256(openInputStream: () -> InputStream): Pair<Long, String> {
        val digest = MessageDigest.getInstance("SHA-256")
        val buf = ByteArray(64 * 1024)
        var total = 0L
        openInputStream().use { input ->
            while (true) {
                currentCoroutineContext().ensureActive()
                val read = input.read(buf)
                if (read <= 0) break
                digest.update(buf, 0, read)
                total += read.toLong()
            }
        }
        return total to CryptoHexHelpers.toLowerHex(digest.digest())
    }

    private fun sha256HexSlice(data: ByteArray, length: Int): String {
        val digest = MessageDigest.getInstance("SHA-256")
        digest.update(data, 0, length)
        return CryptoHexHelpers.toLowerHex(digest.digest())
    }

    private suspend fun skipExact(input: InputStream, bytesToSkip: Long) {
        var remaining = bytesToSkip
        val discard = ByteArray(minOf(64 * 1024L, remaining).toInt().coerceAtLeast(1))
        while (remaining > 0L) {
            currentCoroutineContext().ensureActive()
            val skipped = input.skip(remaining)
            if (skipped > 0L) {
                remaining -= skipped
                continue
            }
            val toRead = minOf(discard.size.toLong(), remaining).toInt()
            val read = input.read(discard, 0, toRead)
            if (read <= 0) {
                throw IOException("读取本地文件时意外到达流末尾。")
            }
            remaining -= read.toLong()
        }
    }

    private suspend fun readExact(input: InputStream, buffer: ByteArray, expectedLength: Int) {
        var offset = 0
        while (offset < expectedLength) {
            currentCoroutineContext().ensureActive()
            val read = input.read(buffer, offset, expectedLength - offset)
            if (read <= 0) {
                throw IOException("读取本地文件分片时数据不足（预期 $expectedLength 字节，实际 $offset 字节）。")
            }
            offset += read
        }
    }

    @Serializable
    private data class LiteErrorWireDto(
        val ok: Boolean? = null,
        val errorCode: String? = null,
        val error: String? = null,
        val message: String? = null,
    )

    private fun extractErrorMessage(bodyStr: String, statusCode: Int): String {
        val parsed = try {
            json.decodeFromString<AgentPairResponseDto>(bodyStr)
        } catch (_: Exception) {
            null
        }
        if (!parsed?.message.isNullOrEmpty()) {
            return parsed!!.message!!
        }
        return "目标节点返回错误（HTTP $statusCode）。"
    }

    private fun computeStreamingSha256(file: File): String {
        val digest = MessageDigest.getInstance("SHA-256")
        val buf = ByteArray(64 * 1024)
        file.inputStream().use { input ->
            while (true) {
                val read = input.read(buf)
                if (read <= 0) break
                digest.update(buf, 0, read)
            }
        }
        return CryptoHexHelpers.toLowerHex(digest.digest())
    }

    @Serializable
    private class EmptyBody

    companion object {
        const val MAX_UPLOAD_BYTES: Long = 200L * 1024L * 1024L
        private const val DEFAULT_REQUEST_TIMEOUT_SECONDS = 8.0
        private const val DEFAULT_REQUEST_TIMEOUT_MS = 8000L
        private const val DEFAULT_UPLOAD_TIMEOUT_SECONDS = 120.0
        private const val DEFAULT_SSE_READ_TIMEOUT_MS = 45_000L
        private val JSON_MEDIA_TYPE = "application/json; charset=utf-8".toMediaType()
        private val OCTET_STREAM_MEDIA_TYPE = "application/octet-stream".toMediaType()
    }
}
