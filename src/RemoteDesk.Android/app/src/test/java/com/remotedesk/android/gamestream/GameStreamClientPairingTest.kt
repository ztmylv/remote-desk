package com.remotedesk.android.gamestream

import com.remotedesk.android.models.RemoteDeskException
import com.remotedesk.android.security.CryptoHexHelpers
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import okhttp3.HttpUrl
import okhttp3.Interceptor
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.Response
import okhttp3.ResponseBody.Companion.toResponseBody
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.net.InetAddress
import java.net.SocketTimeoutException
import java.security.KeyStore
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext

class GameStreamClientPairingTest {
    @Rule
    @JvmField
    val tempFolder = TemporaryFolder()

    @Test
    fun pairWithPin_sunshine2026BlockingPinCallback_completesWithoutDeadlock() =
        verifyHandshake(waitForPin = true)

    @Test
    fun pairWithPin_earlyCertificate_doesNotWaitForPinBeforeChallenge() =
        verifyHandshake(waitForPin = false)

    @Test
    fun pairWithPin_manualPin_completesWithoutCallback() =
        verifyHandshake(waitForPin = false, manual = true)

    private fun verifyHandshake(waitForPin: Boolean, manual: Boolean = false) = runBlocking {
        val clientIdentity = GameStreamIdentity.loadOrCreate(tempFolder.newFolder("client-id"))
        val serverIdentity = GameStreamIdentity.loadOrCreate(tempFolder.newFolder("server-id"))
        val pin = "4829"

        val pinSubmitted = CountDownLatch(1)
        val handshakeCompleted = CompletableDeferred<Unit>()

        lateinit var aesKey: ByteArray
        lateinit var clientCertDer: ByteArray
        lateinit var clientCertSig: ByteArray
        lateinit var clientChallenge: ByteArray
        val serverChallenge = CryptoHexHelpers.randomBytes(16)
        val serverSecret = CryptoHexHelpers.randomBytes(16)

        val interceptor = Interceptor { chain ->
            val request = chain.request()
            val url = request.url
            val xml = when (url.encodedPath) {
                "/serverinfo" -> {
                    """<?xml version="1.0" encoding="utf-8"?><root status_code="200"><hostname>MockHost</hostname><appversion>7.1.431.-1</appversion><GfeVersion>3.23.0.74</GfeVersion><PairStatus>0</PairStatus><ServerCodecModeSupport>1</ServerCodecModeSupport><currentgame>0</currentgame></root>"""
                }
                "/pair" -> handlePairRequest(
                    url = url,
                    pin = pin,
                    serverIdentity = serverIdentity,
                    waitForPin = { !waitForPin || pinSubmitted.await(8, TimeUnit.SECONDS) },
                    onAesKeyDerived = { key, certDer, certSig ->
                        aesKey = key
                        clientCertDer = certDer
                        clientCertSig = certSig
                    },
                    getAesKey = { aesKey },
                    getClientCertDer = { clientCertDer },
                    getClientCertSig = { clientCertSig },
                    onClientChallenge = { challenge -> clientChallenge = challenge },
                    getClientChallenge = { clientChallenge },
                    serverChallenge = serverChallenge,
                    serverSecret = serverSecret,
                    onHandshakeCompleted = { handshakeCompleted.complete(Unit) },
                )
                else -> error("Unexpected path: ${url.encodedPath}")
            }

            Response.Builder()
                .request(request)
                .protocol(Protocol.HTTP_1_1)
                .code(200)
                .message("OK")
                .body(xml.toResponseBody("application/xml".toMediaType()))
                .build()
        }

        val mockHttpClient = OkHttpClient.Builder()
            .addInterceptor(interceptor)
            .build()
        val gsClient = GameStreamClient(identity = clientIdentity, customClient = mockHttpClient)

        val submitPin: suspend () -> Unit = {
            pinSubmitted.countDown()
            // Hold the PIN response until the final HTTPS challenge.
            handshakeCompleted.await()
        }
        val outcome = withTimeout(10_000L) {
            withContext(Dispatchers.IO) {
                gsClient.pairWithPin(
                    host = "127.0.0.1",
                    pin = pin,
                    onPinReady = if (manual) null else submitPin,
                )
            }
        }

        assertTrue("Expected pairing to succeed without deadlock, got: ${outcome.message}", outcome.success)
        assertTrue(handshakeCompleted.isCompleted)
        assertEquals(if (manual) 1L else 0L, pinSubmitted.count)
    }

