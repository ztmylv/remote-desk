package com.remotedesk.android

import android.content.Intent
import com.remotedesk.android.models.AgentPeerInfoDto
import com.remotedesk.android.models.HardwareMetricsSnapshot
import com.remotedesk.android.models.LiteConsoleErrorCodes
import com.remotedesk.android.models.LiteConsoleHeaders
import com.remotedesk.android.models.RemoteProcessInfo
import com.remotedesk.android.models.RemoteProcessListResponse
import com.remotedesk.android.models.SyncHealthResponse
import com.remotedesk.android.models.SyncedDeviceInfo
import com.remotedesk.android.models.TerminalMessage
import com.remotedesk.android.models.ThumbnailBlockedReasons
import com.remotedesk.android.models.ThumbnailResult
import com.remotedesk.android.network.AgentPeerClient
import com.remotedesk.android.network.SyncApiClient
import com.remotedesk.android.network.TerminalSessionListener
import com.remotedesk.android.policies.LiteConsolePolicy
import com.remotedesk.android.policies.ProcessSortOrder
import com.remotedesk.android.security.AgentHmacAuth
import com.remotedesk.android.security.CryptoHexHelpers
import kotlinx.coroutines.runBlocking
import kotlinx.serialization.decodeFromString
import kotlinx.serialization.json.Json
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.Request
import okhttp3.Response
import okhttp3.ResponseBody.Companion.toResponseBody
import okio.Buffer
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.File
import java.nio.file.Files
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

class LiteConsoleTest {
    private val host = "127.0.0.1"
    private val port = 47999
    private val authKey = "phase2-lite-console-test-key"
    private val deviceKey = "ctrl-android-01"
    private val json = Json {
        ignoreUnknownKeys = true
        encodeDefaults = true
    }

    // MARK: - 1. hardwareMetrics JSON parsing (full / partial / null / missing)

    @Test
    fun syncModelsParseHardwareMetricsFullPartialNullAndMissing() {
        val fullJson = """
            {
              "id": "dev-1",
              "deviceKey": "key-1",
              "name": "RTX-Workstation",
              "hostname": "RTX-WS",
              "virtualIpv4": "10.144.0.10",
              "isOnline": true,
              "sunshineReady": true,
              "hardwareMetrics": {
                "cpuPercent": 24.5,
                "memoryUsedMb": 12480,
                "memoryTotalMb": 32768,
                "memoryPercent": 38.1,
                "gpuPercent": 15.0,
                "gpuMemoryUsedMb": 2100,
                "gpuMemoryTotalMb": 12288,
                "gpuTempC": 49.0,
                "gpuName": "NVIDIA GeForce RTX 4070",
                "sampledAtUtc": 1735600000,
                "futureMetric": 123
              }
            }
        """.trimIndent()
        val full = json.decodeFromString<SyncedDeviceInfo>(fullJson)
        val hm = full.hardwareMetrics
        assertNotNull(hm)
        assertEquals(24.5, hm!!.cpuPercent!!, 0.01)
        assertEquals(12480L, hm.memoryUsedMb)
        assertEquals(32768L, hm.memoryTotalMb)
        assertEquals(38.1, hm.memoryPercent!!, 0.01)
        assertEquals(15.0, hm.gpuPercent!!, 0.01)
        assertEquals(2100L, hm.gpuMemoryUsedMb)
        assertEquals(12288L, hm.gpuMemoryTotalMb)
        assertEquals(49.0, hm.gpuTempC!!, 0.01)
        assertEquals("NVIDIA GeForce RTX 4070", hm.gpuName)
        assertEquals(1735600000L, hm.sampledAtUtc)

        val partialJson = """
            {
              "id": "dev-2",
              "deviceKey": "key-2",
              "name": "Ubuntu-Box",
              "isOnline": true,
              "hardwareMetrics": {
                "cpuPercent": 62.0,
                "memoryPercent": 71.2
              }
            }
        """.trimIndent()
        val partial = json.decodeFromString<SyncedDeviceInfo>(partialJson)
        assertNotNull(partial.hardwareMetrics)
        assertEquals(62.0, partial.hardwareMetrics!!.cpuPercent!!, 0.01)
        assertEquals(71.2, partial.hardwareMetrics!!.memoryPercent!!, 0.01)
        assertNull(partial.hardwareMetrics!!.gpuPercent)
        assertNull(partial.hardwareMetrics!!.gpuTempC)

        val nullJson = """
            {
              "id": "dev-3",
              "deviceKey": "key-3",
              "name": "Null-Metrics",
              "hardwareMetrics": null
            }
        """.trimIndent()
        assertNull(json.decodeFromString<SyncedDeviceInfo>(nullJson).hardwareMetrics)

        val legacyJson = """
            {
              "id": "dev-4",
              "deviceKey": "key-4",
              "name": "Legacy-Host"
            }
        """.trimIndent()
        assertNull(json.decodeFromString<SyncedDeviceInfo>(legacyJson).hardwareMetrics)

        val healthNew = json.decodeFromString<SyncHealthResponse>(
            """{"ok":true,"version":"1.2.0","registrationMode":"invite","supportsControllerNodes":true,"supportsHardwareMetrics":true}""",
        )
        assertEquals(true, healthNew.supportsHardwareMetrics)

        val healthLegacy = json.decodeFromString<SyncHealthResponse>(
            """{"ok":true,"version":"1.1.0","registrationMode":"invite"}""",
        )
        assertNull(healthLegacy.supportsHardwareMetrics)
    }

