package com.remotedesk.android

import com.remotedesk.android.models.AccountMeshConfig
import com.remotedesk.android.models.AccountSettings
import com.remotedesk.android.models.AgentPeerInfoDto
import com.remotedesk.android.models.DirectP2PCachedDevice
import com.remotedesk.android.models.DirectP2PConfig
import com.remotedesk.android.models.DirectP2PInvitePayload
import com.remotedesk.android.models.DirectP2PInviteTargetHost
import com.remotedesk.android.models.DirectP2PInviteUri
import com.remotedesk.android.models.DirectP2PKeyDeriver
import com.remotedesk.android.models.EasyTierConfig
import com.remotedesk.android.models.EasyTierPeerHelpers
import com.remotedesk.android.models.EasyTierPeerInfo
import com.remotedesk.android.models.EasyTierRouteMode
import com.remotedesk.android.models.NetworkMode
import com.remotedesk.android.models.RemoteDeskException
import com.remotedesk.android.network.AgentInfoResult
import com.remotedesk.android.network.DirectP2PDiscoveredDevice
import com.remotedesk.android.network.DirectP2PPeerDiscovery
import com.remotedesk.android.network.EasyTierNoTunConfigBuilder
import com.remotedesk.android.network.PublicRelayCache
import com.remotedesk.android.network.PublicRelayCatalog
import com.remotedesk.android.network.PublicRelayPeerEntry
import com.remotedesk.android.storage.AppSettings
import com.remotedesk.android.storage.SettingsStore
import com.remotedesk.android.ui.qr.DirectP2PQrCodec
import kotlinx.coroutines.test.runTest
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.util.Base64

class DirectP2PTest {
    @Rule
    @JvmField
    val tempFolder = TemporaryFolder()

    // MARK: - HKDF-SHA256 Fixed Vectors (100% Phase 1 C# Parity)

    @Test
    fun hkdfDeriverMatchesPhase1FixedVectorsByteForByte() {
        val vector1 = DirectP2PKeyDeriver.deriveAgentAuthKey(
            networkName = "rdp2p-9f3a7c1e4b820d6a",
            networkSecret = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
        )
        assertEquals(
            "d4a4a0acc95f0882b2ae3c5355005107fdabd143e8cac241767cf27bf671ff3e",
            vector1,
        )
        assertEquals(64, vector1.length)
        assertEquals(vector1, vector1.lowercase())

        val vector2 = DirectP2PKeyDeriver.deriveAgentAuthKey(
            networkName = "rdp2p-0123456789abcdef",
            networkSecret = "AbCdEfGh12345678IjKlMnOpQrStUvWx",
        )
        assertEquals(
            "34cc70d97c59ccfb984066fa09fc305045387a0a90e96d5b22bb8746c22a4830",
            vector2,
        )
        assertNotEquals(vector1, vector2)
    }

    @Test(expected = RemoteDeskException.ValidationError::class)
    fun hkdfRejectsBlankInputs() {
        DirectP2PKeyDeriver.deriveAgentAuthKey("", "AbCdEfGh12345678IjKlMnOpQrStUvWx")
    }

    // MARK: - Invite URI Format, Wire JSON Keys, Round-trip & Strength Validation