    @Test
    fun pairWithPin_pinCallbackFailure_cancelsGetServerCertPromptly() = runBlocking {
        val clientIdentity = GameStreamIdentity.loadOrCreate(tempFolder.newFolder("client-cancel"))

        val interceptor = Interceptor { chain ->
            val request = chain.request()
            val url = request.url
            val xml = when {
                url.encodedPath == "/serverinfo" -> {
                    """<?xml version="1.0" encoding="utf-8"?><root status_code="200"><hostname>MockHost</hostname><appversion>7.1.431.-1</appversion><PairStatus>0</PairStatus><ServerCodecModeSupport>1</ServerCodecModeSupport><currentgame>0</currentgame></root>"""
                }
                url.encodedPath == "/pair" && url.queryParameter("phrase") == "getservercert" -> {
                    val deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(20)
                    while (System.nanoTime() < deadline && !chain.call().isCanceled()) {
                        try {
                            Thread.sleep(50L)
                        } catch (_: InterruptedException) {
                            break
                        }
                    }
                    """<?xml version="1.0" encoding="utf-8"?><root status_code="200"><paired>0</paired></root>"""
                }
                else -> error("Unexpected request: $url")
            }

            Response.Builder()
                .request(request)
                .protocol(Protocol.HTTP_1_1)
                .code(200)
                .message("OK")
                .body(xml.toResponseBody("application/xml".toMediaType()))
                .build()
        }

        val mockHttpClient = OkHttpClient.Builder()
            .addInterceptor(interceptor)
            .build()
        val gsClient = GameStreamClient(identity = clientIdentity, customClient = mockHttpClient)

        val startedMs = System.currentTimeMillis()
        var thrown: Throwable? = null
        try {
            withTimeout(5_000L) {
                withContext(Dispatchers.IO) {
                    gsClient.pairWithPin(
                        host = "127.0.0.1",
                        pin = "1234",
                        onPinReady = {
                            throw IllegalStateException("SECURITY_PIN_REQUIRED")
                        },
                    )
                }
            }
        } catch (t: Throwable) {
            thrown = t
        }
        val elapsedMs = System.currentTimeMillis() - startedMs

        assertEquals("SECURITY_PIN_REQUIRED", thrown?.message)
        assertTrue("Expected prompt cancellation (<3000ms), took ${elapsedMs}ms", elapsedMs < 3000L)
    }

    @Test
    fun pairWithPin_rejectedChallengeCancelsPendingPin() = runBlocking {
        val identity = GameStreamIdentity.loadOrCreate(tempFolder.newFolder())
        val submitted = CountDownLatch(1)
        val stopped = CompletableDeferred<Unit>()
        val client = serverInfoClient { url ->
            val xml = when {
                url.encodedPath == "/serverinfo" -> "<root><PairStatus>0</PairStatus></root>"
                url.queryParameter("phrase") == "getservercert" -> {
                    check(submitted.await(3, TimeUnit.SECONDS))
                    "<root><paired>1</paired><plaincert>${identity.clientCertPemHex}</plaincert></root>"
                }
                url.queryParameter("clientchallenge") != null -> "<root><paired>0</paired></root>"
                else -> error("Unexpected request")
            }
            200 to xml
        }
        val outcome = withTimeout(5000L) {
            client.pairWithPin("localhost", "1234") {
                submitted.countDown()
                try {
                    awaitCancellation()
                } finally {
                    stopped.complete(Unit)
                }
            }
        }
        assertTrue(outcome.message.contains("质询失败"))
        assertTrue(stopped.isCompleted)
    }