    @Test
    fun syncApiClientParsesDevicesWithHardwareMetricsAndBackwardCompat() = runBlocking {
        val mockClient = OkHttpClient.Builder().addInterceptor { chain ->
            val body = """
                {
                  "devices": [
                    {
                      "id": "1",
                      "deviceKey": "pc-a",
                      "name": "PC-A",
                      "isOnline": true,
                      "hardwareMetrics": { "cpuPercent": 12.3, "gpuTempC": 55.0 }
                    },
                    {
                      "id": "2",
                      "deviceKey": "pc-b",
                      "name": "Legacy-PC",
                      "isOnline": false
                    }
                  ],
                  "serverTimeUtc": 1735600100
                }
            """.trimIndent()
            Response.Builder()
                .protocol(Protocol.HTTP_1_1)
                .request(chain.request())
                .code(200)
                .message("OK")
                .body(body.toResponseBody("application/json".toMediaType()))
                .build()
        }.build()

        val api = SyncApiClient(customClient = mockClient)
        val res = api.getDevices("https://sync.example.com", "tok", null)
        assertEquals(2, res.devices.size)
        assertEquals(12.3, res.devices[0].hardwareMetrics!!.cpuPercent!!, 0.01)
        assertEquals(55.0, res.devices[0].hardwareMetrics!!.gpuTempC!!, 0.01)
        assertNull(res.devices[1].hardwareMetrics)
    }

    @Test
    fun sanitizeHardwareMetricsClampsAndStripsControlChars() {
        val raw = HardwareMetricsSnapshot(
            cpuPercent = 142.87,
            memoryUsedMb = -5L,
            memoryTotalMb = 32768L,
            gpuTempC = 250.4,
            gpuName = "RTX\u0007 4090\n",
        )
        val cleaned = LiteConsolePolicy.sanitizeHardwareMetrics(raw)
        assertNotNull(cleaned)
        assertEquals(100.0, cleaned!!.cpuPercent!!, 0.01)
        assertNull(cleaned.memoryUsedMb)
        assertEquals(32768L, cleaned.memoryTotalMb)
        assertEquals(200.0, cleaned.gpuTempC!!, 0.01)
        assertEquals("RTX 4090", cleaned.gpuName)
    }

    // MARK: - 2. LiteConsolePolicy protected process whitelist, filename sanitization, chunking & Range

    @Test
    fun protectedProcessWhitelistMatchesCSharpPolicyAcrossPlatforms() {
        // PID <= 4 and selfPid
        assertTrue(LiteConsolePolicy.isProtectedProcess("anything", 0))
        assertTrue(LiteConsolePolicy.isProtectedProcess("anything", 4))
        assertTrue(LiteConsolePolicy.isProtectedProcess("myapp", 1234, selfPid = 1234))

        // RemoteDesk & core engines
        assertTrue(LiteConsolePolicy.isProtectedProcess("RemoteDesk.exe", 5000))
        assertTrue(LiteConsolePolicy.isProtectedProcess("C:\\Program Files\\RemoteDesk\\easytier-core.exe", 5001))
        assertTrue(LiteConsolePolicy.isProtectedProcess("/usr/bin/sunshine", 5002))
        assertTrue(LiteConsolePolicy.isProtectedProcess("remotedesk-session-bridge", 5003))

        // Windows core
        assertTrue(LiteConsolePolicy.isProtectedProcess("LSASS.EXE", 600))
        assertTrue(LiteConsolePolicy.isProtectedProcess("C:\\Windows\\System32\\csrss.exe", 601))
        assertTrue(LiteConsolePolicy.isProtectedProcess("explorer.exe", 602))
        assertTrue(LiteConsolePolicy.isProtectedProcess("dwm", 603))

        // Linux core
        assertTrue(LiteConsolePolicy.isProtectedProcess("/usr/lib/systemd/systemd", 700))
        assertTrue(LiteConsolePolicy.isProtectedProcess("gnome-shell", 701))
        assertTrue(LiteConsolePolicy.isProtectedProcess("sshd", 702))

        // macOS core
        assertTrue(LiteConsolePolicy.isProtectedProcess("WindowServer", 800))
        assertTrue(LiteConsolePolicy.isProtectedProcess("launchd", 801))
        assertTrue(LiteConsolePolicy.isProtectedProcess("Finder", 802))

        // Normal user processes should NOT be protected
        assertFalse(LiteConsolePolicy.isProtectedProcess("python.exe", 14520))
        assertFalse(LiteConsolePolicy.isProtectedProcess("chrome", 14521))
        assertFalse(LiteConsolePolicy.isProtectedProcess("node", 14522))
    }

