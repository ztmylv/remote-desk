package com.remotedesk.android.network

import com.remotedesk.android.models.AgentEventEnvelopeDto
import com.remotedesk.android.models.AgentEventTypes
import com.remotedesk.android.models.PrivacyBackdropMode
import com.remotedesk.android.models.PrivacyBackgroundConstants
import com.remotedesk.android.models.PrivacyIntrusionInputKinds
import com.remotedesk.android.models.PrivacySecurityUpdateRequestDto
import com.remotedesk.android.models.PrivacyThemeConfigDto
import com.remotedesk.android.models.PrivacyThemeIds
import com.remotedesk.android.models.PrivacyThemeUpdateRequestDto
import com.remotedesk.android.security.AgentHmacAuth
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import kotlinx.serialization.decodeFromString
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.Request
import okhttp3.Response
import okhttp3.ResponseBody.Companion.asResponseBody
import okhttp3.ResponseBody.Companion.toResponseBody
import okio.Buffer
import okio.buffer
import okio.source
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.PipedInputStream
import java.io.PipedOutputStream

class AgentPrivacy2Test {
    private val host = "127.0.0.1"
    private val port = 47999
    private val authKey = "test-privacy2-secret"
    private val json = Json {
        ignoreUnknownKeys = true
        encodeDefaults = true
    }

    @Test
    fun backdropModeSerializerMatchesCSharpWireFormatAndLegacyVariants() {
        assertEquals("\"SolidBlack\"", json.encodeToString(PrivacyBackdropMode.SolidBlack))
        assertEquals("\"CustomMedia\"", json.encodeToString(PrivacyBackdropMode.CustomMedia))
        assertEquals("\"BuiltInTheme\"", json.encodeToString(PrivacyBackdropMode.BuiltInTheme))

        assertEquals(PrivacyBackdropMode.SolidBlack, json.decodeFromString<PrivacyBackdropMode>("\"SolidBlack\""))
        assertEquals(PrivacyBackdropMode.SolidBlack, json.decodeFromString<PrivacyBackdropMode>("\"solid_black\""))
        assertEquals(PrivacyBackdropMode.SolidBlack, json.decodeFromString<PrivacyBackdropMode>("0"))

        assertEquals(PrivacyBackdropMode.CustomMedia, json.decodeFromString<PrivacyBackdropMode>("\"CustomMedia\""))
        assertEquals(PrivacyBackdropMode.CustomMedia, json.decodeFromString<PrivacyBackdropMode>("\"custom-media\""))
        assertEquals(PrivacyBackdropMode.CustomMedia, json.decodeFromString<PrivacyBackdropMode>("1"))

        assertEquals(PrivacyBackdropMode.BuiltInTheme, json.decodeFromString<PrivacyBackdropMode>("\"BuiltInTheme\""))
        assertEquals(PrivacyBackdropMode.BuiltInTheme, json.decodeFromString<PrivacyBackdropMode>("\"built_in_theme\""))
        assertEquals(PrivacyBackdropMode.BuiltInTheme, json.decodeFromString<PrivacyBackdropMode>("2"))
    }

    @Test
    fun privacyThemeAndSecurityDtosMatchCSharpJsonPayload() {
        val csharpThemeJson = """
            {
              "supported": true,
              "mode": "BuiltInTheme",
              "themeId": "pomodoro_board",
              "title": "专注番茄钟",
              "subtitle": "深度编码中",
              "countdownMinutes": 45,
              "countdownStartedAtUtc": 1766700000,
              "subMode": "focus",
              "hasCustomMedia": true,
              "updatedUtc": 1766700050,
              "futureField": "ignored"
            }
        """.trimIndent()

        val parsed = json.decodeFromString<PrivacyThemeConfigDto>(csharpThemeJson)
        assertTrue(parsed.supported)
        assertEquals(PrivacyBackdropMode.BuiltInTheme, parsed.mode)
        assertEquals(PrivacyThemeIds.POMODORO_BOARD, parsed.themeId)
        assertEquals("专注番茄钟", parsed.title)
        assertEquals("深度编码中", parsed.subtitle)
        assertEquals(45, parsed.countdownMinutes)
        assertEquals(1766700000L, parsed.countdownStartedAtUtc)
        assertEquals(PrivacyThemeIds.POMODORO_SUB_MODE_FOCUS, parsed.subMode)
        assertTrue(parsed.hasCustomMedia)
        assertEquals(1766700050L, parsed.updatedUtc)
    }