    @Test
    fun serverInfo_timeoutDoesNotStartPairingOrTrustHttpStatus() = runBlocking {
        val requests = mutableListOf<String>()
        val client = serverInfoClient { url ->
            requests += url.scheme + url.encodedPath
            if (url.isHttps) throw SocketTimeoutException("timeout")
            200 to """<root><PairStatus>0</PairStatus></root>"""
        }
        val failure = runCatching { client.pairWithPin("localhost", "1234") }.exceptionOrNull()
        assertTrue(failure is RemoteDeskException.NetworkError)
        assertEquals(listOf("https/serverinfo"), requests)
    }

    @Test
    fun serverInfo_httpsRejectionUsesHttpForMetadataOnly() = runBlocking {
        for (status in listOf(200, 401)) {
            val client = serverInfoClient { url ->
                if (url.isHttps) status to """<root status_code="401"/>"""
                else 200 to """<root><PairStatus>1</PairStatus><appversion>6.0</appversion></root>"""
            }
            val info = client.getServerInfo("localhost")
            assertEquals(0, info.pairStatus)
            assertEquals(6, info.majorVersion)
        }
    }

    @Test
    fun serverInfo_missingStatusDoesNotMeanUnpaired() = runBlocking {
        val client = serverInfoClient { 200 to """<root status_code="200"/>""" }
        val failure = runCatching { client.getServerInfo("localhost") }.exceptionOrNull()
        assertTrue(failure is RemoteDeskException.InvalidData)
    }

    private fun serverInfoClient(reply: (HttpUrl) -> Pair<Int, String>): GameStreamClient {
        val identity = GameStreamIdentity.loadOrCreate(tempFolder.newFolder())
        val http = OkHttpClient.Builder().addInterceptor { chain ->
            val (status, xml) = reply(chain.request().url)
            Response.Builder().request(chain.request()).protocol(Protocol.HTTP_1_1)
                .code(status).message("test").body(xml.toResponseBody()).build()
        }.build()
        return GameStreamClient(identity, customClient = http)
    }