    @Test
    fun filenameSanitizationStripsTraversalInvalidCharsAndReservedNames() {
        assertEquals("passwd", LiteConsolePolicy.sanitizeFileName("../../etc/passwd"))
        assertEquals("report_2026_.pdf", LiteConsolePolicy.sanitizeFileName("C:\\Users\\Alice\\report:2026?.pdf"))
        assertEquals("clean.txt", LiteConsolePolicy.sanitizeFileName("clean\u0000\u0007.txt"))
        assertEquals("_CON.txt", LiteConsolePolicy.sanitizeFileName("CON.txt"))
        assertEquals("_nul", LiteConsolePolicy.sanitizeFileName("nul"))
        assertEquals("shared_file", LiteConsolePolicy.sanitizeFileName(".."))
        assertEquals("shared_file", LiteConsolePolicy.sanitizeFileName("   "))
        assertEquals("fallback.jpg", LiteConsolePolicy.sanitizeFileName("", fallback = "fallback.jpg"))

        val longName = "a".repeat(220) + ".mp4"
        val sanitizedLong = LiteConsolePolicy.sanitizeFileName(longName)
        assertTrue(sanitizedLong.length <= LiteConsolePolicy.MAX_FILE_NAME_LENGTH)
        assertTrue(sanitizedLong.endsWith(".mp4"))
    }

    @Test
    fun chunkSizingAndHttpRangeHeaderConstruction() {
        assertEquals(4 * 1024 * 1024, LiteConsolePolicy.normalizeChunkSize(null))
        assertEquals(256 * 1024, LiteConsolePolicy.normalizeChunkSize(1024))
        assertEquals(4 * 1024 * 1024, LiteConsolePolicy.normalizeChunkSize(16 * 1024 * 1024))

        assertEquals(0, LiteConsolePolicy.calculateTotalChunks(0L, 256 * 1024))
        assertEquals(1, LiteConsolePolicy.calculateTotalChunks(1L, 256 * 1024))
        assertEquals(3, LiteConsolePolicy.calculateTotalChunks(256 * 1024 * 2L + 10L, 256 * 1024))

        val (off, len) = LiteConsolePolicy.calculateChunkOffsetAndLength(2, 256 * 1024 * 2L + 10L, 256 * 1024)
        assertEquals(256 * 1024 * 2L, off)
        assertEquals(10, len)

        assertEquals("bytes=0-", LiteConsolePolicy.buildHttpRangeHeader(0L))
        assertEquals("bytes=4096-", LiteConsolePolicy.buildHttpRangeHeader(4096L))
        assertEquals("bytes=100-199", LiteConsolePolicy.buildHttpRangeHeader(100L, 199L))
        assertNull(LiteConsolePolicy.buildHttpRangeHeader(-1L))
        assertNull(LiteConsolePolicy.buildHttpRangeHeader(200L, 100L))

        assertEquals(500L, LiteConsolePolicy.parseContentRangeTotalBytes("bytes 100-199/500"))
        assertEquals(500L, LiteConsolePolicy.parseContentRangeTotalBytes("bytes */500"))
        assertNull(LiteConsolePolicy.parseContentRangeTotalBytes("bytes */*"))
    }

    // MARK: - 3. AgentPeerClient: Console PIN auth, Thumbnail 423, Chunked Upload Resume, Range Download, Processes, WS

    @Test
    fun peerInfoCapabilityFlagsAndThumbnailBlockedAndSuccess() = runBlocking {
        val captured = mutableListOf<Request>()
        val jpegMock = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte(), 0xD9.toByte())
        var callIndex = 0

        val peer = AgentPeerClient(
            OkHttpClient.Builder().addInterceptor { chain ->
                val req = chain.request()
                captured.add(req)
                when (callIndex++) {
                    0 -> Response.Builder()
                        .protocol(Protocol.HTTP_1_1)
                        .request(req)
                        .code(200)
                        .message("OK")
                        .body(
                            """
                            {
                              "deviceKey":"host-1","hostname":"PC","sunshineReady":true,"sunshinePort":47989,
                              "securityPinRequired":true,"agentVersion":"2.4.0",
                              "supportsLiteConsole":true,"liteConsoleFilesEnabled":true,
                              "liteConsoleProcessesEnabled":true,"liteConsoleTerminalEnabled":false,
                              "liveThumbnailEnabled":true,"consolePinRequired":true
                            }
                            """.trimIndent().toResponseBody("application/json".toMediaType()),
                        )
                        .build()
                    1 -> Response.Builder()
                        .protocol(Protocol.HTTP_1_1)
                        .request(req)
                        .code(423)
                        .message("Locked")
                        .body(
                            """{"ok":false,"errorCode":"THUMBNAIL_BLOCKED","error":"THUMBNAIL_BLOCKED","blockedReason":"privacy_active","message":"防窥模式中"}"""
                                .toResponseBody("application/json".toMediaType()),
                        )
                        .build()
                    else -> Response.Builder()
                        .protocol(Protocol.HTTP_1_1)
                        .request(req)
                        .code(200)
                        .message("OK")
                        .header(LiteConsoleHeaders.THUMBNAIL_WIDTH, "480")
                        .header(LiteConsoleHeaders.THUMBNAIL_HEIGHT, "270")
                        .body(jpegMock.toResponseBody("image/jpeg".toMediaType()))
                        .build()
                }
            }.build(),
        )

