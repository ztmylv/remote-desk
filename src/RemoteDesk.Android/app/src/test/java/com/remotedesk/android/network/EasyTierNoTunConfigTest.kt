package com.remotedesk.android.network

import com.remotedesk.android.models.AccountMeshConfig
import com.remotedesk.android.models.EasyTierConfig
import com.remotedesk.android.models.EasyTierRouteMode
import com.remotedesk.android.models.RemoteDeskException
import kotlinx.serialization.decodeFromString
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class EasyTierNoTunConfigTest {
    private val sampleMesh = AccountMeshConfig(
        peerUrl = "tcp://203.0.113.10:11010",
        fallbackWsUrl = "ws://203.0.113.10:11011",
        networkName = "rd_net_01",
        networkSecret = "rd_secret_01",
        agentAuthKey = "auth_key_01",
        subnetCidr = "10.126.126.0/24",
    )

    @Test
    fun buildWithStaticIpAndTargetGeneratesNoTunTomlAndPortForwards() {
        val config = EasyTierNoTunConfigBuilder.build(
            meshConfig = sampleMesh,
            assignedVirtualIp = "10.126.126.42",
            targetVirtualIp = "10.126.126.10",
            hostname = "Pixel 9 Pro",
        )

        val toml = config.toToml()
        assertTrue(toml.contains("""instance_name = "remotedesk-android""""))
        assertTrue(toml.contains("""hostname = "Pixel-9-Pro""""))
        assertTrue(toml.contains("""ipv4 = "10.126.126.42/24""""))
        assertTrue(toml.contains("dhcp = false"))
        assertTrue(toml.contains("[network_identity]"))
        assertTrue(toml.contains("""network_name = "rd_net_01""""))
        assertTrue(toml.contains("""network_secret = "rd_secret_01""""))
        assertTrue(toml.contains("[[peer]]"))
        assertTrue(toml.contains("""uri = "tcp://203.0.113.10:11010""""))
        assertTrue(toml.contains("""uri = "ws://203.0.113.10:11011""""))
        assertTrue(toml.contains("[flags]"))
        assertTrue(toml.contains("no_tun = true"))
        assertTrue(toml.contains("enable_encryption = true"))

        // Verify all 8 default port_forward rules (4 TCP + 4 UDP)
        assertEquals(8, config.portForwards.size)
        assertTrue(toml.contains("""bind_addr = "127.0.0.1:47984""""))
        assertTrue(toml.contains("""bind_addr = "127.0.0.1:47989""""))
        assertTrue(toml.contains("""bind_addr = "127.0.0.1:47999""""))
        assertTrue(toml.contains("""bind_addr = "127.0.0.1:48010""""))
        assertTrue(toml.contains("""bind_addr = "127.0.0.1:47998""""))
        assertTrue(toml.contains("""bind_addr = "127.0.0.1:48000""""))
        assertTrue(toml.contains("""dst_addr = "10.126.126.10:47984""""))
        assertTrue(toml.contains("""dst_addr = "10.126.126.10:48000""""))
    }

    @Test
    fun buildWithoutAssignedIpEnablesDhcpFallback() {
        val config = EasyTierNoTunConfigBuilder.build(
            meshConfig = sampleMesh,
            assignedVirtualIp = null,
            targetVirtualIp = null,
        )
        val toml = config.toToml()
        assertFalse(toml.contains("ipv4 ="))
        assertTrue(toml.contains("dhcp = true"))
        assertTrue(config.portForwards.isEmpty())
    }

    @Test(expected = RemoteDeskException.ValidationError::class)
    fun rejectsUnsafeTokenCharacters() {
        EasyTierNoTunConfigBuilder.build(
            networkName = "bad;name",
            networkSecret = "secret",
            peerUrls = listOf("tcp://1.2.3.4:11010"),
        )
    }

    @Test
    fun emitsRouteModeFlagsForAllModes() {
        val autoDirect = EasyTierNoTunConfigBuilder.build(
            meshConfig = sampleMesh,
            routeMode = EasyTierRouteMode.AUTO_DIRECT,
        )
        val autoToml = autoDirect.toToml()
        assertTrue(autoToml.contains("""default_protocol = "udp""""))
        assertFalse(autoToml.contains("multi_thread"))
        assertTrue(autoToml.contains("latency_first = false"))
        assertTrue(autoToml.contains("disable_p2p = false"))

        val latencyFirst = EasyTierNoTunConfigBuilder.build(
            meshConfig = sampleMesh,
            routeMode = EasyTierRouteMode.LATENCY_FIRST,
        )
        val latencyToml = latencyFirst.toToml()
        assertTrue(latencyToml.contains("""default_protocol = "udp""""))
        assertFalse(latencyToml.contains("multi_thread"))
        assertTrue(latencyToml.contains("latency_first = true"))
        assertTrue(latencyToml.contains("disable_p2p = false"))

        val forceRelay = EasyTierNoTunConfigBuilder.build(
            meshConfig = sampleMesh,
            routeMode = EasyTierRouteMode.FORCE_RELAY,
        )
        val relayToml = forceRelay.toToml()
        assertTrue(relayToml.contains("""default_protocol = "udp""""))
        assertFalse(relayToml.contains("multi_thread"))
        assertTrue(relayToml.contains("latency_first = false"))
        assertTrue(relayToml.contains("disable_p2p = true"))

        val fromEasyTierCfg = EasyTierNoTunConfigBuilder.build(
            easyTierConfig = EasyTierConfig(
                enabled = true,
                networkName = "rd_net_01",
                networkSecret = "rd_secret_01",
                peerUrl = "tcp://203.0.113.10:11010",
                routeMode = EasyTierRouteMode.FORCE_RELAY,
            ),
        )
        assertFalse(fromEasyTierCfg.latencyFirst)
        assertTrue(fromEasyTierCfg.disableP2p)
        assertTrue(fromEasyTierCfg.toToml().contains("disable_p2p = true"))
    }

    @Test
    fun configEqualityDetectsRouteModeChanges() {
        val autoDirect = EasyTierNoTunConfigBuilder.build(
            meshConfig = sampleMesh,
            routeMode = EasyTierRouteMode.AUTO_DIRECT,
        )
        val latencyFirst = EasyTierNoTunConfigBuilder.build(
            meshConfig = sampleMesh,
            routeMode = EasyTierRouteMode.LATENCY_FIRST,
        )
        val forceRelay = EasyTierNoTunConfigBuilder.build(
            meshConfig = sampleMesh,
            routeMode = EasyTierRouteMode.FORCE_RELAY,
        )
        assertNotEquals(autoDirect, latencyFirst)
        assertNotEquals(autoDirect, forceRelay)
        assertNotEquals(latencyFirst, forceRelay)
    }

    @Test
    fun easyTierConfigRouteModeJsonRoundTripAndDefaults() {
        val settingsJson = Json {
            ignoreUnknownKeys = true
            encodeDefaults = true
            prettyPrint = true
        }

        for ((mode, wire) in listOf(
            EasyTierRouteMode.AUTO_DIRECT to "autoDirect",
            EasyTierRouteMode.LATENCY_FIRST to "latencyFirst",
            EasyTierRouteMode.FORCE_RELAY to "forceRelay",
        )) {
            val encoded = settingsJson.encodeToString(EasyTierConfig(routeMode = mode))
            assertTrue(encoded.contains(""""routeMode": "$wire""""))
            val decoded = settingsJson.decodeFromString<EasyTierConfig>(encoded)
            assertEquals(mode, decoded.routeMode)
        }

        val missingJson = """{"enabled":true,"networkName":"net","networkSecret":"sec"}"""
        assertEquals(
            EasyTierRouteMode.AUTO_DIRECT,
            settingsJson.decodeFromString<EasyTierConfig>(missingJson).routeMode,
        )

        val nullJson = """{"enabled":true,"networkName":"net","networkSecret":"sec","routeMode":null}"""
        assertEquals(
            EasyTierRouteMode.AUTO_DIRECT,
            settingsJson.decodeFromString<EasyTierConfig>(nullJson).routeMode,
        )

        val unknownJson = """{"enabled":true,"networkName":"net","networkSecret":"sec","routeMode":"quantumRelay"}"""
        assertEquals(
            EasyTierRouteMode.AUTO_DIRECT,
            settingsJson.decodeFromString<EasyTierConfig>(unknownJson).routeMode,
        )

        val nonStringJson = """{"enabled":true,"networkName":"net","networkSecret":"sec","routeMode":123}"""
        assertEquals(
            EasyTierRouteMode.AUTO_DIRECT,
            settingsJson.decodeFromString<EasyTierConfig>(nonStringJson).routeMode,
        )
    }

    @Test
    fun hasTcpPortForwardMatchesTargetAndIgnoresCidrAndUdp() {
        val cfg = EasyTierNoTunConfigBuilder.build(
            meshConfig = sampleMesh,
            assignedVirtualIp = "10.126.126.5",
            targetVirtualIp = "10.126.126.3/24",
            agentPort = 47999,
            hostname = "Pixel",
        )
        assertTrue(cfg.hasTcpPortForward(localPort = 47999, targetVirtualIp = "10.126.126.3"))
        assertTrue(cfg.hasTcpPortForward(localPort = 47999, targetVirtualIp = "10.126.126.3/24"))
        assertFalse(cfg.hasTcpPortForward(localPort = 47999, targetVirtualIp = "10.126.126.4"))
        assertFalse(cfg.hasTcpPortForward(localPort = 47998, targetVirtualIp = "10.126.126.3")) // UDP only
        assertFalse(cfg.hasTcpPortForward(localPort = 48001, targetVirtualIp = "10.126.126.3"))

        val emptyCfg = EasyTierNoTunConfigBuilder.build(
            meshConfig = sampleMesh,
            assignedVirtualIp = null,
            targetVirtualIp = null,
            hostname = "Pixel",
        )
        assertFalse(emptyCfg.hasTcpPortForward(localPort = 47999, targetVirtualIp = "10.126.126.3"))
    }
}