    @Test
    fun getAndPutPrivacyThemeVerifyHmacSignatureAndLegacy404() = runBlocking {
        val requests = mutableListOf<Pair<Request, ByteArray>>()
        val responses = ArrayDeque(
            listOf(
                200 to """{"supported":true,"mode":"BuiltInTheme","themeId":"clock_badge","title":"离开中","countdownMinutes":25,"hasCustomMedia":false,"updatedUtc":10}""",
                200 to """{"ok":true,"theme":{"supported":true,"mode":"BuiltInTheme","themeId":"geek_terminal","title":"编译中","subMode":"matrix_rain","countdownMinutes":25,"updatedUtc":11},"message":"已更新"}""",
                404 to """{"message":"Not Found"}""",
            ),
        )

        val peer = AgentPeerClient(
            OkHttpClient.Builder().addInterceptor { chain ->
                val req = chain.request()
                val bodyBytes = req.body?.let { b ->
                    Buffer().also { b.writeTo(it) }.readByteArray()
                } ?: ByteArray(0)
                requests.add(req to bodyBytes)
                val (code, body) = responses.removeFirst()
                Response.Builder()
                    .protocol(Protocol.HTTP_1_1)
                    .request(req)
                    .code(code)
                    .message(if (code == 200) "OK" else "Not Found")
                    .body(body.toResponseBody("application/json".toMediaType()))
                    .build()
            }.build(),
        )

        val getRes = peer.getPrivacyTheme(host, port, authKey)
        assertTrue(getRes.ok)
        assertFalse(getRes.unsupported)
        assertEquals(PrivacyBackdropMode.BuiltInTheme, getRes.theme?.mode)
        assertEquals(PrivacyThemeIds.CLOCK_BADGE, getRes.theme?.themeId)

        val putRes = peer.setPrivacyTheme(
            host,
            port,
            authKey,
            PrivacyThemeUpdateRequestDto(
                mode = PrivacyBackdropMode.BuiltInTheme,
                themeId = PrivacyThemeIds.GEEK_TERMINAL,
                title = "编译中",
                subMode = PrivacyThemeIds.GEEK_SUB_MODE_MATRIX_RAIN,
            ),
        )
        assertTrue(putRes.ok)
        assertEquals(PrivacyThemeIds.GEEK_TERMINAL, putRes.theme?.themeId)
        assertEquals(PrivacyThemeIds.GEEK_SUB_MODE_MATRIX_RAIN, putRes.theme?.subMode)

        val legacyRes = peer.getPrivacyTheme(host, port, authKey)
        assertFalse(legacyRes.ok)
        assertTrue(legacyRes.unsupported)
        assertEquals(PrivacyBackgroundConstants.ERROR_UNSUPPORTED_HOST, legacyRes.theme?.error)

        val verifier = AgentHmacAuth()
        assertEquals(3, requests.size)
        for ((idx, pair) in requests.withIndex()) {
            val (req, bodyBytes) = pair
            val expectedMethod = if (idx == 1) "PUT" else "GET"
            assertEquals(expectedMethod, req.method)
            assertEquals("/agent/v1/privacy/theme", req.url.encodedPath)
            assertTrue(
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
        }
    }

    @Test
    fun getAndPutPrivacySecurityVerifyHmacAnd501Fallback() = runBlocking {
        val requests = mutableListOf<Pair<Request, ByteArray>>()
        val responses = ArrayDeque(
            listOf(
                200 to """{"supported":true,"autoLockOnForceDismiss":false,"intrusionAlertEnabled":true,"updatedUtc":100}""",
                200 to """{"ok":true,"settings":{"supported":true,"autoLockOnForceDismiss":true,"intrusionAlertEnabled":true,"updatedUtc":101}}""",
                501 to """{"supported":false,"error":"UNSUPPORTED_HOST","message":"Linux 暂不支持"}""",
            ),
        )

        val peer = AgentPeerClient(
            OkHttpClient.Builder().addInterceptor { chain ->
                val req = chain.request()
                val bodyBytes = req.body?.let { b ->
                    Buffer().also { b.writeTo(it) }.readByteArray()
                } ?: ByteArray(0)
                requests.add(req to bodyBytes)
                val (code, body) = responses.removeFirst()
                Response.Builder()
                    .protocol(Protocol.HTTP_1_1)
                    .request(req)
                    .code(code)
                    .message("OK")
                    .body(body.toResponseBody("application/json".toMediaType()))
                    .build()
            }.build(),
        )

        val getRes = peer.getPrivacySecurity(host, port, authKey)
        assertTrue(getRes.ok)
        assertFalse(getRes.settings!!.autoLockOnForceDismiss)
        assertTrue(getRes.settings!!.intrusionAlertEnabled)

        val putRes = peer.setPrivacySecurity(
            host,
            port,
            authKey,
            PrivacySecurityUpdateRequestDto(autoLockOnForceDismiss = true),
        )
        assertTrue(putRes.ok)
        assertTrue(putRes.settings!!.autoLockOnForceDismiss)

        val unsupportedRes = peer.getPrivacySecurity(host, port, authKey)
        assertFalse(unsupportedRes.ok)
        assertTrue(unsupportedRes.unsupported)

        val verifier = AgentHmacAuth()
        for ((idx, pair) in requests.withIndex()) {
            val (req, bodyBytes) = pair
            assertEquals(if (idx == 1) "PUT" else "GET", req.method)
            assertEquals("/agent/v1/privacy/security", req.url.encodedPath)
            assertTrue(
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
        }
    }

    @Test
    fun sseParserHandlesHeartbeatsEventsMultilineDataAndMalformedFrames() {
        val parser = AgentSseFrameParser(json)

        val hb = parser.feedLine(": heartbeat 1766700000")
        assertTrue(hb is AgentSseParsedLine.Heartbeat)
        assertEquals("heartbeat 1766700000", (hb as AgentSseParsedLine.Heartbeat).comment)

        // Ignored metadata lines + malformed JSON shouldn't crash or poison subsequent frames
        assertNull(parser.feedLine("id: 1"))
        assertNull(parser.feedLine("event: broken"))
        assertNull(parser.feedLine("data: {not-valid-json"))
        assertNull(parser.feedLine(""))

        // Multi-line data frame with CRLF
        assertNull(parser.feedLine("id: 2\r"))
        assertNull(parser.feedLine("event: physical_input_detected\r"))
        assertNull(parser.feedLine("data: {\"sequence\":2,\"eventType\":\"physical_input_detected\",\r"))
        assertNull(parser.feedLine("data: \"occurredAtUtc\":1766700005,\"deviceKey\":\"host-a\",\"intrusion\":{\"eventType\":\"physical_input_detected\",\"inputKind\":\"mouse\",\"autoLocked\":false,\"occurredAtUtc\":1766700005,\"privacyEnabled\":true}}\r"))
        val parsed = parser.feedLine("\r")
        assertTrue(parsed is AgentSseParsedLine.Event)
        val env = (parsed as AgentSseParsedLine.Event).envelope
        assertEquals(2L, env.sequence)
        assertEquals(AgentEventTypes.PHYSICAL_INPUT_DETECTED, env.eventType)
        assertEquals("host-a", env.deviceKey)
        assertNotNull(env.intrusion)
        assertEquals(PrivacyIntrusionInputKinds.MOUSE, env.intrusion?.inputKind)
        assertEquals(true, env.intrusion?.privacyEnabled)
    }

    @Test
    fun subscribeEventsFlowStreamsSignedSseAndCancelsImmediately() = runBlocking {
        val capturedRequests = mutableListOf<Request>()
        val ssePayload = buildString {
            append(": heartbeat 1766700001\n\n")
            append("id: 10\n")
            append("event: physical_input_detected\n")
            append("""data: {"sequence":10,"eventType":"physical_input_detected","occurredAtUtc":1766700010,"deviceKey":"dev-1","intrusion":{"eventType":"physical_input_detected","inputKind":"keyboard","autoLocked":false,"occurredAtUtc":1766700010}}""")
            append("\n\n")
            append("id: 11\n")
            append("event: privacy_force_dismissed\n")
            append("""data: {"sequence":11,"eventType":"privacy_force_dismissed","occurredAtUtc":1766700020,"deviceKey":"dev-1","intrusion":{"eventType":"privacy_force_dismissed","inputKind":"hotkey","autoLocked":true,"occurredAtUtc":1766700020,"privacyEnabled":false}}""")
            append("\n\n")
        }

        val peer = AgentPeerClient(
            OkHttpClient.Builder().addInterceptor { chain ->
                val req = chain.request()
                capturedRequests.add(req)
                Response.Builder()
                    .protocol(Protocol.HTTP_1_1)
                    .request(req)
                    .code(200)
                    .message("OK")
                    .header("Content-Type", "text/event-stream")
                    .body(ssePayload.toResponseBody("text/event-stream".toMediaType()))
                    .build()
            }.build(),
        )

        val items = peer.subscribeEventsFlow(host, port, authKey, readTimeoutMs = 5_000L).toList()

        assertEquals(1, capturedRequests.size)
        val req = capturedRequests.first()
        assertEquals("GET", req.method)
        assertEquals("/agent/v1/events", req.url.encodedPath)
        assertEquals("text/event-stream", req.header("Accept"))
        assertEquals("no-cache", req.header("Cache-Control"))
        assertTrue(
            AgentHmacAuth().verifySignature(
                authKey = authKey,
                method = req.method,
                path = req.url.encodedPath,
                timestamp = req.header(AgentHmacAuth.HEADER_TIMESTAMP)!!.toLong(),
                nonce = req.header(AgentHmacAuth.HEADER_NONCE),
                body = ByteArray(0),
                providedSignatureHex = req.header(AgentHmacAuth.HEADER_SIGNATURE),
            ),
        )

        assertTrue(items[0] is AgentEventStreamItem.Connected)
        assertTrue(items[1] is AgentEventStreamItem.Heartbeat)
        val ev1 = (items[2] as AgentEventStreamItem.Event).envelope
        assertEquals(10L, ev1.sequence)
        assertEquals(AgentEventTypes.PHYSICAL_INPUT_DETECTED, ev1.eventType)
        val ev2 = (items[3] as AgentEventStreamItem.Event).envelope
        assertEquals(11L, ev2.sequence)
        assertEquals(AgentEventTypes.PRIVACY_FORCE_DISMISSED, ev2.eventType)
        assertEquals(true, ev2.intrusion?.autoLocked)
        assertEquals(false, ev2.intrusion?.privacyEnabled)
        assertTrue(items.last() is AgentEventStreamItem.Disconnected)
    }

    @Test
    fun subscribeEventsFlowEmitsUnsupportedOn404() = runBlocking {
        val peer = AgentPeerClient(
            OkHttpClient.Builder().addInterceptor { chain ->
                Response.Builder()
                    .protocol(Protocol.HTTP_1_1)
                    .request(chain.request())
                    .code(404)
                    .message("Not Found")
                    .body("""{"message":"unsupported"}""".toResponseBody("application/json".toMediaType()))
                    .build()
            }.build(),
        )

        val items = peer.subscribeEventsFlow(host, port, authKey).toList()
        assertEquals(1, items.size)
        assertTrue(items[0] is AgentEventStreamItem.Unsupported)
        assertEquals(404, (items[0] as AgentEventStreamItem.Unsupported).statusCode)
    }

    @Test
    fun subscribeEventsFlowStopsPromptlyWhenCoroutineCancelled() = runBlocking {
        val pipedOut = PipedOutputStream()
        val pipedIn = PipedInputStream(pipedOut)
        val firstHeartbeat = CompletableDeferred<Unit>()

        val peer = AgentPeerClient(
            OkHttpClient.Builder().addInterceptor { chain ->
                Response.Builder()
                    .protocol(Protocol.HTTP_1_1)
                    .request(chain.request())
                    .code(200)
                    .message("OK")
                    .body(pipedIn.source().buffer().asResponseBody("text/event-stream".toMediaType(), -1L))
                    .build()
            }.build(),
        )

        val received = mutableListOf<AgentEventStreamItem>()
        val job = launch(Dispatchers.Default) {
            peer.subscribeEventsFlow(host, port, authKey, readTimeoutMs = 0L).collect { item ->
                synchronized(received) { received.add(item) }
                if (item is AgentEventStreamItem.Heartbeat && !firstHeartbeat.isCompleted) {
                    firstHeartbeat.complete(Unit)
                }
            }
        }

        pipedOut.write(": heartbeat 1\n\n".toByteArray(Charsets.UTF_8))
        pipedOut.flush()
        withTimeout(3_000L) {
            firstHeartbeat.await()
        }

        // Cancelling the session job must promptly terminate the SSE collector without hanging.
        job.cancel()
        try {
            pipedOut.close()
        } catch (_: Throwable) {
        }
        withTimeout(3_000L) {
            job.join()
        }
        assertTrue(job.isCancelled)
        synchronized(received) {
            assertTrue(received.any { it is AgentEventStreamItem.Connected })
            assertTrue(received.any { it is AgentEventStreamItem.Heartbeat })
        }
    }
}