        val info = peer.getInfo(host, port, authKey)
        assertTrue(info.ok)
        assertEquals(true, info.info?.supportsLiteConsole)
        assertEquals(false, info.info?.liteConsoleTerminalEnabled)
        assertEquals(true, info.info?.consolePinRequired)

        val blocked = peer.getThumbnail(host, port, authKey, maxWidth = 480, quality = 65)
        assertTrue(blocked is ThumbnailResult.Blocked)
        blocked as ThumbnailResult.Blocked
        assertEquals(ThumbnailBlockedReasons.PRIVACY_ACTIVE, blocked.reason)
        assertEquals("防窥模式中", blocked.message)

        val okThumb = peer.getThumbnail(host, port, authKey, maxWidth = 480, quality = 65)
        assertTrue(okThumb is ThumbnailResult.Success)
        okThumb as ThumbnailResult.Success
        assertArrayEquals(jpegMock, okThumb.jpegBytes)
        assertEquals(480, okThumb.width)
        assertEquals(270, okThumb.height)

        // Verify HMAC signed PATH_WITHOUT_QUERY on thumbnail requests
        val verifier = AgentHmacAuth()
        val thumbReq = captured[1]
        assertEquals("/agent/v1/preview/thumbnail", thumbReq.url.encodedPath)
        assertEquals("480", thumbReq.url.queryParameter("maxWidth"))
        assertEquals("65", thumbReq.url.queryParameter("quality"))
        assertTrue(
            verifier.verifySignature(
                authKey = authKey,
                method = "GET",
                path = "/agent/v1/preview/thumbnail",
                timestamp = thumbReq.header(AgentHmacAuth.HEADER_TIMESTAMP)!!.toLong(),
                nonce = thumbReq.header(AgentHmacAuth.HEADER_NONCE),
                body = ByteArray(0),
                providedSignatureHex = thumbReq.header(AgentHmacAuth.HEADER_SIGNATURE),
            ),
        )
    }

    @Test
    fun consolePinAuthFlowUnlocksProtectedListFiles() = runBlocking {
        val validToken = "tok-console-9999"
        val captured = mutableListOf<Request>()

        val peer = AgentPeerClient(
            OkHttpClient.Builder().addInterceptor { chain ->
                val req = chain.request()
                captured.add(req)
                when (req.url.encodedPath) {
                    "/agent/v1/console/auth" -> Response.Builder()
                        .protocol(Protocol.HTTP_1_1)
                        .request(req)
                        .code(200)
                        .message("OK")
                        .body("""{"ok":true,"token":"$validToken","expiresAtUtc":1999999999,"pinRequired":true}""".toResponseBody("application/json".toMediaType()))
                        .build()
                    "/agent/v1/files/list" -> {
                        val tok = req.header(LiteConsoleHeaders.CONSOLE_TOKEN)
                        val dev = req.header(LiteConsoleHeaders.DEVICE_KEY)
                        if (tok == validToken && dev == deviceKey) {
                            Response.Builder()
                                .protocol(Protocol.HTTP_1_1)
                                .request(req)
                                .code(200)
                                .message("OK")
                                .body(
                                    """
                                    {
                                      "ok": true,
                                      "currentPath": "C:\\Users\\Alice",
                                      "parentPath": "C:\\Users",
                                      "quickLinks": [{"name":"Desktop","path":"C:\\Users\\Alice\\Desktop","kind":"desktop"}],
                                      "entries": [{"name":"notes.txt","path":"C:\\Users\\Alice\\notes.txt","isDirectory":false,"sizeBytes":42,"modifiedAtUtc":1735600000,"isHidden":false}]
                                    }
                                    """.trimIndent().toResponseBody("application/json".toMediaType()),
                                )
                                .build()
                        } else {
                            Response.Builder()
                                .protocol(Protocol.HTTP_1_1)
                                .request(req)
                                .code(401)
                                .message("Unauthorized")
                                .body("""{"ok":false,"errorCode":"CONSOLE_PIN_REQUIRED","message":"需要安全密码"}""".toResponseBody("application/json".toMediaType()))
                                .build()
                        }
                    }
                    else -> error("Unexpected path: ${req.url.encodedPath}")
                }
            }.build(),
        )

        val unauth = peer.listFiles(host, port, authKey)
        assertFalse(unauth.ok)
        assertTrue(unauth.requiresConsolePin)
        assertEquals(LiteConsoleErrorCodes.CONSOLE_PIN_REQUIRED, unauth.errorCode)

        val auth = peer.authenticateConsole(host, port, authKey, "123456", deviceKey, "Pixel 9")
        assertTrue(auth.ok)
        assertEquals(validToken, auth.token)
        assertTrue(auth.pinRequired)

        val authed = peer.listFiles(
            host,
            port,
            authKey,
            path = "C:\\Users\\Alice",
            consoleToken = auth.token,
            controllerDeviceKey = deviceKey,
        )
        assertTrue(authed.ok)
        assertEquals("C:\\Users\\Alice", authed.response?.currentPath)
        assertEquals(1, authed.response?.entries?.size)
        assertEquals("notes.txt", authed.response?.entries?.first()?.name)
    }

    @Test
    fun chunkedUploadResumeSkipsReceivedChunksAndVerifiesHmacAndSha256() = runBlocking {
        val chunkSize = LiteConsolePolicy.MIN_CHUNK_SIZE_BYTES // 256 KiB
        val payload = ByteArray(chunkSize * 2 + 1234) { idx -> ((idx * 31) and 0xFF).toByte() }
        val expectedFullSha = CryptoHexHelpers.sha256Hex(payload)
        val expectedChunk2 = payload.copyOfRange(chunkSize * 2, payload.size)
        val expectedChunk2Sha = CryptoHexHelpers.sha256Hex(expectedChunk2)

        val uploadedIndices = mutableListOf<Int>()
        var receivedChunkBytes: ByteArray? = null
        var receivedChunkShaHeader: String? = null
        val verifier = AgentHmacAuth()

        val peer = AgentPeerClient(
            OkHttpClient.Builder().addInterceptor { chain ->
                val req = chain.request()
                val bodyBytes = req.body?.let { b -> Buffer().also { b.writeTo(it) }.readByteArray() } ?: ByteArray(0)

                // Every request MUST pass HMAC verification on PATH_WITHOUT_QUERY!
                assertTrue(
                    "HMAC failed for ${req.method} ${req.url.encodedPath}",
                    verifier.verifySignature(
                        authKey = authKey,
                        method = req.method,
                        path = req.url.encodedPath,
                        timestamp = req.header(AgentHmacAuth.HEADER_TIMESTAMP)!!.toLong(),
                        nonce = req.header(AgentHmacAuth.HEADER_NONCE),
                        body = bodyBytes,
                        providedSignatureHex = req.header(AgentHmacAuth.HEADER_SIGNATURE),
                    ),
                )
                assertEquals("tok-123", req.header(LiteConsoleHeaders.CONSOLE_TOKEN))
                assertEquals(deviceKey, req.header(LiteConsoleHeaders.DEVICE_KEY))

                when (req.url.encodedPath) {
                    "/agent/v1/files/upload/init" -> Response.Builder()
                        .protocol(Protocol.HTTP_1_1)
                        .request(req)
                        .code(200)
                        .message("OK")
                        .body(
                            """{"ok":true,"uploadId":"abcdef0123456789abcdef0123456789","chunkSize":$chunkSize,"totalChunks":3,"receivedChunkIndices":[0,1],"alreadyExists":false}"""
                                .toResponseBody("application/json".toMediaType()),
                        )
                        .build()
                    "/agent/v1/files/upload/chunk" -> {
                        val idx = req.url.queryParameter("index")!!.toInt()
                        uploadedIndices.add(idx)
                        receivedChunkBytes = bodyBytes
                        receivedChunkShaHeader = req.header(LiteConsoleHeaders.CHUNK_SHA256)
                        Response.Builder()
                            .protocol(Protocol.HTTP_1_1)
                            .request(req)
                            .code(200)
                            .message("OK")
                            .body("""{"ok":true,"uploadId":"abcdef0123456789abcdef0123456789","index":$idx,"receivedBytes":${bodyBytes.size}}""".toResponseBody("application/json".toMediaType()))
                            .build()
                    }
                    "/agent/v1/files/upload/commit" -> Response.Builder()
                        .protocol(Protocol.HTTP_1_1)
                        .request(req)
                        .code(200)
                        .message("OK")
                        .body("""{"ok":true,"savedPath":"C:\\Downloads\\video.mp4","fileName":"video.mp4","sizeBytes":${payload.size},"sha256":"$expectedFullSha"}""".toResponseBody("application/json".toMediaType()))
                        .build()
                    else -> error("Unexpected path: ${req.url.encodedPath}")
                }
            }.build(),
        )

        val result = peer.uploadStreamChunked(
            targetHost = host,
            agentPort = port,
            agentAuthKey = authKey,
            fileName = "folder/video.mp4",
            destinationDir = "C:\\Downloads",
            chunkSize = chunkSize,
            consoleToken = "tok-123",
            controllerDeviceKey = deviceKey,
            openInputStream = { ByteArrayInputStream(payload) },
        )

        assertTrue(result.ok)
        assertEquals(listOf(2), uploadedIndices)
        assertEquals(2, result.skippedChunks)
        assertEquals(1, result.uploadedChunks)
        assertArrayEquals(expectedChunk2, receivedChunkBytes)
        assertEquals(expectedChunk2Sha, receivedChunkShaHeader)
        assertEquals(expectedFullSha, result.sha256)
        assertEquals("C:\\Downloads\\video.mp4", result.savedPath)
    }

    @Test
    fun resumableDownloadSendsRangeHeaderAndAppendsPartialContent() = runBlocking {
        val fullData = "HelloWorld12".toByteArray(Charsets.UTF_8) // 12 bytes
        val tempDir = Files.createTempDirectory("rd_dl_test").toFile()
        val partFile = File(tempDir, "sample.part")
        partFile.writeBytes("Hello".toByteArray(Charsets.UTF_8)) // 5 bytes already present

        var capturedRange: String? = null
        val verifier = AgentHmacAuth()

        val peer = AgentPeerClient(
            OkHttpClient.Builder().addInterceptor { chain ->
                val req = chain.request()
                capturedRange = req.header("Range")
                assertTrue(
                    verifier.verifySignature(
                        authKey = authKey,
                        method = "GET",
                        path = "/agent/v1/files/download",
                        timestamp = req.header(AgentHmacAuth.HEADER_TIMESTAMP)!!.toLong(),
                        nonce = req.header(AgentHmacAuth.HEADER_NONCE),
                        body = ByteArray(0),
                        providedSignatureHex = req.header(AgentHmacAuth.HEADER_SIGNATURE),
                    ),
                )
                val remaining = fullData.copyOfRange(5, fullData.size)
                Response.Builder()
                    .protocol(Protocol.HTTP_1_1)
                    .request(req)
                    .code(206)
                    .message("Partial Content")
                    .header("Content-Range", "bytes 5-11/12")
                    .header(LiteConsoleHeaders.FILE_SIZE, "12")
                    .body(remaining.toResponseBody("application/octet-stream".toMediaType()))
                    .build()
            }.build(),
        )

        val dlRes = peer.downloadFileResumable(
            targetHost = host,
            agentPort = port,
            agentAuthKey = authKey,
            remotePath = "C:\\Users\\Alice\\sample.txt",
            targetFile = partFile,
            consoleToken = "tok-123",
            controllerDeviceKey = deviceKey,
        )

        assertTrue(dlRes.ok)
        assertEquals("bytes=5-", capturedRange)
        assertEquals(5L, dlRes.resumedFromBytes)
        assertEquals(7L, dlRes.bytesDownloaded)
        assertEquals(12L, dlRes.totalBytes)
        assertArrayEquals(fullData, partFile.readBytes())
        tempDir.deleteRecursively()
        Unit
    }

    @Test
    fun processListMarksProtectedAndKillHandles403ProtectedProcess() = runBlocking {
        val peer = AgentPeerClient(
            OkHttpClient.Builder().addInterceptor { chain ->
                val req = chain.request()
                when (req.url.encodedPath) {
                    "/agent/v1/processes" -> Response.Builder()
                        .protocol(Protocol.HTTP_1_1)
                        .request(req)
                        .code(200)
                        .message("OK")
                        .body(
                            """{"ok":true,"processes":[{"pid":4,"name":"System","cpuPercent":0.1,"memoryMb":12.0,"isProtected":false},{"pid":9001,"name":"python.exe","cpuPercent":45.2,"memoryMb":512.0,"isProtected":false}]}"""
                                .toResponseBody("application/json".toMediaType()),
                        )
                        .build()
                    "/agent/v1/processes/kill" -> Response.Builder()
                        .protocol(Protocol.HTTP_1_1)
                        .request(req)
                        .code(403)
                        .message("Forbidden")
                        .body("""{"ok":false,"pid":4,"errorCode":"PROTECTED_PROCESS","message":"受保护的系统进程"}""".toResponseBody("application/json".toMediaType()))
                        .build()
                    else -> error("Unexpected path: ${req.url.encodedPath}")
                }
            }.build(),
        )

        val list = peer.listProcesses(host, port, authKey)
        assertTrue(list.ok)
        assertEquals(2, list.processes.size)
        assertTrue(list.processes[0].isProtected) // client-side policy reinforces protected flag
        assertFalse(list.processes[1].isProtected)

        val kill = peer.killProcess(host, port, authKey, pid = 4)
        assertFalse(kill.ok)
        assertEquals(LiteConsoleErrorCodes.PROTECTED_PROCESS, kill.errorCode)
    }

    @Test
    fun processJsonParsesWithAndWithoutGpuFieldsAndPreservesThroughClient() = runBlocking {
        val rawResponse = """
            {
              "ok": true,
              "processes": [
                {
                  "pid": 1001,
                  "name": "blender.exe",
                  "cpuPercent": 24.5,
                  "memoryMb": 2048.0,
                  "userName": "alice",
                  "isProtected": false,
                  "gpuPercent": 64.2,
                  "gpuMemoryMb": 4096.0
                },
                {
                  "pid": 1002,
                  "name": "python.exe",
                  "cpuPercent": 8.0,
                  "memoryMb": 512.0,
                  "gpuPercent": null,
                  "gpuMemoryMb": 1228.8
                },
                {
                  "pid": 1003,
                  "name": "legacy_app.exe",
                  "cpuPercent": 5.0,
                  "memoryMb": 128.0
                }
              ]
            }
        """.trimIndent()

        val decoded = json.decodeFromString<RemoteProcessListResponse>(rawResponse)
        assertTrue(decoded.ok)
        assertEquals(3, decoded.processes.size)

        val full = decoded.processes[0]
        assertEquals(64.2, full.gpuPercent!!, 0.001)
        assertEquals(4096.0, full.gpuMemoryMb!!, 0.001)

        val memOnly = decoded.processes[1]
        assertNull(memOnly.gpuPercent)
        assertEquals(1228.8, memOnly.gpuMemoryMb!!, 0.001)

        val legacy = decoded.processes[2]
        assertNull(legacy.gpuPercent)
        assertNull(legacy.gpuMemoryMb)

        // Also verify AgentPeerClient.listProcesses preserves gpuPercent & gpuMemoryMb
        val peer = AgentPeerClient(
            OkHttpClient.Builder().addInterceptor { chain ->
                Response.Builder()
                    .protocol(Protocol.HTTP_1_1)
                    .request(chain.request())
                    .code(200)
                    .message("OK")
                    .body(rawResponse.toResponseBody("application/json".toMediaType()))
                    .build()
            }.build(),
        )
        val clientRes = peer.listProcesses(host, port, authKey)
        assertTrue(clientRes.ok)
        assertEquals(64.2, clientRes.processes[0].gpuPercent!!, 0.001)
        assertEquals(4096.0, clientRes.processes[0].gpuMemoryMb!!, 0.001)
        assertNull(clientRes.processes[1].gpuPercent)
        assertEquals(1228.8, clientRes.processes[1].gpuMemoryMb!!, 0.001)
        assertNull(clientRes.processes[2].gpuPercent)
        assertNull(clientRes.processes[2].gpuMemoryMb)
    }

    @Test
    fun processGpuSortOrdersGpuPercentThenGpuMemOnlyThenNullWithCpuMemoryTieBreaks() {
        val highGpu = RemoteProcessInfo(
            pid = 1,
            name = "game.exe",
            cpuPercent = 12.0,
            memoryMb = 800.0,
            gpuPercent = 42.5,
            gpuMemoryMb = 1024.0,
        )
        val tieGpuHigherMem = RemoteProcessInfo(
            pid = 2,
            name = "render_a.exe",
            cpuPercent = 10.0,
            memoryMb = 600.0,
            gpuPercent = 18.5,
            gpuMemoryMb = 2048.0,
        )
        val tieGpuLowerMem = RemoteProcessInfo(
            pid = 3,
            name = "render_b.exe",
            cpuPercent = 90.0,
            memoryMb = 4000.0,
            gpuPercent = 18.5,
            gpuMemoryMb = 512.0,
        )
        val zeroGpuPercent = RemoteProcessInfo(
            pid = 4,
            name = "idle_gpu.exe",
            cpuPercent = 1.0,
            memoryMb = 100.0,
            gpuPercent = 0.0,
            gpuMemoryMb = 64.0,
        )
        val gpuMemOnlyHigh = RemoteProcessInfo(
            pid = 5,
            name = "cuda_worker.exe",
            cpuPercent = 2.0,
            memoryMb = 300.0,
            gpuPercent = null,
            gpuMemoryMb = 1536.0,
        )
        val gpuMemOnlyLow = RemoteProcessInfo(
            pid = 6,
            name = "tray_gl.exe",
            cpuPercent = 50.0,
            memoryMb = 900.0,
            gpuPercent = null,
            gpuMemoryMb = 128.0,
        )
        val nullGpuHighCpu = RemoteProcessInfo(
            pid = 7,
            name = "compiler.exe",
            cpuPercent = 85.0,
            memoryMb = 250.0,
            gpuPercent = null,
            gpuMemoryMb = null,
        )
        val nullGpuTieCpuHighMem = RemoteProcessInfo(
            pid = 8,
            name = "browser.exe",
            cpuPercent = 20.0,
            memoryMb = 1800.0,
            gpuPercent = null,
            gpuMemoryMb = null,
        )
        val nullGpuTieCpuLowMem = RemoteProcessInfo(
            pid = 9,
            name = "editor.exe",
            cpuPercent = 20.0,
            memoryMb = 400.0,
            gpuPercent = null,
            gpuMemoryMb = null,
        )

        val shuffled = listOf(
            nullGpuTieCpuLowMem,
            gpuMemOnlyLow,
            tieGpuLowerMem,
            nullGpuHighCpu,
            zeroGpuPercent,
            highGpu,
            nullGpuTieCpuHighMem,
            gpuMemOnlyHigh,
            tieGpuHigherMem,
        )

        val gpuSorted = LiteConsolePolicy.sortProcesses(shuffled, ProcessSortOrder.GPU)
        assertEquals(
            listOf(1, 2, 3, 4, 5, 6, 7, 8, 9),
            gpuSorted.map { it.pid },
        )

        // Verify other sort modes remain intact
        val cpuSorted = LiteConsolePolicy.sortProcesses(shuffled, ProcessSortOrder.CPU)
        assertEquals(3, cpuSorted.first().pid) // 90% CPU

        val memSorted = LiteConsolePolicy.sortProcesses(shuffled, ProcessSortOrder.MEMORY)
        assertEquals(3, memSorted.first().pid) // 4000 MB

        val nameSorted = LiteConsolePolicy.sortProcesses(shuffled, ProcessSortOrder.NAME)
        assertEquals("browser.exe", nameSorted.first().name)
    }

    @Test
    fun formatProcessGpuUsageFormatsPercentMemoryAndNullFallback() {
        assertEquals("GPU 18.5% · 1.2 GB", LiteConsolePolicy.formatProcessGpuUsage(18.5, 1228.8))
        assertEquals("GPU 18.5% · 256 MB", LiteConsolePolicy.formatProcessGpuUsage(18.5, 256.0))
        assertEquals("GPU 18.5%", LiteConsolePolicy.formatProcessGpuUsage(18.5, null))
        assertEquals("GPU 18.5%", LiteConsolePolicy.formatProcessGpuUsage(18.5, 0.0))
        assertEquals("GPU 1.5 GB", LiteConsolePolicy.formatProcessGpuUsage(null, 1536.0))
        assertEquals("GPU 512 MB", LiteConsolePolicy.formatProcessGpuUsage(null, 512.0))
        assertNull(LiteConsolePolicy.formatProcessGpuUsage(null, null))
    }

    @Test
    fun terminalWebSocketBuildsSignedHandshakeAndHandlesFeatureDisabled403() {
        var capturedReq: Request? = null
        var failureStatus = 0
        var failureCode: String? = null
        val latch = CountDownLatch(1)

        val peer = AgentPeerClient(
            OkHttpClient.Builder().addInterceptor { chain ->
                capturedReq = chain.request()
                Response.Builder()
                    .protocol(Protocol.HTTP_1_1)
                    .request(chain.request())
                    .code(403)
                    .message("Forbidden")
                    .body("""{"ok":false,"errorCode":"FEATURE_DISABLED","message":"迷你终端默认关闭"}""".toResponseBody("application/json".toMediaType()))
                    .build()
            }.build(),
        )

        val handle = peer.openTerminalWebSocket(
            targetHost = host,
            agentPort = port,
            agentAuthKey = authKey,
            cols = 100,
            rows = 30,
            consoleToken = "tok-term",
            controllerDeviceKey = deviceKey,
            listener = object : TerminalSessionListener {
                override fun onOpen() {}
                override fun onMessage(message: TerminalMessage) {}
                override fun onClosed(code: Int, reason: String) {}
                override fun onFailure(statusCode: Int, errorCode: String?, message: String) {
                    failureStatus = statusCode
                    failureCode = errorCode
                    latch.countDown()
                }
            },
        )

        assertTrue(latch.await(5, TimeUnit.SECONDS))
        handle.cancel()

        assertEquals(403, failureStatus)
        assertEquals(LiteConsoleErrorCodes.FEATURE_DISABLED, failureCode)
        val req = capturedReq!!
        assertEquals("/agent/v1/terminal/ws", req.url.encodedPath)
        assertEquals("100", req.url.queryParameter("cols"))
        assertEquals("30", req.url.queryParameter("rows"))
        assertEquals("tok-term", req.url.queryParameter("consoleToken"))
        assertEquals(deviceKey, req.url.queryParameter("deviceKey"))

        val verifier = AgentHmacAuth()
        assertTrue(
            verifier.verifySignature(
                authKey = authKey,
                method = "GET",
                path = "/agent/v1/terminal/ws",
                timestamp = req.url.queryParameter("ts")!!.toLong(),
                nonce = req.url.queryParameter("nonce"),
                body = ByteArray(0),
                providedSignatureHex = req.url.queryParameter("sig"),
            ),
        )
    }

    // MARK: - 4. Share Intent URI / text extraction

    @Test
    fun shareIntentParserExtractsSingleMultipleTextAndIgnoresInvalid() {
        // Single file URI with metadata
        val single = LiteConsolePolicy.parseSharePayload(
            action = Intent.ACTION_SEND,
            mimeType = "image/jpeg",
            singleStreamUri = "content://media/external/images/42",
            multipleStreamUris = null,
            extraText = null,
            resolveMeta = { "IMG_2026:01.jpg" to 4_500_000L },
        )
        assertNotNull(single)
        assertTrue(single!!.hasFiles)
        assertFalse(single.hasTextOnly)
        assertEquals(1, single.files.size)
        assertEquals("IMG_2026_01.jpg", single.files[0].displayName)
        assertEquals(4_500_000L, single.files[0].sizeBytes)

        // Multiple URIs with deduplication & fallback names
        val multi = LiteConsolePolicy.parseSharePayload(
            action = Intent.ACTION_SEND_MULTIPLE,
            mimeType = "video/mp4",
            singleStreamUri = null,
            multipleStreamUris = listOf(
                "content://media/video/1",
                "content://media/video/2",
                "content://media/video/1",
            ),
            extraText = null,
        )
        assertNotNull(multi)
        assertEquals(2, multi!!.files.size)
        assertEquals("shared_file_1.mp4", multi.files[0].displayName)
        assertEquals("shared_file_2.mp4", multi.files[1].displayName)

        // Plain text only
        val textOnly = LiteConsolePolicy.parseSharePayload(
            action = Intent.ACTION_SEND,
            mimeType = "text/plain",
            singleStreamUri = null,
            multipleStreamUris = null,
            extraText = "https://github.com/example/remotedesk",
            extraSubject = "Repo Link",
        )
        assertNotNull(textOnly)
        assertTrue(textOnly!!.hasTextOnly)
        assertEquals("https://github.com/example/remotedesk", textOnly.sharedText)
        assertEquals("Repo Link", textOnly.subject)

        // Unsupported action or empty payload -> null
        assertNull(
            LiteConsolePolicy.parseSharePayload(
                action = Intent.ACTION_VIEW,
                mimeType = "text/plain",
                singleStreamUri = null,
                multipleStreamUris = null,
                extraText = "hello",
            ),
        )
        assertNull(
            LiteConsolePolicy.parseSharePayload(
                action = Intent.ACTION_SEND,
                mimeType = "text/plain",
                singleStreamUri = null,
                multipleStreamUris = null,
                extraText = "   ",
            ),
        )
    }
}