    @Test
    fun inviteUriGenerateFormatParseRoundTripAndWireKeys() {
        val generated = DirectP2PInviteUri.generate(
            label = "我的私密组网",
            peerUrls = listOf(
                "tcp://public.easytier.cn:11010",
                "wss://public.easytier.cn:11012",
                "TCP://public.easytier.cn:11010", // duplicate case-insensitive
            ),
        )
        assertTrue(generated.networkName.startsWith("rdp2p-"))
        assertEquals(22, generated.networkName.length)
        assertEquals(32, generated.networkSecret.length)
        assertEquals(2, generated.peerUrls.size)

        val uri = DirectP2PInviteUri.format(generated)
        assertTrue(uri.startsWith("remotedesk://p2p/v1/"))
        val encoded = uri.removePrefix("remotedesk://p2p/v1/")
        assertFalse("Base64Url must not contain padding '='", encoded.contains('='))
        assertFalse(encoded.contains('+'))
        assertFalse(encoded.contains('/'))

        // Verify exact wire JSON keys v/n/s/p/l
        val padLen = (4 - (encoded.length % 4)) % 4
        val rawJson = String(Base64.getUrlDecoder().decode(encoded + "=".repeat(padLen)), Charsets.UTF_8)
        assertTrue(rawJson.contains(""""v":1"""))
        assertTrue(rawJson.contains(""""n":"${generated.networkName}""""))
        assertTrue(rawJson.contains(""""s":"${generated.networkSecret}""""))
        assertTrue(rawJson.contains(""""p":["""))
        assertTrue(rawJson.contains(""""l":"我的私密组网""""))

        val parsed = DirectP2PInviteUri.parse(uri)
        assertEquals(1, parsed.version)
        assertEquals(generated.networkName, parsed.networkName)
        assertEquals(generated.networkSecret, parsed.networkSecret)
        assertEquals(generated.peerUrls, parsed.peerUrls)
        assertEquals("我的私密组网", parsed.label)

        // Masking
        val masked = DirectP2PInviteUri.maskForDisplay(uri)
        assertTrue(masked.startsWith("remotedesk://p2p/v1/"))
        assertTrue(masked.contains("••••••••"))
        assertFalse(masked.contains(generated.networkSecret))
        assertEquals("••••••••", DirectP2PInviteUri.maskForDisplay("not-a-p2p-uri"))
    }

    @Test
    fun inviteUriOmitsNullOptionalFieldsInWireJson() {
        val payload = DirectP2PInvitePayload(
            version = 1,
            networkName = "rdp2p-9f3a7c1e4b820d6a",
            networkSecret = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
            peerUrls = emptyList(),
            label = null,
        )
        val uri = DirectP2PInviteUri.format(payload)
        val encoded = uri.removePrefix("remotedesk://p2p/v1/")
        val padLen = (4 - (encoded.length % 4)) % 4
        val rawJson = String(Base64.getUrlDecoder().decode(encoded + "=".repeat(padLen)), Charsets.UTF_8)
        assertTrue(rawJson.contains(""""v":1"""))
        assertFalse("Empty peerUrls must be omitted", rawJson.contains(""""p":"""))
        assertFalse("Null label must be omitted", rawJson.contains(""""l":"""))
        assertFalse("Null targetHost must be omitted", rawJson.contains(""""h":"""))

        val parsed = DirectP2PInviteUri.parse(uri)
        assertTrue(parsed.peerUrls.isEmpty())
        assertNull(parsed.label)
        assertNull(parsed.targetHost)
    }

    @Test
    fun inviteUriEncodesAndDecodesTargetHostWithWireKeysAndBackwardCompatibility() {
        val target = DirectP2PInviteTargetHost(
            deviceKey = "host-key-abc123",
            hostName = "STUDIO-PC",
            virtualIpv4 = "10.126.126.18/24",
            lanIpv4 = "192.168.1.88",
        )
        val generated = DirectP2PInviteUri.generate(
            label = "工作室",
            peerUrls = listOf("tcp://public.easytier.cn:11010"),
            targetHost = target,
        )
        val uri = DirectP2PInviteUri.format(generated)
        val encoded = uri.removePrefix("remotedesk://p2p/v1/")
        val padLen = (4 - (encoded.length % 4)) % 4
        val rawJson = String(Base64.getUrlDecoder().decode(encoded + "=".repeat(padLen)), Charsets.UTF_8)

        assertTrue(rawJson.contains(""""h":{"""))
        assertTrue(rawJson.contains(""""k":"host-key-abc123""""))
        assertTrue(rawJson.contains(""""n":"STUDIO-PC""""))
        assertTrue(rawJson.contains(""""v":"10.126.126.18""""))
        assertTrue(rawJson.contains(""""l":"192.168.1.88""""))

        val parsed = DirectP2PInviteUri.parse(uri)
        assertNotNull(parsed.targetHost)
        assertEquals("host-key-abc123", parsed.targetHost?.deviceKey)
        assertEquals("STUDIO-PC", parsed.targetHost?.hostName)
        assertEquals("10.126.126.18", parsed.targetHost?.virtualIpv4)
        assertEquals("192.168.1.88", parsed.targetHost?.lanIpv4)

        // Partial targetHost omits null wire fields
        val dir = tempFolder.newFolder("p2p-target-host")
        val cfg = DirectP2PConfig.createProtected(
            networkName = "rdp2p-9f3a7c1e4b820d6a",
            plaintextNetworkSecret = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
            keyDirectoryOverride = dir,
        )
        val partialUri = DirectP2PInviteUri.format(
            config = cfg,
            plaintextNetworkSecret = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
            targetHost = DirectP2PInviteTargetHost(hostName = "LIVING-ROOM"),
        )
        val partialEncoded = partialUri.removePrefix("remotedesk://p2p/v1/")
        val partialPad = (4 - (partialEncoded.length % 4)) % 4
        val partialJson = String(Base64.getUrlDecoder().decode(partialEncoded + "=".repeat(partialPad)), Charsets.UTF_8)
        assertTrue(partialJson.contains(""""h":{"n":"LIVING-ROOM"}"""))
        assertFalse(partialJson.contains(""""k":"""))
        assertFalse(partialJson.contains(""""v":null"""))
        assertFalse(partialJson.contains(""""l":null"""))

        // Legacy v1 URI without "h" parses cleanly with targetHost == null
        val legacyJson = """{"v":1,"n":"rdp2p-9f3a7c1e4b820d6a","s":"K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8","l":"旧版"}"""
        val legacyUri = "remotedesk://p2p/v1/" + Base64.getUrlEncoder().withoutPadding().encodeToString(legacyJson.toByteArray())
        val legacyParsed = DirectP2PInviteUri.parse(legacyUri)
        assertEquals("旧版", legacyParsed.label)
        assertNull(legacyParsed.targetHost)
    }

    @Test
    fun inviteUriDetectsMaskedTokensBeforeBase64DecodeWithFriendlyMessage() {
        val generated = DirectP2PInviteUri.generate(label = "MaskTest")
        val uri = DirectP2PInviteUri.format(generated)
        val masked = DirectP2PInviteUri.maskForDisplay(uri)

        val expectedMsg = "你粘贴的是隐藏后的口令，请点「复制口令」按钮获取完整内容。"
        val maskedSamples = listOf(
            masked,
            "remotedesk://p2p/v1/eyJ2Ijox…",
            "remotedesk://p2p/v1/eyJ2Ijox***abcd",
            "••••••••",
        )
        for (sample in maskedSamples) {
            val res = DirectP2PInviteUri.tryParse(sample)
            assertFalse("Masked URI must fail parsing: $sample", res.ok)
            assertEquals(expectedMsg, res.error)
        }
    }

    @Test
    fun targetHostMatchingFollowsStrictPriorityOrder() {
        fun sampleDevice(
            deviceKey: String,
            hostname: String,
            virtualIpv4: String,
            lanIpv4: String? = null,
            isOnline: Boolean = true,
        ) = DirectP2PDiscoveredDevice(
            deviceKey = deviceKey,
            displayName = hostname,
            hostname = hostname,
            virtualIpv4 = virtualIpv4,
            isOnline = isOnline,
            isPublicRelay = false,
            connectionType = EasyTierPeerHelpers.CONNECTION_TYPE_P2P,
            latencyMs = 12.0,
            protocol = "udp",
            sunshineReady = true,
            sunshinePort = 47989,
            agentPort = 47999,
            securityPinRequired = false,
            isBeingControlled = false,
            isControllingOther = false,
            controlledByName = null,
            supportsLiteConsole = true,
            liteConsoleFilesEnabled = null,
            liteConsoleProcessesEnabled = null,
            liteConsoleTerminalEnabled = null,
            liveThumbnailEnabled = null,
            consolePinRequired = null,
            agentVersion = "2.5.0",
            hardwareSummary = null,
            lastSeenUtc = 2000L,
            lanIpv4 = lanIpv4,
        )

        val devKeyMatch = sampleDevice("KEY-ALPHA", "OTHER-PC", "10.126.126.11", "192.168.1.11")
        val devVipMatch = sampleDevice("KEY-BETA", "WORK-PC", "10.126.126.22", "192.168.1.22")
        val devLanMatch = sampleDevice("KEY-GAMMA", "LAB-PC", "10.126.126.33", "192.168.1.33")
        val devNameMatch = sampleDevice("KEY-DELTA", "TARGET-HOST", "10.126.126.44", "192.168.1.44")
        val allDevices = listOf(devNameMatch, devLanMatch, devVipMatch, devKeyMatch)

        // 1. deviceKey wins over virtualIpv4, lanIpv4, hostName
        val m1 = DirectP2PPeerDiscovery.findMatchingDevice(
            DirectP2PInviteTargetHost(
                deviceKey = "key-alpha",
                virtualIpv4 = "10.126.126.22",
                lanIpv4 = "192.168.1.33",
                hostName = "TARGET-HOST",
            ),
            allDevices,
        )
        assertEquals("KEY-ALPHA", m1?.deviceKey)

        // 2. virtualIpv4 wins over lanIpv4 and hostName when deviceKey doesn't match
        val m2 = DirectP2PPeerDiscovery.findMatchingDevice(
            DirectP2PInviteTargetHost(
                deviceKey = "KEY-MISSING",
                virtualIpv4 = "10.126.126.22/24",
                lanIpv4 = "192.168.1.33",
                hostName = "TARGET-HOST",
            ),
            allDevices,
        )
        assertEquals("KEY-BETA", m2?.deviceKey)

        // 3. lanIpv4 wins over hostName when neither deviceKey nor virtualIpv4 matches
        val m3 = DirectP2PPeerDiscovery.findMatchingDevice(
            DirectP2PInviteTargetHost(
                deviceKey = "KEY-MISSING",
                virtualIpv4 = "10.126.126.99",
                lanIpv4 = "192.168.1.33",
                hostName = "TARGET-HOST",
            ),
            allDevices,
        )
        assertEquals("KEY-GAMMA", m3?.deviceKey)

        // 4. hostName fallback when only hostName matches
        val m4 = DirectP2PPeerDiscovery.findMatchingDevice(
            DirectP2PInviteTargetHost(
                hostName = "target-host",
            ),
            allDevices,
        )
        assertEquals("KEY-DELTA", m4?.deviceKey)

        // 5. Same priority prefers online device
        val offlineSameName = sampleDevice("KEY-OFF", "DUP-HOST", "10.126.126.50", isOnline = false)
        val onlineSameName = sampleDevice("KEY-ON", "DUP-HOST", "10.126.126.51", isOnline = true)
        val m5 = DirectP2PPeerDiscovery.findMatchingDevice(
            DirectP2PInviteTargetHost(hostName = "DUP-HOST"),
            listOf(offlineSameName, onlineSameName),
        )
        assertEquals("KEY-ON", m5?.deviceKey)
    }

    @Test
    fun inviteUriRejectsWeakCredentialsInjectionAndMalformedPayloads() {
        // Weak names
        assertNotNull(DirectP2PInviteUri.validateStrengthError("short9chr", "AbCdEfGh12345678"))
        assertNotNull(DirectP2PInviteUri.validateStrengthError("remotedesk-default", "AbCdEfGh12345678"))
        assertNotNull(DirectP2PInviteUri.validateStrengthError("rdp2p-default", "AbCdEfGh12345678"))
        assertNotNull(DirectP2PInviteUri.validateStrengthError("rdp2p-aaaaaaaaaa", "AbCdEfGh12345678"))

        // Weak secrets
        assertNotNull(DirectP2PInviteUri.validateStrengthError("rdp2p-9f3a7c1e4b820d6a", "Short123Abc"))
        assertNotNull(DirectP2PInviteUri.validateStrengthError("rdp2p-9f3a7c1e4b820d6a", "abcdefghijklmnop"))
        assertNotNull(DirectP2PInviteUri.validateStrengthError("rdp2p-9f3a7c1e4b820d6a", "aAaAaAaAaAaAaAaA"))

        // Anti-injection
        assertNotNull(DirectP2PInviteUri.validateStrengthError("-rdp2p-9f3a7c1e4b", "AbCdEfGh12345678"))
        assertNotNull(DirectP2PInviteUri.validateStrengthError("rdp2p-9f3a;rm-rf", "AbCdEfGh12345678"))

        // Malformed URIs
        assertFalse(DirectP2PInviteUri.tryParse("http://example.com").ok)
        assertFalse(DirectP2PInviteUri.tryParse("remotedesk://p2p/v1/").ok)
        assertFalse(DirectP2PInviteUri.tryParse("remotedesk://p2p/v1/not+valid/base64=").ok)
        assertFalse(DirectP2PInviteUri.tryParse("remotedesk://p2p/v1/a b c").ok)

        // Unsupported version
        val v2Json = """{"v":2,"n":"rdp2p-9f3a7c1e4b820d6a","s":"K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8"}"""
        val v2Uri = "remotedesk://p2p/v1/" + Base64.getUrlEncoder().withoutPadding().encodeToString(v2Json.toByteArray())
        assertFalse(DirectP2PInviteUri.tryParse(v2Uri).ok)
    }

    // MARK: - NetworkMode & EasyTier Multi-PeerUrls

    @Test
    fun networkModeJsonRoundTripAndResolveEffective() {
        val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }
        assertEquals(""""cloud_sync"""", json.encodeToString(NetworkMode.CLOUD_SYNC))
        assertEquals(""""direct_p2p"""", json.encodeToString(NetworkMode.DIRECT_P2P))
        assertEquals(""""manual"""", json.encodeToString(NetworkMode.MANUAL))

        assertEquals(NetworkMode.DIRECT_P2P, json.decodeFromString<NetworkMode>(""""direct_p2p""""))
        assertEquals(NetworkMode.DIRECT_P2P, json.decodeFromString<NetworkMode>(""""p2p""""))
        assertEquals(NetworkMode.CLOUD_SYNC, json.decodeFromString<NetworkMode>(""""cloud_sync""""))
        assertEquals(NetworkMode.DIRECT_P2P, json.decodeFromString<NetworkMode>("1"))

        assertEquals(NetworkMode.MANUAL, NetworkMode.resolveEffective(null))
        assertEquals(NetworkMode.MANUAL, NetworkMode.resolveEffective(AppSettings()))
        assertEquals(
            NetworkMode.CLOUD_SYNC,
            NetworkMode.resolveEffective(
                AppSettings(account = AccountSettings(protectedSessionToken = "aesgcm-u:abc")),
            ),
        )
        assertEquals(
            NetworkMode.DIRECT_P2P,
            NetworkMode.resolveEffective(
                AppSettings(directP2P = DirectP2PConfig(enabled = true)),
            ),
        )
        assertEquals(
            NetworkMode.DIRECT_P2P,
            NetworkMode.resolveEffective(
                AppSettings(
                    networkMode = NetworkMode.DIRECT_P2P,
                    account = AccountSettings(protectedSessionToken = "aesgcm-u:abc"),
                ),
            ),
        )
    }

    @Test
    fun easyTierConfigMultiPeerUrlsDedupCapSixAndNoTunBuilder() {
        val cfg = EasyTierConfig.validate(
            EasyTierConfig(
                enabled = true,
                networkName = "rdp2p-9f3a7c1e4b820d6a",
                networkSecret = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
                peerUrl = "tcp://p1.example.com:11010",
                fallbackPeerUrl = "udp://p2.example.com:11010",
                peerUrls = listOf(
                    "TCP://p1.example.com:11010", // duplicate
                    "tcp://p3.example.com:11010",
                    "tcp://p4.example.com:11010",
                    "tcp://p5.example.com:11010",
                    "tcp://p6.example.com:11010",
                    "tcp://p7.example.com:11010", // exceeds cap 6
                ),
            ),
        )
        val effective = cfg.getEffectivePeerUrls()
        assertEquals(6, effective.size)
        assertEquals("tcp://p1.example.com:11010", effective[0])
        assertEquals("tcp://p6.example.com:11010", effective[5])

        val dir = tempFolder.newFolder("p2p-notun")
        val p2p = DirectP2PConfig.createProtected(
            networkName = "rdp2p-9f3a7c1e4b820d6a",
            plaintextNetworkSecret = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
            peerUrls = listOf("tcp://custom.example.com:11010"),
            useBuiltinPublicPeers = true,
            routeMode = EasyTierRouteMode.LATENCY_FIRST,
            keyDirectoryOverride = dir,
        )
        val (probeRules, portMap) = EasyTierNoTunConfigBuilder.discoveryProbeForwards(
            listOf("10.126.126.10", "10.126.126.11/24"),
        )
        assertEquals(2, probeRules.size)
        assertEquals(EasyTierNoTunConfigBuilder.DISCOVERY_PROBE_PORT_BASE, portMap["10.126.126.10"])
        assertEquals(EasyTierNoTunConfigBuilder.DISCOVERY_PROBE_PORT_BASE + 1, portMap["10.126.126.11"])

        val noTun = EasyTierNoTunConfigBuilder.build(
            directP2P = p2p,
            plaintextNetworkSecret = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
            extraPortForwards = probeRules,
            hostname = "Pixel 9",
        )
        assertTrue(noTun.peerUrls.contains("tcp://custom.example.com:11010"))
        assertTrue(noTun.peerUrls.contains("tcp://public.easytier.cn:11010"))
        assertTrue(noTun.latencyFirst)
        assertFalse(noTun.disableP2p)
        val toml = noTun.toToml()
        assertTrue(toml.contains("dhcp = true"))
        assertTrue(toml.contains("no_tun = true"))
        assertTrue(toml.contains("""dst_addr = "10.126.126.10:47999""""))
    }

    // MARK: - PublicRelayCatalog

    @Test
    fun publicRelayCatalogBuiltinParsingMirrorAndMerge() {
        assertEquals(3, PublicRelayCatalog.builtinPeers.size)
        assertEquals("tcp://public.easytier.cn:11010", PublicRelayCatalog.builtinPeers[0].url)
        assertEquals("udp://public.easytier.cn:11010", PublicRelayCatalog.builtinPeers[1].url)
        assertEquals("tcp://public.easytier.top:11010", PublicRelayCatalog.builtinPeers[2].url)

        val urls = PublicRelayCatalog.buildRemoteCatalogUrls(
            updateRepository = "ztmylv/remote-desk",
            downloadMirrorPrefix = "https://mirror.example.com",
        )
        assertEquals(3, urls.size)
        assertTrue(urls[0].startsWith("https://mirror.example.com/https://raw.githubusercontent.com/"))
        assertTrue(urls[2] == "https://raw.githubusercontent.com/ztmylv/remote-desk/main/docs/public-peers.json")

        val sampleJson = """
            {
              "version": 1,
              "peers": [
                { "url": "tcp://node1.example.com:11010", "label": "Node 1", "region": "CN", "enabledByDefault": true },
                { "url": "javascript:alert(1)", "label": "Bad" },
                { "url": "wss://node2.example.com:11012", "label": "Node 2", "region": "US", "enabledByDefault": false },
                { "url": "TCP://node1.example.com:11010", "label": "Dup" }
              ]
            }
        """.trimIndent()
        val parsed = PublicRelayCatalog.parseRemoteCatalogJson(sampleJson)
        assertEquals(2, parsed.size)
        assertEquals("tcp://node1.example.com:11010", parsed[0].url)
        assertEquals("wss://node2.example.com:11012", parsed[1].url)
        assertFalse(parsed[1].enabledByDefault)

        // Wrong version dropped
        assertTrue(PublicRelayCatalog.parseRemoteCatalogJson("""{"version":2,"peers":[{"url":"tcp://a.com:11010"}]}""").isEmpty())

        // Merge: custom priority, cap 6, dedup
        val merged = PublicRelayCatalog.mergeEffectivePeerUrls(
            useBuiltinPublicPeers = true,
            customPeerUrls = listOf("tcp://my-private.example.com:11010", "tcp://public.easytier.cn:11010"),
            cachedRemotePublicPeerUrls = listOf("tcp://r1.example.com:11010", "tcp://r2.example.com:11010", "tcp://r3.example.com:11010", "tcp://r4.example.com:11010"),
        )
        assertEquals(6, merged.size)
        assertEquals("tcp://my-private.example.com:11010", merged[0])
        assertEquals("tcp://public.easytier.cn:11010", merged[1])

        // usesPublicRelayPeers
        val customOnlyPrivate = DirectP2PConfig(
            enabled = true,
            useBuiltinPublicPeers = false,
            peerUrls = listOf("tcp://my-private.example.com:11010"),
        )
        assertFalse(PublicRelayCatalog.usesPublicRelayPeers(customOnlyPrivate))
        val customWithPublic = DirectP2PConfig(
            enabled = true,
            useBuiltinPublicPeers = false,
            peerUrls = listOf("tcp://public.easytier.cn:11010"),
        )
        assertTrue(PublicRelayCatalog.usesPublicRelayPeers(customWithPublic))
    }

    // MARK: - DirectP2PPeerDiscovery (Rebind, Offline Cache, Public Relay Badge)

    @Test
    fun peerDiscoveryRebindsIpPreservesAliasKeepsOfflineAndMarksPublicRelay() = runTest {
        val existingCache = listOf(
            DirectP2PCachedDevice(
                deviceKey = "host-key-1",
                deviceName = "Old Name",
                lastVirtualIpv4 = "10.126.126.10", // IP before host reboot
                lastSeenUtc = 1000L,
                sunshinePort = 47989,
                agentPort = 47999,
            ),
            DirectP2PCachedDevice(
                deviceKey = "host-key-offline",
                deviceName = "Studio Offline PC",
                lastVirtualIpv4 = "10.126.126.20",
                lastSeenUtc = 900L,
                sunshinePort = 47989,
                agentPort = 47999,
            ),
        )

        val easyTierPeers = listOf(
            EasyTierPeerInfo("self-android", "10.126.126.2", EasyTierPeerHelpers.CONNECTION_TYPE_SELF, null, "", isSelf = true),
            EasyTierPeerInfo("public-relay-server", "", EasyTierPeerHelpers.CONNECTION_TYPE_RELAY, 12.0, "tcp", isSelf = false),
            EasyTierPeerInfo("work-pc", "10.126.126.55", EasyTierPeerHelpers.CONNECTION_TYPE_RELAY, 45.2, "tcp", isSelf = false),
            EasyTierPeerInfo("non-rd-node", "10.126.126.99", EasyTierPeerHelpers.CONNECTION_TYPE_P2P, 8.0, "udp", isSelf = false),
        )

        val result = DirectP2PPeerDiscovery.discover(
            easyTierPeers = easyTierPeers,
            agentAuthKey = "d4a4a0acc95f0882b2ae3c5355005107fdabd143e8cac241767cf27bf671ff3e",
            existingCachedDevices = existingCache,
            probe = { host, _, _ ->
                if (host == "10.126.126.55") {
                    AgentInfoResult(
                        ok = true,
                        info = AgentPeerInfoDto(
                            deviceKey = "host-key-1",
                            hostname = "WORK-PC",
                            sunshineReady = true,
                            sunshinePort = 47989,
                            securityPinRequired = true,
                            supportsLiteConsole = true,
                            agentVersion = "2.4.0",
                        ),
                    )
                } else {
                    AgentInfoResult(ok = false, error = "connection refused")
                }
            },
            deviceAliases = mapOf("host-key-1" to "书房主力机"),
            localDeviceKey = "my-android-key",
            localVirtualIpv4 = "10.126.126.2",
            usingPublicRelay = true,
            nowUnixSeconds = 2000L,
        )

        assertEquals(2, result.probedPeerCount)
        assertEquals(1, result.onlineDeviceCount)
        assertEquals(1, result.offlineCachedCount)
        assertEquals(2, result.devices.size)

        val online = result.devices[0]
        assertEquals("host-key-1", online.deviceKey)
        assertEquals("书房主力机", online.displayName)
        assertEquals("10.126.126.55", online.virtualIpv4) // Auto-rebound from .10 to .55!
        assertTrue(online.isOnline)
        assertTrue(online.isPublicRelay)
        assertTrue(online.securityPinRequired)
        assertTrue(online.supportsLiteConsole)

        val offline = result.devices[1]
        assertEquals("host-key-offline", offline.deviceKey)
        assertFalse(offline.isOnline)
        assertFalse(offline.isPublicRelay)
        assertEquals("10.126.126.20", offline.virtualIpv4)

        // Remove offline cached entry
        val afterRemove = DirectP2PPeerDiscovery.removeCachedDevice(result.updatedCache, "host-key-offline")
        assertEquals(1, afterRemove.size)
        assertEquals("host-key-1", afterRemove[0].deviceKey)
    }

    // MARK: - SettingsStore Persistence & Backward Compatibility

    @Test
    fun settingsStorePersistsDirectP2PProtectedSecretAndLoadsLegacyJson() {
        val dir = tempFolder.newFolder("store-p2p")
        val settingsFile = File(dir, "settings.json")
        val store = SettingsStore(settingsFile, keyDirectoryOverride = dir)

        // Legacy JSON without any DirectP2P fields loads cleanly
        settingsFile.writeText(
            """{"useDarkTheme":true,"account":{"serverUrl":"https://sync.example.com","username":"bob","protectedSessionToken":"aesgcm-u:dummy"}}""",
        )
        val legacyLoaded = store.load()
        assertNull(legacyLoaded.networkMode)
        assertNull(legacyLoaded.directP2P)
        assertEquals(NetworkMode.CLOUD_SYNC, legacyLoaded.getEffectiveNetworkMode())

        // Save DirectP2P config (plaintext secret passed in -> auto-protected on save)
        val secretPlain = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8"
        val updated = legacyLoaded.copy(
            networkMode = NetworkMode.DIRECT_P2P,
            directP2P = DirectP2PConfig(
                enabled = true,
                label = "客厅直连",
                networkName = "rdp2p-9f3a7c1e4b820d6a",
                protectedNetworkSecret = secretPlain,
                peerUrls = listOf("tcp://custom.relay.example.com:11010"),
                useBuiltinPublicPeers = true,
                routeMode = EasyTierRouteMode.AUTO_DIRECT,
            ),
            directP2PCachedDevices = listOf(
                DirectP2PCachedDevice(
                    deviceKey = "host-01",
                    deviceName = "Gaming Rig",
                    lastVirtualIpv4 = "10.126.126.8",
                    lastSeenUtc = 1700000000L,
                ),
            ),
            publicRelayCache = PublicRelayCache(
                peers = listOf(PublicRelayPeerEntry("tcp://public.easytier.cn:11010", "CN TCP", "CN", true)),
                fetchedAtUtc = 1700000000L,
                sourceUrl = "https://raw.githubusercontent.com/ztmylv/remote-desk/main/docs/public-peers.json",
            ),
        )
        store.save(updated)

        // Verify secret is NOT stored in plaintext on disk
        val onDiskText = settingsFile.readText(Charsets.UTF_8)
        assertFalse("DirectP2P secret must not be saved in plaintext", onDiskText.contains(secretPlain))
        assertTrue(onDiskText.contains(""""networkMode": "direct_p2p""""))

        val reloaded = store.load()
        assertEquals(NetworkMode.DIRECT_P2P, reloaded.networkMode)
        assertEquals(NetworkMode.DIRECT_P2P, reloaded.getEffectiveNetworkMode())
        assertNotNull(reloaded.directP2P)
        assertTrue(reloaded.directP2P!!.protectedNetworkSecret.startsWith("aesgcm-u:"))
        assertEquals(secretPlain, reloaded.directP2P!!.tryUnprotectNetworkSecret(keyDirectoryOverride = dir))
        assertEquals("客厅直连", reloaded.directP2P!!.label)
        assertEquals(1, reloaded.directP2PCachedDevices?.size)
        assertEquals("host-01", reloaded.directP2PCachedDevices!![0].deviceKey)
        assertEquals(1, reloaded.publicRelayCache?.peers?.size)
        // Cloud account preserved independently!
        assertEquals("bob", reloaded.account?.username)
    }

    // MARK: - QR Code Codec Round-Trip

    @Test
    fun qrCodecEncodesAndDecodesDirectP2PInviteUri() {
        val payload = DirectP2PInviteUri.generate(
            label = "Test Mesh",
            peerUrls = listOf("tcp://public.easytier.cn:11010"),
        )
        val uri = DirectP2PInviteUri.format(payload)

        val matrix = DirectP2PQrCodec.encodeMatrix(uri, quietZoneModules = 4)
        assertNotNull(matrix)
        val scale = 4
        val w = matrix!!.width * scale
        val h = matrix.height * scale
        val pixels = IntArray(w * h)
        for (y in 0 until h) {
            for (x in 0 until w) {
                pixels[y * w + x] = if (matrix.get(x / scale, y / scale)) 0xFF000000.toInt() else 0xFFFFFFFF.toInt()
            }
        }

        val decoded = DirectP2PQrCodec.decodeFromRgbPixels(pixels, w, h)
        assertEquals(uri, decoded)
        val reparsed = DirectP2PInviteUri.parse(decoded!!)
        assertEquals(payload.networkName, reparsed.networkName)
        assertEquals(payload.networkSecret, reparsed.networkSecret)
    }
}
