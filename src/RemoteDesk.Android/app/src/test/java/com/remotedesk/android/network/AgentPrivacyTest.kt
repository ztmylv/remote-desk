package com.remotedesk.android.network

import com.remotedesk.android.security.AgentHmacAuth
import kotlinx.coroutines.runBlocking
import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.Request
import okhttp3.Response
import okhttp3.ResponseBody.Companion.toResponseBody
import okio.Buffer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class AgentPrivacyTest {
    private val host = "127.0.0.1"
    private val port = 47999
    private val key = "test-privacy"
    private val requests = mutableListOf<Request>()
    private val mode = """{"width":1920,"height":1080,"refreshRate":60}"""

    private fun display(field: String = "", supported: String = mode) =
        """{"current":$mode,"supported":[$supported],"overrideActive":false$field}"""

    private fun client(vararg replies: String) = AgentPeerClient(
        OkHttpClient.Builder().addInterceptor { chain ->
            val request = chain.request()
            requests.add(request)
            Response.Builder()
                .protocol(Protocol.HTTP_1_1)
                .request(request)
                .code(200)
                .message("OK")
                .body(replies.getOrNull(requests.lastIndex).orEmpty().toResponseBody())
                .build()
        }.build(),
    )

    @Test
    fun refreshAfterEmergencyReleaseOnlyReadsAndSignsEachProbe() = runBlocking {
        val peer = client(
            display(supported = ""),
            display(""","privacyEnabled":true"""),
            display(""","privacyEnabled":false"""),
        )
        assertEquals(true, peer.getDisplayState(host, port, key).display?.privacyEnabled)
        assertEquals(false, peer.getDisplayState(host, port, key).display?.privacyEnabled)
        assertEquals(3, requests.size)
        val verifier = AgentHmacAuth()
        for (req in requests) {
            assertEquals("GET", req.method)
            assertEquals("/agent/v1/display", req.url.encodedPath)
            assertNull(req.body)
            assertTrue(verifier.verifySignature(
                key, req.method, req.url.encodedPath,
                req.header(AgentHmacAuth.HEADER_TIMESTAMP)!!.toLong(),
                req.header(AgentHmacAuth.HEADER_NONCE), ByteArray(0),
                req.header(AgentHmacAuth.HEADER_SIGNATURE),
            ))
        }
    }

    @Test
    fun legacyAndNullStatusStayUnknown() = runBlocking {
        val peer = client(display(), display(""","privacyEnabled":null"""))
        repeat(2) {
            val result = peer.getDisplayState(host, port, key)
            assertTrue(result.ok)
            assertNull(result.display?.privacyEnabled)
        }
        assertEquals(2, requests.size)
    }

    @Test
    fun explicitEnableAndDisableSendDifferentTargets() = runBlocking {
        val peer = client("""{"ok":true,"enabled":true}""", """{"ok":true,"enabled":false}""")
        for (enabled in listOf(true, false)) {
            val result = peer.setPrivacyScreen(host, port, key, enabled)
            assertTrue(result.ok)
            assertEquals(enabled, result.enabled)
            val req = requests.last()
            assertEquals("POST", req.method)
            assertEquals("/agent/v1/privacy", req.url.encodedPath)
            assertEquals("""{"enabled":$enabled}""", Buffer().also { req.body!!.writeTo(it) }.readUtf8())
        }
        assertEquals(2, requests.size)
    }
}