    @Test
    fun serverInfo_closesTlsBeforeNextRequestEvenWhenServerAllowsKeepAlive() = runBlocking {
        val identity = GameStreamIdentity.loadOrCreate(tempFolder.newFolder())
        val password = CharArray(0)
        val keys = KeyStore.getInstance("PKCS12").apply {
            load(null, null)
            setKeyEntry("host", identity.privateKey, password, arrayOf(identity.certificate))
        }
        val managers = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm())
        managers.init(keys, password)
        val tls = SSLContext.getInstance("TLS").apply { init(managers.keyManagers, null, null) }
        tls.serverSocketFactory.createServerSocket(0, 1, InetAddress.getByName("127.0.0.1")).use { server ->
            server.soTimeout = 5000
            val http = identity.configureMtlsOkHttpBuilder(OkHttpClient.Builder())
                .addInterceptor { chain ->
                    val req = chain.request()
                    chain.proceed(req.newBuilder().url(req.url.newBuilder().port(server.localPort).build()).build())
                }.build()
            val client = GameStreamClient(identity, customClient = http)
            repeat(2) {
                val closed = async(Dispatchers.IO) {
                    server.accept().use { socket ->
                        socket.soTimeout = 3000
                        val input = socket.getInputStream().bufferedReader()
                        while (!input.readLine().isNullOrEmpty()) { /* consume headers */ }
                        val body = "<root><PairStatus>1</PairStatus></root>"
                        socket.getOutputStream().write(
                            "HTTP/1.1 200 OK\r\nContent-Length: ${body.length}\r\n\r\n$body".toByteArray(),
                        )
                        input.read() == -1
                    }
                }
                assertEquals(1, client.getServerInfo("127.0.0.1").pairStatus)
                assertTrue(closed.await())
            }
        }
    }

    private fun handlePairRequest(
        url: HttpUrl,
        pin: String,
        serverIdentity: GameStreamIdentity,
        waitForPin: () -> Boolean,
        onAesKeyDerived: (ByteArray, ByteArray, ByteArray) -> Unit,
        getAesKey: () -> ByteArray,
        getClientCertDer: () -> ByteArray,
        getClientCertSig: () -> ByteArray,
        onClientChallenge: (ByteArray) -> Unit,
        getClientChallenge: () -> ByteArray,
        serverChallenge: ByteArray,
        serverSecret: ByteArray,
        onHandshakeCompleted: () -> Unit,
    ): String {
        val phrase = url.queryParameter("phrase")
        if (phrase == "getservercert") {
            if (!waitForPin()) {
                return """<?xml version="1.0" encoding="utf-8"?><root status_code="200"><paired>0</paired></root>"""
            }
            val salt = CryptoHexHelpers.fromHex(url.queryParameter("salt")!!)!!
            val clientCertPemBytes = CryptoHexHelpers.fromHex(url.queryParameter("clientcert")!!)!!
            val (clientCertDer, clientCertSig) = GameStreamIdentity.extractCertificateSignatureBytes(
                clientCertPemBytes.toString(Charsets.UTF_8),
            )
            val key = GameStreamClient.computeHash(salt + pin.toByteArray(Charsets.UTF_8), useSha256 = true)
                .copyOfRange(0, 16)
            onAesKeyDerived(key, clientCertDer, clientCertSig)
            val serverCertHex = CryptoHexHelpers.toLowerHex(
                serverIdentity.clientCertPem.toByteArray(Charsets.UTF_8),
            )
            return """<?xml version="1.0" encoding="utf-8"?><root status_code="200"><paired>1</paired><plaincert>$serverCertHex</plaincert></root>"""
        }

        val clientChallengeHex = url.queryParameter("clientchallenge")
        if (clientChallengeHex != null) {
            val decChallenge = GameStreamClient.aes128EcbDecrypt(
                getAesKey(),
                CryptoHexHelpers.fromHex(clientChallengeHex)!!,
            )
            onClientChallenge(decChallenge)
            val serverResponseHash = GameStreamClient.computeHash(
                decChallenge + serverIdentity.clientCertSignature + serverSecret,
                useSha256 = true,
            )
            val encResp = GameStreamClient.aes128EcbEncrypt(
                getAesKey(),
                serverResponseHash + serverChallenge,
            )
            return """<?xml version="1.0" encoding="utf-8"?><root status_code="200"><paired>1</paired><challengeresponse>${CryptoHexHelpers.toLowerHex(encResp)}</challengeresponse></root>"""
        }

        val serverChallengeRespHex = url.queryParameter("serverchallengeresp")
        if (serverChallengeRespHex != null) {
            val decResp = GameStreamClient.aes128EcbDecrypt(
                getAesKey(),
                CryptoHexHelpers.fromHex(serverChallengeRespHex)!!,
            )
            assertEquals(32, decResp.size)
            val sig = serverIdentity.signData(serverSecret, useSha256 = true)
            val pairingSecretHex = CryptoHexHelpers.toLowerHex(serverSecret + sig)
            return """<?xml version="1.0" encoding="utf-8"?><root status_code="200"><paired>1</paired><pairingsecret>$pairingSecretHex</pairingsecret></root>"""
        }

        val clientPairingSecretHex = url.queryParameter("clientpairingsecret")
        if (clientPairingSecretHex != null) {
            val bytes = CryptoHexHelpers.fromHex(clientPairingSecretHex)!!
            val clientSecret = bytes.copyOfRange(0, 16)
            val clientSig = bytes.copyOfRange(16, bytes.size)
            assertTrue(
                GameStreamIdentity.verifySignature(
                    certificateDer = getClientCertDer(),
                    data = clientSecret,
                    signature = clientSig,
                    useSha256 = true,
                ),
            )
            return """<?xml version="1.0" encoding="utf-8"?><root status_code="200"><paired>1</paired></root>"""
        }

        if (phrase == "pairchallenge") {
            assertTrue(url.isHttps)
            onHandshakeCompleted()
            assertEquals(16, getClientChallenge().size)
            assertTrue(getClientCertSig().size >= 32)
            return """<?xml version="1.0" encoding="utf-8"?><root status_code="200"><paired>1</paired></root>"""
        }

        error("Unhandled /pair query: $url")
    }
}
